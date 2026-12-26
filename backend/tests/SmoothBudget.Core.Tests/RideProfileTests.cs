using SmoothBudget.Core.Flights;

namespace SmoothBudget.Core.Tests;

/// <summary>The altitude graph's profile and ride estimate (L13, DECISIONS.md 431). Places and weather are invented.</summary>
public class RideProfileTests
{
    private static readonly GeoPoint A = new(39.86, -104.67);
    private static readonly GeoPoint B = new(44.05, -103.06); // about 260 nm north
    private static GeoPoint Mid => new((A.Lat + B.Lat) / 2, (A.Lon + B.Lon) / 2);

    private static IReadOnlyList<GeoPoint> Box(GeoPoint c, double d) =>
        [new(c.Lat - d, c.Lon - d), new(c.Lat - d, c.Lon + d), new(c.Lat + d, c.Lon + d), new(c.Lat + d, c.Lon - d)];

    [Fact]
    public void The_profile_climbs_cruises_and_descends_and_estimates_cruise_when_none_is_filed()
    {
        Assert.Equal(0, RideProfile.PlannedFeet(0, 30_000, 0.2, 0.25));
        Assert.Equal(15_000, RideProfile.PlannedFeet(0.1, 30_000, 0.2, 0.25));
        Assert.Equal(30_000, RideProfile.PlannedFeet(0.5, 30_000, 0.2, 0.25));
        Assert.Equal(12_000, RideProfile.PlannedFeet(0.9, 30_000, 0.2, 0.25));

        var est = RideProfile.Build(A, B, null, 0.25, 0.3, [], []);
        Assert.Equal((24_000, false), (est.CruiseFeet, est.CruiseFiled));
        var filed = RideProfile.Build(A, B, 33_000, 0.25, 0.3, [], []);
        Assert.Equal((33_000, true, "smooth"), (filed.CruiseFeet, filed.CruiseFiled, filed.Rating));
        Assert.Equal(RideProfile.SliceCount, filed.Slices.Count);
        Assert.StartsWith("Smooth: nothing reported", filed.Why);
    }

    [Fact]
    public void A_forecast_counts_only_at_its_levels_and_where_the_route_passes()
    {
        var bumpy = new RideArea(Box(Mid, 0.6), "moderate", 20_000, 30_000, "Moderate turbulence forecast");
        var atCruise = RideProfile.Build(A, B, 25_000, 0.25, 0.3, [bumpy], []);
        Assert.Equal("moderate", atCruise.Rating);
        Assert.StartsWith("Moderate at cruise, from 1 turbulence forecast at your levels", atCruise.Why);
        var band = Assert.Single(atCruise.Bands);
        Assert.True(band.From > 0.2 && band.To < 0.8);
        Assert.Equal("smooth", atCruise.Slices[0].Rating); // not where the route meets it

        // Above it: the same area, but not at your levels.
        Assert.Equal("smooth", RideProfile.Build(A, B, 35_000, 0.25, 0.3, [bumpy], []).Rating);
    }

    [Fact]
    public void A_broad_forecast_counts_one_step_lighter_unless_a_recent_report_agrees()
    {
        var now = new DateTime(2027, 2, 4, 18, 0, 0, DateTimeKind.Utc);
        var broad = new RideArea(Box(Mid, 0.6), "moderate", 20_000, 30_000, "Moderate turbulence forecast (G-AIRMET)", Broad: true);
        Assert.Equal("light", RideProfile.Build(A, B, 25_000, 0.25, 0.3, [broad], [], nowUtc: now).Rating);
        Assert.Equal("smooth", RideProfile.Build(A, B, 25_000, 0.25, 0.3, [broad with { Rating = "light" }], [], nowUtc: now).Rating);

        // A pilot report in it, at its levels and as rough, within 2 hours: full weight. An old one, or a lighter one, doesn't.
        RideReportPoint Report(string rating, double hoursAgo) => new(Mid, rating, 24_000, "TB MOD", now.AddHours(-hoursAgo));
        Assert.Equal("moderate", RideProfile.Build(A, B, 25_000, 0.25, 0.3, [broad], [Report("moderate", 1)], nowUtc: now).Rating);
        Assert.Equal("light", RideProfile.Build(A, B, 35_000, 0.25, 0.3, [broad with { HighFeet = 40_000 }], [Report("moderate", 3) with { Feet = 10_000 }], nowUtc: now).Rating);
        Assert.Equal("light", RideProfile.Build(A, B, 25_000, 0.25, 0.3, [broad], [Report("light", 1) with { At = new(Mid.Lat + 5, Mid.Lon + 5) }], nowUtc: now).Rating);
    }

    [Fact]
    public void A_pilot_report_counts_near_the_route_and_near_your_altitude()
    {
        var low = new RideReportPoint(new(A.Lat + 0.1, A.Lon), "light", 4_000, "UA /OV DEN /FL040 /TB LGT");
        var r = RideProfile.Build(A, B, 35_000, 0.25, 0.3, [], [low]);
        Assert.Equal("light", r.Rating);
        Assert.StartsWith("Light in the climb", r.Why);
        Assert.Single(r.Points);
        var far = new RideReportPoint(new(30, -90), "moderate", 35_000, "far away");
        Assert.Equal("smooth", RideProfile.Build(A, B, 35_000, 0.25, 0.3, [], [far]).Rating);
    }
}
