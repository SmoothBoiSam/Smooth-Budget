using System.Globalization;
using System.Text;

namespace SmoothBudget.Core.Flights;

/// <summary>A point on the map, in degrees.</summary>
public readonly record struct GeoPoint(double Lat, double Lon);

/// <summary>A cloud layer: "FEW", "SCT", "BKN", "OVC" (or "CLR", "SKC"), with its base in feet.</summary>
public sealed record CloudLayer(string Cover, int? BaseFeet);

/// <summary>An airport's weather now, as reported (METAR), or one period of its forecast (TAF).</summary>
/// <param name="WindDir">Degrees, or "VRB".</param>
/// <param name="Visibility">Statute miles as reported ("10+", "6+", "1/2").</param>
/// <param name="Wx">The weather codes ("-RA BR", "+TSRA").</param>
public sealed record WeatherReport(
    string? WindDir, int? WindKnots, int? GustKnots, string? Visibility, string? Wx, IReadOnlyList<CloudLayer> Clouds, double? TempC = null,
    int? VertVisFeet = null);

/// <summary>
/// Aviation weather in plain English (plan 5.4, L8, DECISIONS.md 413): what the NOAA Aviation Weather Center's METARs and
/// TAFs say, the way you'd say it; and turbulence along a route from pilot reports and advisories.
/// </summary>
public static class FlightWeather
{
    private static readonly (string Code, string Words)[] Phenomena =
    [
        ("TS", "thunderstorms"), ("RA", "rain"), ("SN", "snow"), ("DZ", "drizzle"), ("GR", "hail"), ("GS", "small hail"), ("PL", "ice pellets"),
        ("SG", "snow grains"), ("IC", "ice crystals"), ("UP", "precipitation"), ("FG", "fog"), ("BR", "mist"), ("HZ", "haze"), ("FU", "smoke"),
        ("DU", "dust"), ("SA", "sand"), ("VA", "volcanic ash"), ("SQ", "squalls"), ("FC", "funnel cloud"), ("SS", "sandstorm"), ("DS", "duststorm"),
    ];

    private static readonly (string Code, string Words)[] Describers =
        [("FZ", "freezing"), ("BL", "blowing"), ("DR", "drifting"), ("MI", "shallow"), ("BC", "patches of"), ("PR", "partial")];

    /// <summary>"-SHRA BR" → "light rain showers, mist"; "+TSRA" → "thunderstorms with heavy rain". Unknown codes stay as they are.</summary>
    public static string? Weather(string? wx)
    {
        if (string.IsNullOrWhiteSpace(wx)) return null;
        var parts = new List<string>();
        foreach (var raw in wx.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw;
            string? strength = null;
            if (t.StartsWith('-')) (strength, t) = ("light", t[1..]);
            else if (t.StartsWith('+')) (strength, t) = ("heavy", t[1..]);
            var nearby = t.StartsWith("VC", StringComparison.Ordinal);
            if (nearby) t = t[2..];
            bool showers = false, thunder = false;
            var described = new List<string>();
            // The describing codes come first: TS, SH, FZ, BL and the like.
            while (t.Length >= 2)
            {
                var code = t[..2];
                if (code == "TS") thunder = true;
                else if (code == "SH") showers = true;
                else if (Describers.FirstOrDefault(d => d.Code == code).Words is { } w) described.Add(w);
                else break;
                t = t[2..];
            }
            var found = new List<string>();
            for (var i = 0; i + 2 <= t.Length; i += 2)
                found.Add(Phenomena.FirstOrDefault(p => p.Code == t.Substring(i, 2)).Words ?? t.Substring(i, 2));
            var core = string.Join(" and ", found);
            if (showers) core = core.Length > 0 ? core + " showers" : "showers";
            if (described.Count > 0) core = string.Join(' ', described) + (core.Length > 0 ? " " + core : "");
            if (strength is not null && core.Length > 0) core = strength + " " + core;
            if (thunder) core = core.Length > 0 ? "thunderstorms with " + core : (strength is null ? "" : strength + " ") + "thunderstorms";
            if (core.Length > 0) parts.Add(nearby ? core + " nearby" : core);
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static string CoverWords(string cover) => cover switch
    {
        "FEW" => "a few clouds",
        "SCT" => "scattered clouds",
        "BKN" => "broken clouds",
        "OVC" => "overcast",
        "OVX" => "sky hidden",
        _ => "clear",
    };

    /// <summary>"Clear" or "broken clouds at 3,500 ft, overcast at 8,000 ft".</summary>
    public static string Sky(IReadOnlyList<CloudLayer> clouds, int? vertVis = null)
    {
        if (vertVis is { } vv) return $"sky hidden, vertical visibility {vv.ToString("N0", CultureInfo.InvariantCulture)} ft";
        var layers = clouds.Where(c => c.Cover is "FEW" or "SCT" or "BKN" or "OVC" or "OVX").ToList();
        return layers.Count == 0 ? "clear"
            : string.Join(", ", layers.Select(c => c.BaseFeet is { } b ? $"{CoverWords(c.Cover)} at {b.ToString("N0", CultureInfo.InvariantCulture)} ft" : CoverWords(c.Cover)));
    }

    /// <summary>"calm", "wind 200° at 10 kt", "wind variable at 4 kt", "wind 280° at 18 kt, gusting 30".</summary>
    public static string? Wind(string? dir, int? knots, int? gust)
    {
        if (knots is null && gust is null) return null; // a forecast change that doesn't mention the wind
        if (knots is null or 0 && gust is null or 0) return "calm";
        var from = dir is null ? "" : dir.Equals("VRB", StringComparison.OrdinalIgnoreCase) ? " variable" : $" {dir.PadLeft(3, '0')}°";
        return $"wind{from} at {knots ?? 0} kt" + (gust is > 0 ? $", gusting {gust}" : "");
    }

    /// <summary>"10+ miles visibility" stays out when it's unlimited, as people don't say it.</summary>
    public static string? Visibility(string? vis) =>
        vis is null or "10+" or "6+" ? null : $"visibility {vis} {(vis == "1" || vis.Contains('/') && !vis.Contains(' ') ? "mile" : "miles")}";

    /// <summary>The whole report in a sentence: "Light snow, broken clouds at 1,200 ft, visibility 2 miles, wind 340° at 12 kt, −4°C."</summary>
    public static string Describe(WeatherReport r)
    {
        var parts = new List<string?> { Weather(r.Wx), Sky(r.Clouds, r.VertVisFeet), Visibility(r.Visibility), Wind(r.WindDir, r.WindKnots, r.GustKnots) };
        if (r.TempC is { } t) parts.Add($"{Math.Round(t).ToString(CultureInfo.InvariantCulture).Replace("-", "−", StringComparison.Ordinal)}°C");
        var s = string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p)));
        return s.Length == 0 ? "" : char.ToUpperInvariant(s[0]) + s[1..] + ".";
    }

    /// <summary>"VFR" and the like, said plainly.</summary>
    public static string? Category(string? cat) => cat switch
    {
        "VFR" => "Good (VFR)",
        "MVFR" => "Marginal (MVFR)",
        "IFR" => "Low clouds or visibility (IFR)",
        "LIFR" => "Very low clouds or visibility (LIFR)",
        _ => null,
    };

    // ---------------------------------------------------------------- turbulence

    /// <summary>
    /// A pilot report's or advisory's intensity rated the way the screen shows it: "smooth", "light", "moderate" or
    /// "severe" (DECISIONS.md 470). An in-between word goes to the lighter side ("LGT-MOD" is light, "MOD-SEV" moderate):
    /// the estimate weighs it exactly. Null when it says nothing about turbulence.
    /// </summary>
    public static string? Rate(string? intensity)
    {
        if (string.IsNullOrWhiteSpace(intensity)) return null;
        var i = intensity.ToUpperInvariant();
        bool Has(string s) => i.Contains(s, StringComparison.Ordinal);
        if (Has("EXTM") || Has("EXTRM") || Has("EXTREME") || Has("SEV") && !Has("MOD-SEV") && !Has("MOD SEV")) return "severe";
        if (Has("LGT-MOD") || Has("LGT MOD") || Has("LIGHT TO MOD")) return "light";
        if (Has("MOD")) return "moderate";
        if (Has("LGT") || Has("LIGHT")) return "light";
        if (i.Contains("NEG", StringComparison.Ordinal) || i.Contains("SMTH", StringComparison.Ordinal) || i.Contains("SMOOTH", StringComparison.Ordinal)
            || i == "NIL") return "smooth";
        return null;
    }

    public static int Rank(string? rating) => rating switch { "severe" => 4, "moderate" => 3, "light" => 2, "smooth" => 1, _ => 0 };

    // ---------------------------------------------------------------- along the route

    private const double EarthNm = 3440.065;
    private static double Rad(double d) => d * Math.PI / 180;

    /// <summary>Nautical miles between two points.</summary>
    public static double Nm(GeoPoint a, GeoPoint b)
    {
        var dLat = Rad(b.Lat - a.Lat);
        var dLon = Rad(b.Lon - a.Lon);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(Rad(a.Lat)) * Math.Cos(Rad(b.Lat)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthNm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>Points along the great circle from a to b, about every <paramref name="stepNm"/>, both ends included.</summary>
    public static IReadOnlyList<GeoPoint> Route(GeoPoint a, GeoPoint b, double stepNm = 20)
    {
        var d = Nm(a, b) / EarthNm;
        var n = Math.Max(1, (int)Math.Ceiling(Nm(a, b) / stepNm));
        var list = new List<GeoPoint>(n + 1);
        double la1 = Rad(a.Lat), lo1 = Rad(a.Lon), la2 = Rad(b.Lat), lo2 = Rad(b.Lon);
        for (var i = 0; i <= n; i++)
        {
            var f = (double)i / n;
            if (d < 1e-9 || i == 0) { list.Add(a); continue; }
            if (i == n) { list.Add(b); continue; }
            var A = Math.Sin((1 - f) * d) / Math.Sin(d);
            var B = Math.Sin(f * d) / Math.Sin(d);
            var x = A * Math.Cos(la1) * Math.Cos(lo1) + B * Math.Cos(la2) * Math.Cos(lo2);
            var y = A * Math.Cos(la1) * Math.Sin(lo1) + B * Math.Cos(la2) * Math.Sin(lo2);
            var z = A * Math.Sin(la1) + B * Math.Sin(la2);
            list.Add(new GeoPoint(Math.Atan2(z, Math.Sqrt(x * x + y * y)) * 180 / Math.PI, Math.Atan2(y, x) * 180 / Math.PI));
        }
        return list;
    }

    /// <summary>How far a point is from the nearest point of the route, in nautical miles.</summary>
    public static double FromRoute(GeoPoint p, IReadOnlyList<GeoPoint> route) => route.Min(r => Nm(p, r));

    /// <summary>Whether the point is inside the polygon (its corners in order; the last may repeat the first).</summary>
    public static bool Inside(IReadOnlyList<GeoPoint> polygon, GeoPoint p)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (a, b) = (polygon[i], polygon[j]);
            if (a.Lat > p.Lat != b.Lat > p.Lat && p.Lon < (b.Lon - a.Lon) * (p.Lat - a.Lat) / (b.Lat - a.Lat) + a.Lon) inside = !inside;
        }
        return inside;
    }

    /// <summary>Whether an area touches the route: a route point inside it, or a corner of it within <paramref name="nm"/>.</summary>
    public static bool Touches(IReadOnlyList<GeoPoint> polygon, IReadOnlyList<GeoPoint> route, double nm = 25) =>
        polygon.Count >= 3 && (route.Any(r => Inside(polygon, r)) || polygon.Any(c => FromRoute(c, route) <= nm));

    /// <summary>The box around some points, widened by <paramref name="padDeg"/> degrees: (min lat, min lon, max lat, max lon).</summary>
    public static (double MinLat, double MinLon, double MaxLat, double MaxLon) Box(IEnumerable<GeoPoint> points, double padDeg = 1)
    {
        var list = points.ToList();
        return (Math.Round(list.Min(p => p.Lat) - padDeg, 1), Math.Round(list.Min(p => p.Lon) - padDeg, 1),
            Math.Round(list.Max(p => p.Lat) + padDeg, 1), Math.Round(list.Max(p => p.Lon) + padDeg, 1));
    }

    /// <summary>A flight level or feet as people say it: "FL350" above 18,000 ft, "12,000 ft" below.</summary>
    public static string Level(int feet) =>
        feet >= 18000 ? $"FL{feet / 100}" : feet <= 0 ? "the surface" : $"{feet.ToString("N0", CultureInfo.InvariantCulture)} ft";

    /// <summary>The summary line for a route: the worst of what's reported or forecast along it.</summary>
    public static string Summary(string worst, int reports, int advisories)
    {
        var sb = new StringBuilder();
        sb.Append(worst switch
        {
            "severe" => "Severe turbulence along the route",
            "moderate" => "Moderate turbulence along the route",
            "light" => "Light turbulence along the route",
            _ => "Smooth along the route",
        });
        var bits = new List<string>();
        if (reports > 0) bits.Add($"{reports} pilot report{(reports == 1 ? "" : "s")}");
        if (advisories > 0) bits.Add($"{advisories} advisor{(advisories == 1 ? "y" : "ies")}");
        if (bits.Count > 0) sb.Append(" (").Append(string.Join(", ", bits)).Append(')');
        else if (worst is not ("severe" or "moderate" or "light")) sb.Append(" so far: no reports or advisories");
        return sb.Append('.').ToString();
    }
}
