namespace SmoothBudget.Core.Flights;

/// <summary>A turbulence or thunderstorm advisory for the profile: its corners, rating and the levels it covers (feet).</summary>
/// <param name="Kind">"SIGMET" (severe turbulence), "CONVECTIVE" (thunderstorms), "CWA" (a center's advisory, turbulence or
/// storms) or "G-AIRMET" (a broad forecast). Each counts differently (DECISIONS.md 470).</param>
/// <param name="FromUtc">When it starts; for a G-AIRMET, the time its forecast is for.</param>
/// <param name="UntilUtc">When it ends.</param>
/// <param name="Storms">Thunderstorms rather than turbulence.</param>
public sealed record RideArea(IReadOnlyList<GeoPoint> Area, string Rating, int? LowFeet, int? HighFeet, string Text, string Kind = "SIGMET",
    DateTime? FromUtc = null, DateTime? UntilUtc = null, bool Storms = false);

/// <summary>A pilot report for the profile: where, how rough, at what altitude (feet) and what it said.</summary>
/// <param name="SeenUtc">When the pilot reported it: older counts less, and the graph fades it.</param>
/// <param name="Intensity">The report's own words ("LGT-MOD"), weighed exactly; the rating when null.</param>
/// <param name="Reporter">The weight class of the aircraft that reported it (<see cref="Turbulence.ClassOf"/>).</param>
/// <param name="Changing">Reported in a climb or descent, so its altitude is rough.</param>
public sealed record RideReportPoint(GeoPoint At, string Rating, int? Feet, string Text, DateTime? SeenUtc = null, string? Intensity = null,
    string Reporter = Turbulence.Medium, bool Changing = false);

/// <summary>Where the plane is now, in the air: its position, its altitude, and whether it's level (cruising).</summary>
public sealed record RideLive(GeoPoint At, int Feet, bool Level);

/// <summary>One slice of the route: how far along (0 to 1), the altitude there, the ride expected there and its EDR.</summary>
public sealed record RideSlice(double Along, int Feet, string Rating, double Edr = 0);

/// <summary>An area along the route at its levels: from and to how far along, and from and to what altitude.</summary>
public sealed record RideBand(double From, double To, int LowFeet, int HighFeet, string Rating, string Text);

/// <summary>A pilot report placed on the profile: how far along the route, at what altitude.</summary>
public sealed record RidePoint(double Along, int Feet, string Rating, string Text, DateTime? SeenUtc = null);

/// <summary>The ride where the plane is right now.</summary>
public sealed record RideNow(double Along, int Feet, string Rating, double Edr);

/// <summary>
/// The flight's altitude profile and the ride along it (L13, DECISIONS.md 431, 470): the climb, cruise and descent, the
/// advisories and pilot reports placed where they are along the route and at their levels, and the ride expected at each
/// slice. <paramref name="Rating"/> is the worst along the way; <paramref name="Why"/> says what it comes from;
/// <paramref name="Now"/> is the ride where the plane is, while it flies.
/// </summary>
public sealed record RideProfileResult(
    int CruiseFeet, bool CruiseFiled, IReadOnlyList<RideSlice> Slices, IReadOnlyList<RideBand> Bands, IReadOnlyList<RidePoint> Points, string Rating, string Why,
    RideNow? Now = null);

/// <summary>
/// The ride estimate (DECISIONS.md 470). Every source gives an EDR and a weight at each point of the flight, and the ride
/// there is their weighted average, rated for your aircraft's weight class:
/// <list type="bullet">
/// <item>NOAA's turbulence nowcast (GTGN, from pilot reports, airliners' automatic reports, radar, satellite and the
/// weather model), weight 1, less the further ahead of its time you'll be there (a third after 3 hours).</item>
/// <item>Pilot reports, weight up to 3 for one right there, now, at your altitude: less with distance (25 nm), altitude
/// (1,500 ft; 3,000 ft for one in a climb or descent) and age (75 minutes), measured to when you'll be there. A smooth
/// report pulls the ride down as much as a rough one pulls it up. Each one is read for the aircraft that sent it.</item>
/// <item>Advisories in force when you're there, inside them (half just outside, within 20 nm) and at their levels: severe
/// turbulence SIGMETs (EDR 0.44, weight 2), thunderstorm SIGMETs and center advisories (0.40, weight 2 and 1.5), center
/// turbulence advisories (their words, weight 1.5) and the broad G-AIRMET forecasts for the hour you're there (0.25 for
/// moderate, weight 0.4). On its own each rates a step under its word.</item>
/// <item>A calm baseline (EDR 0.06, weight 0.3), so where nothing says anything it's smooth.</item>
/// </list>
/// </summary>
public static class RideProfile
{
    /// <summary>How many slices the route is cut into.</summary>
    public const int SliceCount = 24;
    /// <summary>The distance, altitude and age over which a pilot report's weight falls (a Gaussian in distance and
    /// altitude, exponential in age), and how far out it counts at all.</summary>
    public const double ReportNm = 25, ReportMaxNm = 75;
    public const int ReportFeet = 1500, ReportFeetChanging = 3000, ReportMaxFeet = 6000;
    public const double ReportMinutes = 75, ReportMaxMinutes = 240;
    public const double ReportWeight = 3;
    /// <summary>An advisory counts at half weight within this many nautical miles of its edge.</summary>
    public const double AreaNm = 20;
    /// <summary>The nowcast's weight falls with how far ahead of its time you'll be there.</summary>
    public const double GridMinutes = 180;
    public const double Calm = 0.06, CalmWeight = 0.3;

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

    /// <summary>What a source said at a point and how much it counts.</summary>
    private readonly record struct Vote(double Edr, double Weight, int Source, int Index);
    private const int FromGrid = 0, FromReport = 1, FromArea = 2;

    /// <param name="from">Where the flight leaves from.</param>
    /// <param name="to">Where it lands.</param>
    /// <param name="filedFeet">The altitude filed for it, when the flight data has it.</param>
    /// <param name="climbFraction">The share of the flight spent climbing (climb minutes over airborne minutes).</param>
    /// <param name="descentFraction">The share spent descending.</param>
    /// <param name="path">The filed route's waypoints, from takeoff to landing, when the flight data has them.</param>
    /// <param name="nowUtc">Now: for how old reports are when there are no flight times.</param>
    /// <param name="grid">NOAA's turbulence nowcast, when it's in.</param>
    /// <param name="offUtc">Takeoff (actual or expected): with <paramref name="onUtc"/>, when the plane is at each slice.</param>
    /// <param name="onUtc">Landing.</param>
    /// <param name="weightClass">The flight's aircraft class, for what the turbulence feels like.</param>
    /// <param name="live">Where the plane is now, in the air.</param>
    public static RideProfileResult Build(GeoPoint from, GeoPoint to, int? filedFeet, double climbFraction, double descentFraction,
        IReadOnlyList<RideArea> areas, IReadOnlyList<RideReportPoint> reports, IReadOnlyList<GeoPoint>? path = null, DateTime? nowUtc = null,
        IRideGrid? grid = null, DateTime? offUtc = null, DateTime? onUtc = null, string weightClass = Turbulence.Medium, RideLive? live = null)
    {
        var nm = FlightWeather.Nm(from, to);
        var filed = filedFeet is > 1000 and < 50_000;
        var cruise = filed ? filedFeet!.Value : EstimatedCruise(nm);
        // Climb and descent can't take more than the whole flight: on a short hop they meet in the middle.
        var climb = Math.Clamp(climbFraction, 0.05, 0.6);
        var descent = Math.Clamp(descentFraction, 0.05, 0.6);
        if (climb + descent > 1) (climb, descent) = (climb / (climb + descent), descent / (climb + descent));
        IReadOnlyList<GeoPoint> route = path is { Count: >= 2 } ? Along(path, Math.Max(5, nm / SliceCount)) : FlightWeather.Route(from, to, Math.Max(5, nm / SliceCount));
        GeoPoint PointAt(double along) => route[(int)Math.Round(Math.Clamp(along, 0, 1) * (route.Count - 1))];
        double AlongOf(GeoPoint p)
        {
            var best = 0;
            for (var i = 1; i < route.Count; i++)
                if (FlightWeather.Nm(p, route[i]) < FlightWeather.Nm(p, route[best])) best = i;
            return route.Count == 1 ? 0 : (double)best / (route.Count - 1);
        }
        DateTime? When(double along) => offUtc is { } off && onUtc is { } on && on > off ? off + (on - off) * along : nowUtc;
        // In the air and level: the rest of the way at the altitude it's flying, not the one planned.
        var liveCruise = live is { Level: true, Feet: >= 10_000 } l ? (int)Math.Round(l.Feet / 1000.0) * 1000 : (int?)null;
        var liveAlong = live is null ? 0 : AlongOf(live.At);

        var scale = Turbulence.For(weightClass);
        var usable = areas.Where(a => a.Area.Count >= 3).ToList();
        var forecastTimes = usable.Where(a => a.Kind == "G-AIRMET" && a.FromUtc is not null).Select(a => a.FromUtc!.Value).Distinct().ToList();
        DateTime? ForecastFor(DateTime? at) => at is { } t && forecastTimes.Count > 0 ? forecastTimes.MinBy(x => Math.Abs((x - t).TotalMinutes)) : null;
        // An advisory says the turbulence is possible in it, not everywhere in it: each one's EDR is where its word starts
        // (a severe SIGMET at severe's threshold, a broad moderate forecast a little past moderate's), so on its own it rates
        // a step under its word, and reaches it when a report or the model agrees.
        double AreaEdr(RideArea a) => a.Kind switch
        {
            "SIGMET" when !a.Storms => scale.Severe,
            _ when a.Storms => scale.Severe - 0.04,
            "G-AIRMET" => a.Rating == "light" ? scale.Light : scale.Moderate + 0.05,
            _ => Turbulence.ReportEdr(a.Rating, weightClass) ?? scale.Moderate,
        };
        static double AreaWeight(RideArea a) => a.Kind switch { "G-AIRMET" => 0.4, "CWA" => 1.5, _ => 2 };

        var gridUsed = false;
        var reportsUsed = new HashSet<int>();
        var areasUsed = new HashSet<int>();
        (double Edr, List<Vote> Votes) Estimate(GeoPoint at, int feet, DateTime? when)
        {
            var votes = new List<Vote>();
            if (grid?.Edr(at, feet) is { } g)
            {
                var lead = when is { } w ? Math.Abs((w - grid.ValidUtc).TotalMinutes) : 0;
                votes.Add(new(g, Math.Exp(-lead / GridMinutes), FromGrid, 0));
            }
            for (var i = 0; i < reports.Count; i++)
            {
                var r = reports[i];
                if (r.Feet is not { } rf || Turbulence.ReportEdr(r.Intensity ?? r.Rating, r.Reporter) is not { } e) continue;
                var d = FlightWeather.Nm(r.At, at);
                var dz = Math.Abs(rf - feet);
                if (d > ReportMaxNm || dz > ReportMaxFeet) continue;
                var age = when is { } w && r.SeenUtc is { } seen ? Math.Abs((w - seen).TotalMinutes) : 0;
                if (age > ReportMaxMinutes) continue;
                var vs = r.Changing ? ReportFeetChanging : ReportFeet;
                var weight = ReportWeight * Math.Exp(-age / ReportMinutes) * Math.Exp(-(d / ReportNm) * (d / ReportNm)) * Math.Exp(-((double)dz / vs) * ((double)dz / vs));
                if (weight > 0.01) votes.Add(new(e, weight, FromReport, i));
            }
            var forecast = ForecastFor(when);
            for (var i = 0; i < usable.Count; i++)
            {
                var a = usable[i];
                if (feet < (a.LowFeet ?? 0) - 1000 || feet > (a.HighFeet ?? 45_000) + 1000) continue;
                if (a.Kind == "G-AIRMET")
                {
                    if (a.FromUtc != forecast || when is { } w && forecast is { } f && Math.Abs((w - f).TotalHours) > 3) continue;
                }
                else if (when is { } w && (a.FromUtc is { } s && w < s.AddMinutes(-30) || a.UntilUtc is { } u && w > u.AddMinutes(30))) continue;
                var near = FlightWeather.Inside(a.Area, at) ? 1.0 : a.Area.Any(c => FlightWeather.Nm(c, at) <= AreaNm) ? 0.5 : 0;
                if (near > 0) votes.Add(new(AreaEdr(a), AreaWeight(a) * near, FromArea, i));
            }
            var sum = CalmWeight + votes.Sum(v => v.Weight);
            return ((Calm * CalmWeight + votes.Sum(v => v.Edr * v.Weight)) / sum, votes);
        }
        void Count(List<Vote> votes)
        {
            foreach (var v in votes)
            {
                if (v.Source == FromGrid) gridUsed = true;
                else if (v.Source == FromReport && v.Weight >= 0.3) reportsUsed.Add(v.Index);
                else if (v.Source == FromArea) areasUsed.Add(v.Index);
            }
        }

        // Advisories along the route at their levels, for the graph: a G-AIRMET only for the hour nearest now.
        var shownForecast = ForecastFor(nowUtc ?? When(0.5));
        var bands = new List<RideBand>();
        foreach (var a in usable.Where(a => a.Kind != "G-AIRMET" || a.FromUtc == shownForecast))
        {
            var hits = Enumerable.Range(0, route.Count)
                .Where(i => FlightWeather.Inside(a.Area, route[i]) || a.Area.Any(c => FlightWeather.Nm(c, route[i]) <= AreaNm)).ToList();
            if (hits.Count == 0) continue;
            var span = Math.Max(1, route.Count - 1);
            bands.Add(new RideBand((double)hits.Min() / span, (double)hits.Max() / span, a.LowFeet ?? 0, a.HighFeet ?? 45_000, a.Rating, a.Text));
        }
        // Reports near the route, placed where they are along it and at their altitude.
        var points = reports.Where(r => r.Feet is not null && FlightWeather.FromRoute(r.At, route) <= ReportMaxNm)
            .Select(r => new RidePoint(AlongOf(r.At), r.Feet!.Value, r.Rating, r.Text, r.SeenUtc)).ToList();

        var slices = new List<RideSlice>(SliceCount);
        for (var i = 0; i < SliceCount; i++)
        {
            var along = (i + 0.5) / SliceCount;
            var feet = liveCruise is { } lc && liveAlong < along ? PlannedFeet(along, lc, climb, descent) : PlannedFeet(along, cruise, climb, descent);
            var (edr, votes) = Estimate(PointAt(along), feet, When(along));
            Count(votes);
            slices.Add(new RideSlice(along, feet, Turbulence.Rating(edr, weightClass), Math.Round(edr, 3)));
        }
        RideNow? now = null;
        if (live is { } here)
        {
            var (edr, votes) = Estimate(here.At, here.Feet, nowUtc ?? When(liveAlong));
            Count(votes);
            now = new RideNow(liveAlong, here.Feet, Turbulence.Rating(edr, weightClass), Math.Round(edr, 3));
        }
        var worst = slices.Select(s => s.Rating).MaxBy(FlightWeather.Rank) ?? "smooth";
        var level = liveCruise ?? cruise;
        return new RideProfileResult(level, filed, slices, bands, points, worst,
            Why(slices, level, worst, gridUsed ? grid : null, reportsUsed.Count, areasUsed.Count, nowUtc), now);
    }

    /// <summary>What the ride estimate comes from, in a sentence.</summary>
    private static string Why(IReadOnlyList<RideSlice> slices, int cruise, string worst, IRideGrid? grid, int reports, int advisories, DateTime? nowUtc)
    {
        var from = new List<string>();
        if (grid is not null)
        {
            var age = nowUtc is { } n ? (int)Math.Round((n - grid.ValidUtc).TotalMinutes) : (int?)null;
            from.Add(age is >= 0 ? $"NOAA's turbulence model ({(age < 60 ? $"{age} min" : $"{age / 60} h {age % 60} min")} old)" : "NOAA's turbulence model");
        }
        if (reports > 0) from.Add($"{reports} pilot {(reports == 1 ? "report" : "reports")} near your route and altitude");
        if (advisories > 0) from.Add($"{advisories} {(advisories == 1 ? "advisory" : "advisories")} at your levels");
        var rough = slices.Where(s => s.Rating == worst && worst != "smooth").ToList();
        var where = rough.Count == 0 ? "" : rough.All(s => s.Feet < cruise) ? (rough[0].Along < 0.5 ? " in the climb" : " in the descent") : rough.Any(s => s.Feet == cruise) ? " at cruise" : "";
        var head = worst switch { "severe" => $"Severe{where}", "moderate" => $"Moderate{where}", "light" => $"Light{where}", _ => "Smooth" };
        return from.Count == 0 ? $"{head}: nothing reported or forecast near your route and altitude." : $"{head}, from {Join(from)}.";
    }

    private static string Join(List<string> parts) => parts.Count switch
    {
        1 => parts[0],
        2 => $"{parts[0]} and {parts[1]}",
        _ => $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[^1]}",
    };

    /// <summary>Points about every <paramref name="stepNm"/> along a route through its waypoints.</summary>
    public static List<GeoPoint> Along(IReadOnlyList<GeoPoint> path, double stepNm)
    {
        var all = new List<GeoPoint> { path[0] };
        for (var i = 1; i < path.Count; i++)
            all.AddRange(FlightWeather.Route(path[i - 1], path[i], stepNm).Skip(1));
        return all;
    }
}
