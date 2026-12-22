namespace SmoothBudget.Core.Flights;

/// <summary>A turbulence or thunderstorm area for the profile: its corners, rating and the levels it covers (feet).</summary>
public sealed record RideArea(IReadOnlyList<GeoPoint> Area, string Rating, int? LowFeet, int? HighFeet, string Text);

/// <summary>A pilot report for the profile: where, how rough, at what altitude (feet) and what it said.</summary>
/// <param name="SeenUtc">When the pilot reported it: the graph fades it as it ages.</param>
public sealed record RideReportPoint(GeoPoint At, string Rating, int? Feet, string Text, DateTime? SeenUtc = null);

/// <summary>One slice of the route: how far along (0 to 1), the planned altitude there, and the ride expected there.</summary>
public sealed record RideSlice(double Along, int Feet, string Rating);

/// <summary>An area along the route at its levels: from and to how far along, and from and to what altitude.</summary>
public sealed record RideBand(double From, double To, int LowFeet, int HighFeet, string Rating, string Text);

/// <summary>A pilot report placed on the profile: how far along the route, at what altitude.</summary>
public sealed record RidePoint(double Along, int Feet, string Rating, string Text, DateTime? SeenUtc = null);

/// <summary>
/// The flight's altitude profile and the ride along it (L13, DECISIONS.md 431): the planned climb, cruise and descent, the
/// turbulence areas and pilot reports placed where they are along the route and at their levels, and the ride expected
/// at each slice of the planned altitude. <paramref name="Rating"/> is the worst along the way; <paramref name="Why"/> says
/// what it comes from.
/// </summary>
public sealed record RideProfileResult(
    int CruiseFeet, bool CruiseFiled, IReadOnlyList<RideSlice> Slices, IReadOnlyList<RideBand> Bands, IReadOnlyList<RidePoint> Points, string Rating, string Why);

public static class RideProfile
{
    /// <summary>How many slices the route is cut into.</summary>
    public const int SliceCount = 24;
    /// <summary>A pilot report counts for a slice within this many nautical miles and this many feet of it.</summary>
    public const double ReportNm = 50;
    public const int ReportFeet = 4000;
    /// <summary>An area counts for a slice within this many nautical miles of its edge.</summary>
    public const double AreaNm = 20;

    /// <summary>
    /// A cruise altitude when none was filed: about what a regional jet flies for the distance (L13). Short hops stay low.
    /// </summary>
    public static int EstimatedCruise(double nm) => nm < 150 ? 17_000 : nm < 300 ? 24_000 : nm < 500 ? 31_000 : 35_000;

    /// <summary>The planned altitude a fraction of the way along, climbing and descending in a straight line.</summary>
    public static int PlannedFeet(double along, int cruise, double climb, double descent)
    {
        if (along <= 0 || along >= 1) return 0;
        if (along < climb) return (int)Math.Round(cruise * along / climb);
        if (along > 1 - descent) return (int)Math.Round(cruise * (1 - along) / descent);
        return cruise;
    }

    /// <param name="from">Where the flight leaves from.</param>
    /// <param name="to">Where it lands.</param>
    /// <param name="filedFeet">The altitude filed for it, when the flight data has it.</param>
    /// <param name="climbFraction">The share of the flight spent climbing (climb minutes over airborne minutes).</param>
    /// <param name="descentFraction">The share spent descending.</param>
    /// <param name="path">The filed route's waypoints, from takeoff to landing, when the flight data has them: the graph follows
    /// them instead of the straight line.</param>
    public static RideProfileResult Build(GeoPoint from, GeoPoint to, int? filedFeet, double climbFraction, double descentFraction,
        IReadOnlyList<RideArea> areas, IReadOnlyList<RideReportPoint> reports, IReadOnlyList<GeoPoint>? path = null)
    {
        var nm = FlightWeather.Nm(from, to);
        var cruise = filedFeet is > 1000 and < 50_000 ? filedFeet.Value : EstimatedCruise(nm);
        // Climb and descent can't take more than the whole flight: on a short hop they meet in the middle.
        var climb = Math.Clamp(climbFraction, 0.05, 0.6);
        var descent = Math.Clamp(descentFraction, 0.05, 0.6);
        if (climb + descent > 1) (climb, descent) = (climb / (climb + descent), descent / (climb + descent));
        IReadOnlyList<GeoPoint> route = path is { Count: >= 2 } ? Along(path, Math.Max(5, nm / SliceCount)) : FlightWeather.Route(from, to, Math.Max(5, nm / SliceCount));
        GeoPoint PointAt(double along) => route[(int)Math.Round(along * (route.Count - 1))];
        double AlongOf(GeoPoint p)
        {
            var best = 0;
            for (var i = 1; i < route.Count; i++)
                if (FlightWeather.Nm(p, route[i]) < FlightWeather.Nm(p, route[best])) best = i;
            return route.Count == 1 ? 0 : (double)best / (route.Count - 1);
        }

        // Areas along the route, at their levels: where along the route a point of it is inside or near the area.
        var bands = new List<RideBand>();
        foreach (var a in areas.Where(a => a.Area.Count >= 3))
        {
            var hits = Enumerable.Range(0, route.Count)
                .Where(i => FlightWeather.Inside(a.Area, route[i]) || a.Area.Any(c => FlightWeather.Nm(c, route[i]) <= AreaNm)).ToList();
            if (hits.Count == 0) continue;
            var span = Math.Max(1, route.Count - 1);
            bands.Add(new RideBand((double)hits.Min() / span, (double)hits.Max() / span, a.LowFeet ?? 0, a.HighFeet ?? 45_000, a.Rating, a.Text));
        }
        // Reports near the route, placed where they are along it and at their altitude.
        var points = reports.Where(r => r.Feet is not null && FlightWeather.FromRoute(r.At, route) <= ReportNm)
            .Select(r => new RidePoint(AlongOf(r.At), r.Feet!.Value, r.Rating, r.Text, r.SeenUtc)).ToList();

        var slices = new List<RideSlice>(SliceCount);
        for (var i = 0; i < SliceCount; i++)
        {
            var along = (i + 0.5) / SliceCount;
            var feet = PlannedFeet(along, cruise, climb, descent);
            var at = PointAt(along);
            var rating = bands.Where(b => along >= b.From - 0.5 / SliceCount && along <= b.To + 0.5 / SliceCount && feet >= b.LowFeet && feet <= b.HighFeet)
                .Select(b => b.Rating)
                .Concat(reports.Where(r => r.Feet is { } f && Math.Abs(f - feet) <= ReportFeet && FlightWeather.Nm(r.At, at) <= ReportNm).Select(r => r.Rating))
                .MaxBy(FlightWeather.Rank) ?? "smooth";
            slices.Add(new RideSlice(along, feet, rating));
        }
        var worst = slices.Select(s => s.Rating).MaxBy(FlightWeather.Rank) ?? "smooth";
        return new RideProfileResult(cruise, filedFeet is > 1000 and < 50_000, slices, bands, points, worst, Why(slices, bands, points, cruise, worst));
    }

    /// <summary>What the ride estimate comes from, in a sentence.</summary>
    private static string Why(IReadOnlyList<RideSlice> slices, IReadOnlyList<RideBand> bands, IReadOnlyList<RidePoint> points, int cruise, string worst)
    {
        var atCruise = points.Count(p => Math.Abs(p.Feet - cruise) <= ReportFeet);
        var bandsHit = bands.Count(b => slices.Any(s => s.Along >= b.From && s.Along <= b.To && s.Feet >= b.LowFeet && s.Feet <= b.HighFeet));
        var from = new List<string>();
        if (atCruise > 0) from.Add($"{atCruise} pilot {(atCruise == 1 ? "report" : "reports")} near your altitude");
        if (bandsHit > 0) from.Add($"{bandsHit} turbulence {(bandsHit == 1 ? "forecast" : "forecasts")} at your levels");
        var rough = slices.Where(s => s.Rating == worst && worst != "smooth").ToList();
        var where = rough.Count == 0 ? "" : rough.All(s => s.Feet < cruise) ? (rough[0].Along < 0.5 ? " in the climb" : " in the descent") : rough.Any(s => s.Feet == cruise) ? " at cruise" : "";
        var head = worst switch { "moderate" => $"Moderate or worse{where}", "light" => $"Light chop{where}", _ => "Smooth" };
        return from.Count == 0 ? $"{head}: nothing reported or forecast near your route and altitude." : $"{head}, from {string.Join(" and ", from)}.";
    }

    /// <summary>Points about every <paramref name="stepNm"/> along a route through its waypoints.</summary>
    public static List<GeoPoint> Along(IReadOnlyList<GeoPoint> path, double stepNm)
    {
        var all = new List<GeoPoint> { path[0] };
        for (var i = 1; i < path.Count; i++)
            all.AddRange(FlightWeather.Route(path[i - 1], path[i], stepNm).Skip(1));
        return all;
    }
}
