using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;

namespace SmoothBudget.Api.Flights;

/// <summary>
/// Live flight data (plan 5.4, L7, DECISIONS.md 412). The paid service (FlightAware AeroAPI) is called only from the server,
/// with its key from AEROAPI_KEY, and only with public flight numbers, tails and airport codes. A monthly cap in dollars
/// (AEROAPI_MONTHLY_CAP_DOLLARS, 30 by default; DECISIONS.md 456) stops the calls for the rest of the month once it's used; the app then
/// shows the schedule and says so. The plane's position in flight comes from a free public feed first.
/// </summary>
public sealed class FlightDataOptions
{
    public string? ApiKey { get; set; }
    public Uri BaseAddress { get; set; } = new("https://aeroapi.flightaware.com/aeroapi/");
    /// <summary>
    /// The free position feeds, asked in order, each a URL with {0} for the tail (DECISIONS.md 438): adsb.fi first, then
    /// adsb.lol (which allows about 500 asks a day). airplanes.live needs a paid key since late 2026.
    /// </summary>
    public string[] LiveFeeds { get; set; } = ["https://opendata.adsb.fi/api/v2/registration/{0}", "https://api.adsb.lol/v2/reg/{0}"];
    public int MonthlyCapDollars { get; set; } = 30;
    /// <summary>The service's own limit (10 result sets a minute on its personal tier).</summary>
    public int PerMinute { get; set; } = 10;
    public bool RunInBackground { get; set; } = true;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
    public int CapMils => MonthlyCapDollars * 1000;
}

/// <summary>
/// What each kind of call costs, in thousandths of a dollar, from the service's published per-query fees. The path flown
/// and the filed route are counted on the high side (DECISIONS.md 455), since their fees aren't plainly published.
/// </summary>
public static class FlightDataCost
{
    public const int Flights = 5, Position = 10, Weather = 2, Delays = 10, Track = 12, Route = 20;
}

// ---------------------------------------------------------------- the service's answers (only the fields used)

public sealed record FaAirport(
    [property: JsonPropertyName("code")] string? Code,
    [property: JsonPropertyName("code_iata")] string? CodeIata,
    [property: JsonPropertyName("code_lid")] string? CodeLid,
    [property: JsonPropertyName("timezone")] string? Timezone)
{
    public bool Is(string code) =>
        string.Equals(CodeIata, code, StringComparison.OrdinalIgnoreCase) || string.Equals(CodeLid, code, StringComparison.OrdinalIgnoreCase)
        || string.Equals(Code, code, StringComparison.OrdinalIgnoreCase);

    public string Short => CodeIata ?? CodeLid ?? Code ?? "";
}

public sealed record FaFlight(
    [property: JsonPropertyName("ident")] string? Ident,
    [property: JsonPropertyName("ident_iata")] string? IdentIata,
    [property: JsonPropertyName("fa_flight_id")] string? FaFlightId,
    [property: JsonPropertyName("registration")] string? Registration,
    [property: JsonPropertyName("aircraft_type")] string? AircraftType,
    [property: JsonPropertyName("inbound_fa_flight_id")] string? InboundFaFlightId,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("cancelled")] bool Cancelled,
    [property: JsonPropertyName("origin")] FaAirport? Origin,
    [property: JsonPropertyName("destination")] FaAirport? Destination,
    [property: JsonPropertyName("scheduled_out")] DateTime? ScheduledOut,
    [property: JsonPropertyName("estimated_out")] DateTime? EstimatedOut,
    [property: JsonPropertyName("actual_out")] DateTime? ActualOut,
    [property: JsonPropertyName("actual_off")] DateTime? ActualOff,
    [property: JsonPropertyName("actual_on")] DateTime? ActualOn,
    [property: JsonPropertyName("scheduled_in")] DateTime? ScheduledIn,
    [property: JsonPropertyName("estimated_in")] DateTime? EstimatedIn,
    [property: JsonPropertyName("actual_in")] DateTime? ActualIn,
    [property: JsonPropertyName("estimated_off")] DateTime? EstimatedOff = null,
    [property: JsonPropertyName("estimated_on")] DateTime? EstimatedOn = null,
    [property: JsonPropertyName("gate_origin")] string? GateOrigin = null,
    [property: JsonPropertyName("terminal_origin")] string? TerminalOrigin = null,
    [property: JsonPropertyName("gate_destination")] string? GateDestination = null,
    [property: JsonPropertyName("terminal_destination")] string? TerminalDestination = null,
    [property: JsonPropertyName("filed_altitude")] int? FiledAltitude = null,
    [property: JsonPropertyName("codeshares_iata")] IReadOnlyList<string>? CodesharesIata = null);

public sealed record FaFlights([property: JsonPropertyName("flights")] IReadOnlyList<FaFlight>? Flights);

public sealed record FaPosition(
    [property: JsonPropertyName("latitude")] double Latitude,
    [property: JsonPropertyName("longitude")] double Longitude,
    [property: JsonPropertyName("altitude")] int? Altitude,
    [property: JsonPropertyName("groundspeed")] int? Groundspeed,
    [property: JsonPropertyName("heading")] int? Heading,
    [property: JsonPropertyName("timestamp")] DateTime? Timestamp);

public sealed record FaFlightPosition([property: JsonPropertyName("last_position")] FaPosition? LastPosition);

public sealed record FaTrack([property: JsonPropertyName("positions")] IReadOnlyList<FaPosition>? Positions);

public sealed record FaFix(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("latitude")] double? Latitude,
    [property: JsonPropertyName("longitude")] double? Longitude);

public sealed record FaRoute([property: JsonPropertyName("fixes")] IReadOnlyList<FaFix>? Fixes);

public sealed record FaObservation(
    [property: JsonPropertyName("time")] DateTime? Time,
    [property: JsonPropertyName("raw_data")] string? RawData,
    [property: JsonPropertyName("conditions")] string? Conditions,
    [property: JsonPropertyName("temp_air")] double? TempAir,
    [property: JsonPropertyName("wind_friendly")] string? WindFriendly,
    [property: JsonPropertyName("cloud_friendly")] string? CloudFriendly,
    [property: JsonPropertyName("visibility")] double? Visibility);

public sealed record FaObservations([property: JsonPropertyName("observations")] IReadOnlyList<FaObservation>? Observations);

public sealed record FaDelayReason([property: JsonPropertyName("reason")] string? Reason, [property: JsonPropertyName("delay_secs")] int? DelaySecs);

public sealed record FaDelays(
    [property: JsonPropertyName("delay_secs")] int? DelaySecs,
    [property: JsonPropertyName("reasons")] IReadOnlyList<FaDelayReason>? Reasons);

/// <summary>
/// The monthly meter (DECISIONS.md 412): a call is counted before it's made, only while the month's total stays within the
/// cap, and handed back if the call fails. Also keeps to the service's per-minute limit.
/// </summary>
public sealed class FlightDataMeter(FlightDataOptions options, TimeProvider clock)
{
    private readonly Queue<DateTime> _recent = new();
    private readonly Lock _gate = new();

    public static string MonthOf(DateTime utc) => utc.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public async Task<bool> TakeAsync(AppDbContext db, int mils, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        lock (_gate)
        {
            while (_recent.Count > 0 && now - _recent.Peek() >= TimeSpan.FromMinutes(1)) _recent.Dequeue();
            if (_recent.Count >= options.PerMinute) return false;
            _recent.Enqueue(now);
        }
        var month = MonthOf(now);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""INSERT INTO "FlightDataUsage" ("Month", "Mils", "Calls") VALUES ({month}, 0, 0) ON CONFLICT DO NOTHING""", ct);
        var cap = options.CapMils;
        var took = await db.FlightDataUsage.Where(u => u.Month == month && u.Mils + mils <= cap)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Mils, u => u.Mils + mils).SetProperty(u => u.Calls, u => u.Calls + 1), ct);
        return took == 1;
    }

    public static Task GiveBackAsync(AppDbContext db, string month, int mils, CancellationToken ct) =>
        db.FlightDataUsage.Where(u => u.Month == month)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Mils, u => u.Mils - mils).SetProperty(u => u.Calls, u => u.Calls - 1), ct);

    public async Task<(int Mils, bool Capped)> UsedAsync(AppDbContext db, CancellationToken ct)
    {
        var month = MonthOf(clock.GetUtcNow().UtcDateTime);
        var mils = await db.FlightDataUsage.Where(u => u.Month == month).Select(u => (int?)u.Mils).SingleOrDefaultAsync(ct) ?? 0;
        // Capped once there isn't room left for the cheapest flight check.
        return (mils, mils + FlightDataCost.Flights > options.CapMils);
    }
}

/// <summary>The paid flight-data service. Every call goes through the meter; a refused or failed call answers null.</summary>
public sealed class AeroApiClient(HttpClient http, FlightDataOptions options, FlightDataMeter meter, TimeProvider clock, ILogger<AeroApiClient> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Flights by flight number ("ABC1234"), tail or the service's own id, in a window of scheduled departures.</summary>
    public async Task<IReadOnlyList<FaFlight>?> FlightsAsync(AppDbContext db, string ident, string identType, DateTime? startUtc, DateTime? endUtc, CancellationToken ct)
    {
        var q = $"flights/{Uri.EscapeDataString(ident)}?ident_type={identType}&max_pages=1";
        if (startUtc is { } s && endUtc is { } e) q += $"&start={Iso(s)}&end={Iso(e)}";
        return (await GetAsync<FaFlights>(db, q, FlightDataCost.Flights, ct)) is { } r ? r.Flights ?? [] : null;
    }

    public async Task<FaPosition?> PositionAsync(AppDbContext db, string faFlightId, CancellationToken ct) =>
        (await GetAsync<FaFlightPosition>(db, $"flights/{Uri.EscapeDataString(faFlightId)}/position", FlightDataCost.Position, ct))?.LastPosition;

    /// <summary>Every position the flight has reported so far (altitude in hundreds of feet).</summary>
    public async Task<IReadOnlyList<FaPosition>?> TrackAsync(AppDbContext db, string faFlightId, CancellationToken ct) =>
        (await GetAsync<FaTrack>(db, $"flights/{Uri.EscapeDataString(faFlightId)}/track", FlightDataCost.Track, ct)) is { } t ? t.Positions ?? [] : null;

    /// <summary>The filed route's waypoints, once the flight plan is filed; empty before then.</summary>
    public async Task<IReadOnlyList<FaFix>?> RouteAsync(AppDbContext db, string faFlightId, CancellationToken ct) =>
        (await GetAsync<FaRoute>(db, $"flights/{Uri.EscapeDataString(faFlightId)}/route", FlightDataCost.Route, ct, noneOk: true)) is { } r ? r.Fixes ?? [] : null;

    public async Task<FaObservation?> WeatherAsync(AppDbContext db, string airport, CancellationToken ct) =>
        (await GetAsync<FaObservations>(db, $"airports/{Uri.EscapeDataString(airport)}/weather/observations?max_pages=1", FlightDataCost.Weather, ct))
            ?.Observations?.FirstOrDefault();

    /// <summary>An airport's delays; an empty answer when there are none.</summary>
    public Task<FaDelays?> DelaysAsync(AppDbContext db, string airport, CancellationToken ct) =>
        GetAsync<FaDelays>(db, $"airports/{Uri.EscapeDataString(airport)}/delays", FlightDataCost.Delays, ct, noneOk: true);

    private async Task<T?> GetAsync<T>(AppDbContext db, string path, int mils, CancellationToken ct, bool noneOk = false) where T : class
    {
        if (!options.IsConfigured) return null;
        var month = FlightDataMeter.MonthOf(clock.GetUtcNow().UtcDateTime);
        if (!await meter.TakeAsync(db, mils, ct)) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, path);
            req.Headers.Add("x-apikey", options.ApiKey);
            using var res = await http.SendAsync(req, ct);
            if (noneOk && res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
                return JsonSerializer.Deserialize<T>("{}", Json);
            if (!res.IsSuccessStatusCode)
            {
                // Never the key or the address with it: just what kind of call and how it answered.
                log.LogWarning("Flight data call {Kind} answered {Status}", path.Split('/')[0], (int)res.StatusCode);
                await FlightDataMeter.GiveBackAsync(db, month, mils, ct);
                return null;
            }
            return await res.Content.ReadFromJsonAsync<T>(Json, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Flight data call {Kind} failed: {Error}", path.Split('/')[0], ex.GetType().Name);
            await FlightDataMeter.GiveBackAsync(db, month, mils, CancellationToken.None);
            return null;
        }
    }
}

/// <summary>Where a plane is: from the free feed or the paid service.</summary>
/// <param name="ClimbFpm">Feet a minute, up or (below zero) down, when the feed has it.</param>
public sealed record PlanePosition(double Lat, double Lon, int? AltitudeFeet, int? SpeedKnots, int? Track, DateTime SeenUtc, bool OnGround, string Source, int? ClimbFpm = null);
/// <summary>A point on the flight's trail (L13): where and how high it was.</summary>
public sealed record TrailPointDto(DateTime Utc, double Lat, double Lon, int Feet);
/// <summary>The plane now, the trail it has flown, and the leg's phase after what the feed saw.</summary>
public sealed record PositionDto(
    double Lat, double Lon, int? AltitudeFeet, int? SpeedKnots, int? Track, DateTime SeenUtc, bool OnGround, string Source, int? ClimbFpm,
    string Phase, IReadOnlyList<TrailPointDto> Trail);

/// <summary>
/// The free public feeds of aircraft positions (non-commercial use, no key, about one request a second): asked by tail, at
/// most once every 30 seconds per tail, the next feed when one doesn't see the plane. Nothing but the tail is sent.
/// </summary>
public sealed class LiveFeedClient(HttpClient http, FlightDataOptions options, TimeProvider clock, ILogger<LiveFeedClient> log)
{
    private static readonly ConcurrentDictionary<string, (DateTime At, PlanePosition? Where)> Cache = new();
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    private sealed record Aircraft(
        [property: JsonPropertyName("r")] string? Registration,
        [property: JsonPropertyName("lat")] double? Lat,
        [property: JsonPropertyName("lon")] double? Lon,
        [property: JsonPropertyName("alt_baro")] JsonElement? AltBaro,
        [property: JsonPropertyName("gs")] double? Gs,
        [property: JsonPropertyName("track")] double? Track,
        [property: JsonPropertyName("baro_rate")] double? BaroRate,
        [property: JsonPropertyName("geom_rate")] double? GeomRate,
        [property: JsonPropertyName("seen_pos")] double? SeenPos);

    private sealed record Answer([property: JsonPropertyName("ac")] IReadOnlyList<Aircraft>? Ac);

    public async Task<PlanePosition?> ByTailAsync(string tail, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (Cache.TryGetValue(tail, out var hit) && now - hit.At < TimeSpan.FromSeconds(30)) return hit.Where;
        await OneAtATime.WaitAsync(ct);
        try
        {
            PlanePosition? where = null;
            foreach (var feed in options.LiveFeeds)
                if ((where = await AskAsync(string.Format(CultureInfo.InvariantCulture, feed, Uri.EscapeDataString(tail)), now, ct)) is not null) break;
            Cache[tail] = (now, where);
            return where;
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    private async Task<PlanePosition?> AskAsync(string url, DateTime now, CancellationToken ct)
    {
        try
        {
            using var res = await http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogInformation("A live position feed answered {Status}", (int)res.StatusCode);
                return null;
            }
            if (await res.Content.ReadFromJsonAsync<Answer>(ct) is not { Ac: { } list } || list.FirstOrDefault(a => a.Lat is not null && a.Lon is not null) is not { } a)
                return null;
            var ground = a.AltBaro is { ValueKind: JsonValueKind.String };
            int? alt = a.AltBaro is { ValueKind: JsonValueKind.Number } n ? (int)Math.Round(n.GetDouble()) : null;
            var rate = a.BaroRate ?? a.GeomRate;
            return new PlanePosition(a.Lat!.Value, a.Lon!.Value, alt, a.Gs is { } g ? (int)Math.Round(g) : null,
                a.Track is { } t ? (int)Math.Round(t) : null, now.AddSeconds(-(a.SeenPos ?? 0)), ground, "feed", rate is { } r ? (int)Math.Round(r) : null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            log.LogInformation("A live position feed didn't answer: {Error}", ex.GetType().Name);
            return null;
        }
    }
}

/// <summary>Airport weather and delays, kept 30 minutes so opening the screen again doesn't pay again.</summary>
public sealed class AirportConditionsCache
{
    public ConcurrentDictionary<string, (DateTime At, object? Value)> Items { get; } = new();
}
