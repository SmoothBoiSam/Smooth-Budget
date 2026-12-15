using SmoothBudget.Core.Commute;
using SmoothBudget.Tests.Shared;

namespace SmoothBudget.Core.Tests;

/// <summary>The commute planner (L10, DECISIONS.md 416), on a made-up agency's schedule and live feed.</summary>
public class CommuteTests
{
    private static readonly Timetable Rtd = GtfsReader.Read(new MemoryStream(MadeUpTransit.Zip()), "Airport Station");
    private static readonly TimeZoneInfo Denver = TimeZoneInfo.FindSystemTimeZoneById("America/Denver");
    private static DateTime At(string s) => DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    private static string Hm(DateTime d) => d.ToString("MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void The_timetable_keeps_only_trains_to_the_airport_with_stations_along_the_line()
    {
        Assert.Equal("300", Rtd.Airport);
        Assert.Equal("America/Denver", Rtd.Zone);
        Assert.Equal(["Alpha Station", "Bravo Station", "Airport Station"], Rtd.Stations.Select(s => s.Name));
        Assert.DoesNotContain(Rtd.Trips, t => t.Id == "BUS-1");
        Assert.All(Rtd.Trips, t => Assert.Equal("A Line", t.Route));
        Assert.Equal(new DateOnly(2027, 12, 31), Rtd.Until);
        var wk = Rtd.Trips.First(t => t.Id == MadeUpTransit.Out("05:58"));
        Assert.Equal([("100", "101"), ("200", "201"), ("300", "301")], wk.Calls.Select(c => (c.Station, c.Stop)));
        Assert.Throws<InvalidDataException>(() => GtfsReader.Read(new MemoryStream(MadeUpTransit.Zip()), "Nowhere"));
    }

    [Theory]
    [InlineData("05:58:00", 5 * 3600 + 58 * 60)]
    [InlineData(" 5:58:00", 5 * 3600 + 58 * 60)]
    [InlineData("24:28:00", 24 * 3600 + 28 * 60)]
    [InlineData("", null)]
    [InlineData("5:58", null)]
    public void Times_past_midnight_count_on(string text, int? seconds) => Assert.Equal(seconds, GtfsReader.Seconds(text));

    [Fact]
    public void The_latest_train_that_makes_report_with_your_buffer_and_the_one_before_it()
    {
        // Report 07:15 less 15 buffer and 20 through the terminal: at the airport by 06:40.
        var plan = CommutePlanner.Out(Rtd, "200", At("2026-12-16 07:15"), minutesToStation: 12, minutesFromAirport: 20, bufferMinutes: 15)!;
        Assert.Equal("12-16 06:40", Hm(plan.ArriveBy));
        Assert.Equal(("12-16 06:08", "12-16 06:28"), (Hm(plan.Train.Departs), Hm(plan.Train.Arrives)));
        Assert.Equal("12-16 05:56", Hm(plan.LeaveBy));
        Assert.Equal("12-16 05:53", Hm(plan.Backup!.Departs));
        Assert.Equal("A Line", plan.Train.Trip.Route);
    }

    [Fact]
    public void A_train_after_midnight_belongs_to_the_day_before()
    {
        var plan = CommutePlanner.Out(Rtd, "200", At("2026-12-17 01:30"), 12, 20, 15)!;
        // The 24:13 from Alpha: Bravo at 00:23 and the airport at 00:43, on the 16th's service.
        Assert.Equal(("12-17 00:23", "12-17 00:43"), (Hm(plan.Train.Departs), Hm(plan.Train.Arrives)));
        Assert.Equal(new DateOnly(2026, 12, 16), plan.Train.ServiceDate);
    }

    [Fact]
    public void A_holiday_runs_the_service_the_agency_says()
    {
        // Christmas is a Friday here, run on the weekend service: trains every 30 minutes.
        var plan = CommutePlanner.Out(Rtd, "100", At("2026-12-25 07:15"), 10, 20, 15)!;
        Assert.Equal("12-25 06:00", Hm(plan.Train.Departs));
        Assert.Equal("12-25 05:30", Hm(plan.Backup!.Departs));
        Assert.Null(CommutePlanner.Out(Rtd, "100", At("2028-03-01 07:15"), 10, 20, 15)); // past the schedule's end
    }

    [Fact]
    public void Home_is_the_first_train_once_you_reach_the_station()
    {
        var home = CommutePlanner.Home(Rtd, "200", At("2026-12-18 22:50"), minutesFromAirport: 20, minutesToStation: 12)!;
        Assert.Equal(("12-18 23:15", "12-18 23:35"), (Hm(home.Train.Departs), Hm(home.Train.Arrives)));
        Assert.Equal("12-18 23:47", Hm(home.Home));
    }

    [Fact]
    public void The_live_feed_moves_a_late_train_and_a_cancelled_one_gives_the_next_option()
    {
        Func<TrainTime, TrainTime?> With(params MadeUpTransit.Update[] u)
        {
            var feed = LiveFeedReader.Read(MadeUpTransit.Feed(u)).ToDictionary(t => t.TripId);
            return x => CommutePlanner.Apply(x, feed, Denver);
        }
        var report = At("2026-12-16 07:15");
        var best = MadeUpTransit.Out("05:58");

        // Six minutes late at Alpha carries on to Bravo and the airport: still in time.
        var late = CommutePlanner.Out(Rtd, "200", report, 12, 20, 15, With(new MadeUpTransit.Update(best, "20261216", Stops: new MadeUpTransit.Stop(Seq: 1, DepartureDelay: 360))))!;
        Assert.Equal((best, "12-16 06:14", "12-16 06:34", 6, true), (late.Train.Trip.Id, Hm(late.Train.Departs), Hm(late.Train.Arrives), late.Train.LateMinutes, late.Train.Live));
        Assert.Equal("12-16 06:02", Hm(late.LeaveBy));

        // Fifteen late misses the time, so the train before it is the one.
        var tooLate = CommutePlanner.Out(Rtd, "200", report, 12, 20, 15, With(new MadeUpTransit.Update(best, Delay: 900)))!;
        Assert.Equal(MadeUpTransit.Out("05:43"), tooLate.Train.Trip.Id);

        // Cancelled, or skipping your station: the next option.
        Assert.Equal(MadeUpTransit.Out("05:43"), CommutePlanner.Out(Rtd, "200", report, 12, 20, 15, With(new MadeUpTransit.Update(best, Cancelled: true)))!.Train.Trip.Id);
        Assert.Equal(MadeUpTransit.Out("05:43"),
            CommutePlanner.Out(Rtd, "200", report, 12, 20, 15, With(new MadeUpTransit.Update(best, Stops: new MadeUpTransit.Stop(StopId: "201", Skipped: true))))!.Train.Trip.Id);

        // An update for another day's run of the same trip leaves this one alone.
        Assert.Equal(best, CommutePlanner.Out(Rtd, "200", report, 12, 20, 15, With(new MadeUpTransit.Update(best, "20261217", Cancelled: true)))!.Train.Trip.Id);
    }

    [Fact]
    public void The_live_feed_reads_times_delays_and_early_trains()
    {
        var epoch = new DateTimeOffset(2026, 12, 16, 13, 10, 0, TimeSpan.Zero).ToUnixTimeSeconds(); // 06:10 in Denver
        var trips = LiveFeedReader.Read(MadeUpTransit.Feed(
            new MadeUpTransit.Update("T1", "20261216", Stops: [new MadeUpTransit.Stop(Seq: 2, StopId: "201", DepartureTime: epoch), new MadeUpTransit.Stop(Seq: 3, ArrivalDelay: -60)]),
            new MadeUpTransit.Update("T2", Cancelled: true, Delay: 120)));
        Assert.Equal(2, trips.Count);
        Assert.Equal(("T1", "20261216", false), (trips[0].TripId, trips[0].StartDate, trips[0].Cancelled));
        Assert.Equal((2, "201", epoch), (trips[0].Stops[0].Seq, trips[0].Stops[0].Stop, trips[0].Stops[0].DepartureTime!.Value));
        Assert.Equal(-60, trips[0].Stops[1].ArrivalDelay);
        Assert.Equal((true, 120), (trips[1].Cancelled, trips[1].Delay!.Value));

        var best = MadeUpTransit.Out("05:58");
        var feed = LiveFeedReader.Read(MadeUpTransit.Feed(new MadeUpTransit.Update(best, Stops: new MadeUpTransit.Stop(Seq: 2, DepartureTime: epoch)))).ToDictionary(t => t.TripId);
        var plan = CommutePlanner.Out(Rtd, "200", At("2026-12-16 07:15"), 12, 20, 15, x => CommutePlanner.Apply(x, feed, Denver))!;
        Assert.Equal(("12-16 06:10", 2), (Hm(plan.Train.Departs), plan.Train.LateMinutes));
        Assert.Throws<InvalidDataException>(() => LiveFeedReader.Read([0x12, 0x05, 0x1a]));
    }
}
