using CoreJ2K;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

/// <summary>Where NOAA's turbulence nowcast comes from, the highest level kept, and whether it's fetched at all.</summary>
public sealed class TurbulenceGridOptions
{
    public Uri BaseAddress { get; set; } = new("https://nomads.ncep.noaa.gov/pub/data/nccf/com/gtgn/prod/");
    public bool Enabled { get; set; } = true;
    /// <summary>Levels above this aren't kept: no regional jet flies there.</summary>
    public int TopFeet { get; set; } = 45_000;
}

/// <summary>
/// NOAA's turbulence nowcast, GTGN (DECISIONS.md 470): EDR over the US every 1,000 ft from the surface to 50,000 ft on a 3 km
/// grid, made each hour from pilot reports, airliners' automatic turbulence reports, radar, satellite and the weather model.
/// One public file an hour (about 30 MB) on NOAA's NOMADS server, asked for from the server only, with the app's generic
/// name.
/// </summary>
public sealed class TurbulenceGridClient(HttpClient http, ILogger<TurbulenceGridClient> log)
{
    /// <summary>The newest hour's file, trying the last three hours: its bytes and the hour it's for, or null.</summary>
    public async Task<(byte[] Bytes, DateTime ValidUtc)?> LatestAsync(DateTime nowUtc, CancellationToken ct)
    {
        var hour = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, nowUtc.Hour, 0, 0, DateTimeKind.Utc);
        for (var back = 0; back < 3; back++)
        {
            var t = hour.AddHours(-back);
            var path = $"gtgn.{t:yyyyMMdd}/{t:HH}/gtgn.t{t:HH}00z.3km.grib2";
            try
            {
                using var res = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!res.IsSuccessStatusCode) continue;
                return (await res.Content.ReadAsByteArrayAsync(ct), t);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                log.LogInformation("Turbulence grid didn't answer: {Error}", ex.GetType().Name);
                return null;
            }
        }
        return null;
    }
}

/// <summary>
/// The nowcast kept in memory for everyone (DECISIONS.md 470): read when a flight's briefing first needs it, then again
/// once a newer hour is out (tried at most every 10 minutes). Reading it takes a few seconds, off the request: a briefing
/// uses the grid it has, or none the first time.
/// </summary>
public sealed class TurbulenceGridCache(TurbulenceGridOptions options, TimeProvider clock, IServiceScopeFactory scopes, ILogger<TurbulenceGridCache> log)
{
    private LambertRideGrid? grid;
    private DateTime lastTryUtc = DateTime.MinValue;
    private int busy;

    /// <summary>The grid now, when it's under 3 hours old; and a newer one fetched in the background when one is due.</summary>
    public IRideGrid? Current()
    {
        if (!options.Enabled) return null;
        var now = clock.GetUtcNow().UtcDateTime;
        var have = grid;
        var due = have is null || now - have.ValidUtc > TimeSpan.FromMinutes(75);
        if (due && now - lastTryUtc > TimeSpan.FromMinutes(10) && Interlocked.Exchange(ref busy, 1) == 0)
        {
            lastTryUtc = now;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var client = scope.ServiceProvider.GetRequiredService<TurbulenceGridClient>();
                    if (await client.LatestAsync(now, CancellationToken.None) is { } file && (grid is null || file.ValidUtc > grid.ValidUtc))
                        grid = Read(file.Bytes, file.ValidUtc, options.TopFeet);
                }
                catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException or OutOfMemoryException)
                {
                    log.LogWarning("Turbulence grid couldn't be read: {Error}", ex.GetType().Name);
                }
                finally
                {
                    Interlocked.Exchange(ref busy, 0);
                }
            });
        }
        return have is not null && now - have.ValidUtc <= TimeSpan.FromHours(3) ? have : null;
    }

    /// <summary>
    /// Reads the nowcast's GRIB2 file: one message per level (EDR on a Lambert conformal grid, altitude in meters, JPEG 2000
    /// packed, a bitmap for the cells below the ground), each kept at half resolution (6 km, the roughest of each 2 x 2) as
    /// EDR x 100 in a byte.
    /// </summary>
    public static LambertRideGrid Read(byte[] b, DateTime validUtc, int topFeet = 45_000)
    {
        static uint U32(byte[] b, long o) => (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);
        static int S32(byte[] b, long o) { var v = U32(b, o); return (v & 0x8000_0000) != 0 ? -(int)(v & 0x7FFF_FFFF) : (int)v; }
        static int S16(byte[] b, long o) { var v = b[o] << 8 | b[o + 1]; return (v & 0x8000) != 0 ? -(v & 0x7FFF) : v; }

        var levels = new SortedDictionary<int, byte[]>();
        int nx = 0, ny = 0;
        double lat1 = 0, lon1 = 0, latin = 0, lov = 0, dx = 0;
        long p = 0;
        while (p + 16 <= b.Length && b[p] == 'G' && b[p + 1] == 'R' && b[p + 2] == 'I' && b[p + 3] == 'B')
        {
            var len = (long)((ulong)U32(b, p + 8) << 32 | U32(b, p + 12));
            if (len <= 16 || p + len > b.Length) throw new InvalidDataException("A GRIB message runs past the file.");
            long q = p + 16;
            int feet = -1, template5 = -1, bits = 0;
            float r = 0;
            int e = 0, d = 0;
            byte[]? bitmap = null;
            ReadOnlyMemory<byte> data = default;
            while (q + 5 <= p + len - 4)
            {
                var sl = U32(b, q);
                var sec = b[q + 4];
                if (sl < 5) throw new InvalidDataException("A GRIB section is too short.");
                switch (sec)
                {
                    case 3:
                        if ((b[q + 12] << 8 | b[q + 13]) != 30) throw new InvalidDataException("The grid isn't Lambert conformal.");
                        var t = q + 14;
                        (nx, ny) = ((int)U32(b, t + 16), (int)U32(b, t + 20));
                        (lat1, lon1) = (S32(b, t + 24) / 1e6, U32(b, t + 28) / 1e6);
                        lov = U32(b, t + 37) / 1e6;
                        dx = U32(b, t + 41) / 1000.0;
                        latin = S32(b, t + 51) / 1e6;
                        if ((b[t + 50] & 0x40) == 0) throw new InvalidDataException("Rows don't run south to north.");
                        break;
                    case 4:
                        // Altitude above sea level (type 102), in meters.
                        if (b[q + 22] == 102) feet = (int)Math.Round(U32(b, q + 24) / Math.Pow(10, b[q + 23]) * 3.28084 / 100) * 100;
                        break;
                    case 5:
                        template5 = b[q + 9] << 8 | b[q + 10];
                        r = BitConverter.ToSingle([b[q + 14], b[q + 13], b[q + 12], b[q + 11]]);
                        (e, d, bits) = (S16(b, q + 15), S16(b, q + 17), b[q + 19]);
                        break;
                    case 6:
                        bitmap = b[q + 5] == 0 ? b[(int)(q + 6)..(int)(q + sl)] : null;
                        break;
                    case 7:
                        data = b.AsMemory((int)(q + 5), (int)(sl - 5));
                        break;
                }
                q += sl;
            }
            if (feet >= 0 && feet <= topFeet && nx > 0)
            {
                if (template5 != 40) throw new InvalidDataException($"Packing {template5} isn't JPEG 2000.");
                var values = bits == 0 || data.Length == 0 ? [] : J2kImage.FromBytes(data.ToArray()).GetComponent(0);
                double Scale(int x) => (r + x * Math.Pow(2, e)) / Math.Pow(10, d);
                var full = new byte[nx * ny];
                var k = 0;
                for (var i = 0; i < full.Length; i++)
                {
                    var present = bitmap is null || (bitmap[i >> 3] & (0x80 >> (i & 7))) != 0;
                    if (!present) continue;
                    var v = bits == 0 ? Scale(0) : k < values.Length ? Scale(values[k]) : 0;
                    k++;
                    full[i] = (byte)Math.Clamp(Math.Round(v * 100), 0, 255);
                }
                // Half resolution, keeping the roughest of each 2 x 2.
                var (hx, hy) = ((nx + 1) / 2, (ny + 1) / 2);
                var half = new byte[hx * hy];
                for (var j = 0; j < ny; j++)
                    for (var i = 0; i < nx; i++)
                    {
                        var h = (j / 2) * hx + i / 2;
                        if (full[j * nx + i] > half[h]) half[h] = full[j * nx + i];
                    }
                levels[feet] = half;
            }
            p += len;
        }
        if (levels.Count == 0 || nx == 0) throw new InvalidDataException("No turbulence levels in the file.");
        return new LambertRideGrid(validUtc, (nx + 1) / 2, (ny + 1) / 2, lat1, lon1, latin, lov, dx * 2, levels.Keys.ToList(), levels.Values.ToList());
    }
}
