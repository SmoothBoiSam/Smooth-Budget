using SmoothBudget.Api.Flights;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// The schedule's times are local at each airport (DECISIONS.md 455): a day's report where its first flight leaves and its
/// release where its last lands, whatever the home time zone is.
/// </summary>
public class FlightTimesTests
{
    private static readonly TimeZoneInfo Home = TimeZoneInfo.FindSystemTimeZoneById("America/Denver");

    private static ScheduleLeg Leg(int seq, string from, string to, string dep, string arr) =>
        new(seq, (5000 + seq).ToString(System.Globalization.CultureInfo.InvariantCulture), from, to, TimeOnly.Parse(dep, System.Globalization.CultureInfo.InvariantCulture),
            TimeOnly.Parse(arr, System.Globalization.CultureInfo.InvariantCulture), 90, 90, false);

    [Fact]
    public void A_day_starting_in_Central_time_reports_and_releases_in_each_airports_own_time()
    {
        // Report 16:40 in Kansas City (Central, UTC-6 in January), release 20:40 in Salt Lake City (Mountain, UTC-7).
        var day = new DutyDay(new DateOnly(2027, 1, 12), new TimeOnly(16, 40), new TimeOnly(20, 40), 180, 180, 240, 300,
            [Leg(1, "MCI", "DEN", "17:25", "18:20"), Leg(2, "DEN", "SLC", "19:05", "20:25")]);
        var (report, release) = FlightsService.WindowUtc(day, Home);
        Assert.Equal(new DateTime(2027, 1, 12, 22, 40, 0, DateTimeKind.Utc), report);
        Assert.Equal(new DateTime(2027, 1, 13, 3, 40, 0, DateTimeKind.Utc), release);
    }

    [Fact]
    public void A_release_after_midnight_is_the_next_day()
    {
        var day = new DutyDay(new DateOnly(2027, 1, 12), new TimeOnly(18, 0), new TimeOnly(0, 30), 180, 180, 240, 390,
            [Leg(1, "DEN", "SLC", "19:00", "20:00"), Leg(2, "SLC", "DEN", "22:30", "00:15")]);
        var (report, release) = FlightsService.WindowUtc(day, Home);
        Assert.Equal(new DateTime(2027, 1, 13, 1, 0, 0, DateTimeKind.Utc), report);
        Assert.Equal(new DateTime(2027, 1, 13, 7, 30, 0, DateTimeKind.Utc), release);
    }

    [Fact]
    public void Thinning_keeps_the_ends_and_stays_within_room()
    {
        var all = Enumerable.Range(0, 1000).ToList();
        var thin = FlightLiveService.Thin(all, 200);
        Assert.True(thin.Count <= 200);
        Assert.Equal(0, thin[0]);
        Assert.Equal(999, thin[^1]);
        Assert.Equal(all.Take(5), FlightLiveService.Thin(all.Take(5).ToList(), 200));
        Assert.Empty(FlightLiveService.Thin(all, 0));
    }

    [Theory]
    [InlineData("CRJ550", "CRJ550")]
    [InlineData("E175", "E175")]
    [InlineData("CRJ", null)]
    [InlineData(null, null)]
    public void Only_a_type_the_app_can_name_is_shown(string? type, string? shown) => Assert.Equal(shown, FlightsService.Known(type));
}
