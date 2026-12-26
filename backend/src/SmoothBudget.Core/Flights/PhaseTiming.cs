using System.Reflection;
using System.Text.Json;

namespace SmoothBudget.Core.Flights;

/// <summary>
/// A leg's taxi, climb and descent times (DECISIONS.md 471): taxi from your own flights at the airport, else the airport's
/// usual for the time of day from every US airline flight in the last year (BTS on-time data), else your setting; deicing
/// on top when the departure weather calls for it; climb and descent from the cruise altitude and the climb and descent
/// rates, yours when your flights show them.
/// </summary>
public static class PhaseTiming
{
    /// <summary>Your own flights count once there are this many at the airport (or of the type, for climb and descent).</summary>
    public const int Enough = 3;
    /// <summary>Deicing, queue and spray, added to taxi out.</summary>
    public const int DeiceMinutes = 20;

    /// <summary>Typical climb and descent rates (feet a minute, start to cruise) by weight class: a regional jet about 2,000 up, 1,500 down.</summary>
    public static (int Climb, int Descent) Rates(string weightClass) => weightClass switch
    {
        Turbulence.Light => (800, 700),
        Turbulence.Heavy => (1800, 1600),
        _ => (2000, 1500),
    };

    /// <summary>Minutes to climb (or descend) that many feet at that rate, from 3 to 45.</summary>
    public static int Minutes(int feet, int fpm) => Math.Clamp((int)Math.Round(feet / (double)Math.Max(100, fpm)), 3, 45);

    /// <summary>The middle value; null for none.</summary>
    public static double? Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToList();
        if (v.Count == 0) return null;
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    /// <summary>
    /// Why the plane will need deicing, from the weather at departure (a METAR or TAF weather string): snow, snow grains, ice
    /// pellets, freezing rain, drizzle or fog. Null when nothing calls for it.
    /// </summary>
    public static string? DeiceReason(string? weather)
    {
        if (string.IsNullOrWhiteSpace(weather)) return null;
        // Each group: intensity, "VC", descriptors (FZ freezing, BL and DR blowing off the ground…), then 2-letter weather codes.
        foreach (var token in weather.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = token.TrimStart('+', '-');
            if (t.StartsWith("VC", StringComparison.Ordinal)) continue; // in the vicinity, not here
            var (freezing, lifted) = (false, false);
            while (t.Length >= 2 && t[..2] is "MI" or "PR" or "BC" or "DR" or "BL" or "SH" or "TS" or "FZ")
            {
                freezing |= t[..2] == "FZ";
                lifted |= t[..2] is "BL" or "DR";
                t = t[2..];
            }
            for (var i = 0; i + 2 <= t.Length; i += 2)
            {
                var code = t.Substring(i, 2);
                if (freezing && code == "RA") return "freezing rain";
                if (freezing && code == "DZ") return "freezing drizzle";
                if (freezing && code == "FG") return "freezing fog";
                if (code == "PL") return "ice pellets";
                if (code is "SN" or "SG" && !lifted) return "snow";
            }
        }
        return null;
    }

    /// <summary>
    /// The climb and descent rates a flown leg's track shows: feet gained from its first point to cruise (within 1,500 ft of
    /// its highest) over the minutes from takeoff, and lost from the end of cruise to its last point over the minutes to
    /// landing. Null for either when the track can't tell (too few points, too short, or no takeoff or landing time).
    /// </summary>
    public static (int? Climb, int? Descent) RatesFromTrack(IReadOnlyList<(DateTime Utc, int Feet)> track, DateTime? offUtc, DateTime? onUtc)
    {
        if (track.Count < 6) return (null, null);
        var top = track.Max(p => p.Feet);
        if (top < 8000) return (null, null);
        int? climb = null, descent = null;
        if (offUtc is { } off && track.FirstOrDefault(p => p.Feet >= top - 1500) is { Utc: var toc } && toc > off)
        {
            var minutes = (toc - off).TotalMinutes;
            var gain = top - track.Where(p => p.Utc >= off).Select(p => p.Feet).DefaultIfEmpty(0).First();
            if (minutes >= 3 && gain > 5000) climb = (int)Math.Round(gain / minutes);
        }
        if (onUtc is { } on && track.LastOrDefault(p => p.Feet >= top - 1500) is { Utc: var tod } && on > tod)
        {
            var minutes = (on - tod).TotalMinutes;
            var loss = top - track.Where(p => p.Utc <= on).Select(p => p.Feet).DefaultIfEmpty(0).Last();
            if (minutes >= 3 && loss > 5000) descent = (int)Math.Round(loss / minutes);
        }
        // Rates far outside what airliners do are bad data (a gap in the track, a holding pattern).
        return (climb is >= 500 and <= 5000 ? climb : null, descent is >= 400 and <= 4000 ? descent : null);
    }
}

/// <summary>
/// Each US airport's usual taxi times (DECISIONS.md 471): the median minutes from the gate to takeoff and from landing to the
/// gate, overall and by 3-hour band of the scheduled local time, from every flight US airlines reported to the Bureau of
/// Transportation Statistics for a year (public data, boiled down once into taxi-times.json).
/// </summary>
public static class TaxiTimes
{
    private sealed record Entry(int?[] O, int?[] I);
    private static readonly Lazy<Dictionary<string, Entry>> Table = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("SmoothBudget.Core.Flights.taxi-times.json");
        if (s is null) return [];
        var raw = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int?[]>>>(s) ?? [];
        return raw.ToDictionary(x => x.Key, x => new Entry(x.Value.GetValueOrDefault("o") ?? [], x.Value.GetValueOrDefault("i") ?? []), StringComparer.OrdinalIgnoreCase);
    });

    /// <summary>[overall, band 0 (midnight to 3) … band 7 (9 pm to midnight)]; the band's when it has enough flights.</summary>
    private static int? Pick(int?[] values, int localHour) =>
        values.Length == 9 ? values[1 + Math.Clamp(localHour, 0, 23) / 3] ?? values[0] : values.Length > 0 ? values[0] : null;

    /// <summary>The usual minutes from the gate to takeoff at an airport (its three-letter code) for a departure at that local hour.</summary>
    public static int? Out(string airport, int localHour) => Table.Value.TryGetValue(airport, out var e) ? Pick(e.O, localHour) : null;

    /// <summary>The usual minutes from landing to the gate at an airport for an arrival at that local hour.</summary>
    public static int? In(string airport, int localHour) => Table.Value.TryGetValue(airport, out var e) ? Pick(e.I, localHour) : null;

    /// <summary>How many airports the table has.</summary>
    public static int Count => Table.Value.Count;
}
