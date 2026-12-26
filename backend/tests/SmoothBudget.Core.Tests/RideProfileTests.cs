using SmoothBudget.Core.Flights;

namespace SmoothBudget.Core.Tests;

/// <summary>The altitude graph's profile and ride estimate (L13, DECISIONS.md 431, 470). Places and weather are invented.</summary>
public class RideProfileTests
{
    private static readonly GeoPoint A = new(39.86, -104.67);
    private static readonly GeoPoint B = new(44.05, -103.06); // about 260 nm north
    private static GeoPoint Mid => new((A.Lat + B.Lat) / 2, (A.Lon + B.Lon) / 2);
    private static readonly DateTime Now = new(2027, 2, 4, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Off = Now.AddMinutes(30), On = Now.AddMinutes(100);

    private static IReadOnlyList<GeoPoint> Box(GeoPoint c, double d) =>
        [new(c.Lat - d, c.Lon - d), new(c.Lat - d, c.Lon + d), new(c.Lat + d, c.Lon + d), new(c.Lat + d, c.Lon - d)];

    private static RideProfileResult Build(int? feet, IReadOnlyList<RideArea>? areas = null, IReadOnlyList<RideReportPoint>? reports = null, IRideGrid? grid = null,
        string weightClass = Turbulence.Medium, RideLive? live = null) =>
        RideProfile.Build(A, B, feet, 0.25, 0.3, areas ?? [], reports ?? [], nowUtc: Now, grid: grid, offUtc: Off, onUtc: On, weightClass: weightClass, live: live);

    /// <summary>A grid that says the same everywhere above a floor, and nothing below it.</summary>
    private sealed class Flat(double edr, DateTime valid, int fromFeet = 0) : IRideGrid
    {
        public DateTime ValidUtc => valid;
        public double? Edr(GeoPoint at, int feet) => feet >= fromFeet ? edr : 0.05;
    }

    [Fact]
    public void The_profile_climbs_cruises_and_descends_and_estimates_cruise_when_none_is_filed()
    {
        Assert.Equal(0, RideProfile.PlannedFeet(0, 30_000, 0.2, 0.25));
        Assert.Equal(15_000, RideProfile.PlannedFeet(0.1, 30_000, 0.2, 0.25));
        Assert.Equal(30_000, RideProfile.PlannedFeet(0.5, 30_000, 0.2, 0.25));
        Assert.Equal(12_000, RideProfile.PlannedFeet(0.9, 30_000, 0.2, 0.25));

        var est = Build(null);
        Assert.Equal((24_000, false), (est.CruiseFeet, est.CruiseFiled));
        var filed = Build(33_000);
        Assert.Equal((33_000, true, "smooth"), (filed.CruiseFeet, filed.CruiseFiled, filed.Rating));
        Assert.Equal(RideProfile.SliceCount, filed.Slices.Count);
        Assert.All(filed.Slices, s => Assert.Equal(RideProfile.Calm, s.Edr, 3));
        Assert.StartsWith("Smooth: nothing reported", filed.Why);
    }

    [Fact]
    public void What_turbulence_feels_like_depends_on_the_aircraft_and_a_pilot_s_words_are_read_for_theirs()
    {
        Assert.Equal((Turbulence.Medium, Turbulence.Heavy, Turbulence.Light, Turbulence.Medium, Turbulence.Medium),
            (Turbulence.ClassOf("CRJ7"), Turbulence.ClassOf("B77W"), Turbulence.ClassOf("C172"), Turbulence.ClassOf("UAL1234"), Turbulence.ClassOf(null)));
        // The GTG nowcast's thresholds for a regional jet: light from 0.15, moderate from 0.20, severe from 0.44.
        Assert.Equal(("smooth", "light", "moderate", "severe"),
            (Turbulence.Rating(0.14, Turbulence.Medium), Turbulence.Rating(0.15, Turbulence.Medium), Turbulence.Rating(0.2, Turbulence.Medium), Turbulence.Rating(0.44, Turbulence.Medium)));
        // The same air is lighter for a wide-body.
        Assert.Equal("light", Turbulence.Rating(0.2, Turbulence.Heavy));

        // "LGT-MOD" sits where moderate starts, between light and moderate; a small plane's moderate is less than a jet's,
        // a wide-body's more.
        var lgt = Turbulence.ReportEdr("LGT", Turbulence.Medium)!.Value;
        var lgtMod = Turbulence.ReportEdr("LGT-MOD", Turbulence.Medium)!.Value;
        var mod = Turbulence.ReportEdr("MOD", Turbulence.Medium)!.Value;
        Assert.True(lgt < lgtMod && lgtMod < mod);
        Assert.True(Turbulence.ReportEdr("MOD", Turbulence.Light) < mod && mod < Turbulence.ReportEdr("MOD", Turbulence.Heavy));
        Assert.Equal("severe", Turbulence.Rating(Turbulence.ReportEdr("SEV", Turbulence.Medium)!.Value, Turbulence.Medium));
        Assert.Null(Turbulence.ReportEdr("", Turbulence.Medium));

        // On the map, the words: in-between ones go to the lighter side.
        Assert.Equal(("light", "moderate", "moderate", "severe", "smooth"),
            (FlightWeather.Rate("LGT-MOD"), FlightWeather.Rate("MOD"), FlightWeather.Rate("MOD-SEV"), FlightWeather.Rate("SEV"), FlightWeather.Rate("NEG")));
    }

    [Fact]
    public void An_advisory_counts_only_at_its_levels_where_the_route_passes_and_while_it_is_in_force()
    {
        var severe = new RideArea(Box(Mid, 0.6), "severe", 20_000, 30_000, "Severe turbulence (SIGMET)", "SIGMET", Now.AddHours(-1), Now.AddHours(3));
        var atCruise = Build(25_000, [severe]);
        Assert.Contains(atCruise.Rating, new[] { "moderate", "severe" });
        Assert.StartsWith("Moderate at cruise, from 1 advisory at your levels", atCruise.Why);
        var band = Assert.Single(atCruise.Bands);
        Assert.True(band.From > 0.2 && band.To < 0.8);
        Assert.Equal("smooth", atCruise.Slices[0].Rating); // not where the route meets it

        // Above it: the same area, but not at your levels. Over by the time you're there: not at all.
        Assert.Equal("smooth", Build(35_000, [severe]).Rating);
        Assert.Equal("smooth", Build(25_000, [severe with { UntilUtc = Now.AddMinutes(-10) }]).Rating);
    }

    [Fact]
    public void A_broad_forecast_counts_little_and_only_for_the_hour_you_are_there()
    {
        // Moderate in the broad forecast for the hour you fly: light on its own, less against a calm turbulence model.
        var forecast = new RideArea(Box(Mid, 0.6), "moderate", 20_000, 30_000, "Moderate turbulence forecast", "G-AIRMET", Now.AddHours(1));
        Assert.Equal("light", Build(25_000, [forecast]).Rating);
        Assert.Equal("smooth", Build(25_000, [forecast], grid: new Flat(0.08, Now)).Rating);
        // The forecast for 6 hours later isn't the one for your flight when an earlier hour is out.
        var later = forecast with { FromUtc = Now.AddHours(6), Area = Box(new(30, -90), 1) };
        Assert.Equal("light", Build(25_000, [forecast, later]).Rating);
        Assert.Equal("smooth", Build(25_000, [forecast with { Area = Box(new(30, -90), 1) }, later with { Area = Box(Mid, 0.6) }]).Rating);
    }

    [Fact]
    public void A_pilot_report_weighs_by_distance_altitude_and_age_and_a_smooth_one_counts_too()
    {
        RideReportPoint Report(string words, double minutesAgo, int feet = 25_000, GeoPoint? at = null) =>
            new(at ?? Mid, FlightWeather.Rate(words)!, feet, $"UA /TB {words}", Now.AddMinutes(-minutesAgo), words);

        // A fresh moderate report on the route at your altitude.
        var fresh = Build(25_000, reports: [Report("MOD", 10)]);
        Assert.Equal("moderate", fresh.Rating);
        Assert.StartsWith("Moderate at cruise, from 1 pilot report near your route and altitude", fresh.Why);
        Assert.Single(fresh.Points);
        // Three hours old, 8,000 ft below, or 120 nm away: it barely counts.
        Assert.NotEqual("moderate", Build(25_000, reports: [Report("MOD", 180)]).Rating);
        Assert.Equal("smooth", Build(25_000, reports: [Report("MOD", 10, 17_000)]).Rating);
        Assert.Equal("smooth", Build(25_000, reports: [Report("MOD", 10, at: new(Mid.Lat, Mid.Lon + 3))]).Rating);

        // A model that says moderate, and two fresh smooth reports right there: the reports win.
        var rough = new Flat(0.3, Now, fromFeet: 20_000);
        Assert.Equal("moderate", Build(25_000, grid: rough).Slices.First(s => s.Feet == 25_000).Rating);
        var told = Build(25_000, reports: [Report("NEG", 5), Report("NEG", 15)], grid: rough);
        Assert.NotEqual("moderate", told.Slices.MinBy(s => Math.Abs(s.Along - 0.5))!.Rating);

        // A small plane's moderate is a regional jet's light.
        var cessna = Report("MOD", 5) with { Reporter = Turbulence.Light };
        Assert.True(Build(25_000, reports: [cessna]).Slices.Max(s => s.Edr) < fresh.Slices.Max(s => s.Edr));
    }

    [Fact]
    public void The_turbulence_model_counts_less_the_further_ahead_you_will_be_there()
    {
        var model = new Flat(0.3, Now);
        Assert.Equal("moderate", Build(25_000, grid: model).Rating);
        Assert.Contains("NOAA's turbulence model (0 min old)", Build(25_000, grid: model).Why);
        // Six hours old by the time you fly: the calm baseline matters more.
        var old = Build(25_000, grid: new Flat(0.3, Now.AddHours(-6)));
        Assert.True(old.Slices.Max(s => s.Edr) < Build(25_000, grid: model).Slices.Max(s => s.Edr));
        // The same air is lighter in a wide-body.
        Assert.Equal("light", Build(25_000, grid: new Flat(0.22, Now), weightClass: Turbulence.Heavy).Rating);
    }

    [Fact]
    public void In_the_air_the_ride_is_where_the_plane_is_and_the_rest_at_the_altitude_it_is_level_at()
    {
        var model = new Flat(0.3, Now, fromFeet: 30_000);
        var live = new RideLive(new(A.Lat + 1.2, A.Lon + 0.45), 31_000, Level: true);
        var r = Build(25_000, grid: model, live: live);
        Assert.NotNull(r.Now);
        Assert.Equal(("moderate", 31_000), (r.Now!.Rating, r.Now.Feet));
        Assert.True(r.Now.Along is > 0.2 and < 0.4);
        // Ahead of the plane, slices are at the level it's flying, not the filed 25,000 ft.
        Assert.Equal(31_000, r.CruiseFeet);
        Assert.Contains(r.Slices, s => s.Along > 0.5 && s.Feet == 31_000);
        // Still climbing: no level, the plan stays.
        Assert.Equal(25_000, Build(25_000, grid: model, live: live with { Feet = 18_000, Level = false }).CruiseFeet);
    }

    [Fact]
    public void The_nowcast_grid_finds_the_cell_for_a_place_and_reads_between_levels()
    {
        // A small Lambert grid like NOAA's: 3 cells across from a corner, one standard parallel.
        var layers = new[] { new byte[] { 5, 5, 5, 5, 5, 5, 5, 5, 5 }, new byte[] { 10, 10, 10, 10, 40, 10, 10, 10, 10 } };
        var g = new LambertRideGrid(Now, 3, 3, 38, -105, 38.5, 262.5, 100_000, [10_000, 20_000], layers);
        var (i, j) = g.Cell(new(38, -105));
        Assert.Equal((0.0, 0.0), (Math.Round(i, 6), Math.Round(j, 6)));
        // The middle cell, a cell east and north of the corner.
        var middle = new GeoPoint(38.9, -103.85);
        var (mi, mj) = g.Cell(middle);
        Assert.Equal((1, 1), ((int)Math.Round(mi), (int)Math.Round(mj)));
        Assert.Equal(0.40, g.Edr(middle, 20_000)!.Value, 3);
        Assert.Equal(0.225, g.Edr(middle, 15_000)!.Value, 3);
        Assert.Equal(0.05, g.Edr(new(38, -105), 5_000)!.Value, 3);
        Assert.Null(g.Edr(new(30, -80), 20_000));
        // Under the ground there's nothing; between a buried level and one above it, the one above.
        var buried = new LambertRideGrid(Now, 3, 3, 38, -105, 38.5, 262.5, 100_000, [10_000, 20_000], [new byte[9], layers[1]]);
        Assert.Equal(0.40, buried.Edr(middle, 12_000)!.Value, 3);
        Assert.Null(new LambertRideGrid(Now, 3, 3, 38, -105, 38.5, 262.5, 100_000, [10_000], [new byte[9]]).Edr(middle, 10_000));
    }
}
