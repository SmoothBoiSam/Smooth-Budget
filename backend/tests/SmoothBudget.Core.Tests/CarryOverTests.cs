using SmoothBudget.Core.Pay;

namespace SmoothBudget.Core.Tests;

/// <summary>A trip across the end of a month is in both months' schedules (DECISIONS.md 460).</summary>
public class CarryOverTests
{
    private static readonly PayRules Rules = PayRules.Default;
    private static readonly PayProfileInput Profile = new(Rules.RateFor(1));

    private static DutyDay Day(DateOnly d) => new(d, new(8, 0), new(16, 0), 240, 240, 300, 480,
        [new ScheduleLeg(1, "1234", "AAA", "BBB", new(9, 0), new(11, 0), 120, 150, false), new ScheduleLeg(2, "1235", "BBB", "AAA", new(12, 0), new(14, 0), 120, 150, false)]);

    // Mar 30 – Apr 1: 300 a day, and a 100-minute guarantee top-up on its last day.
    private static readonly Pairing Carried = new("T100 03/30", "T100", new DateTime(2027, 3, 30, 8, 0, 0), 720, 1_000, 3_360,
        [Day(new(2027, 3, 30)), Day(new(2027, 3, 31)), Day(new(2027, 4, 1))]);
    private static readonly Pairing AprilTrip = new("T200 04/10", "T200", new DateTime(2027, 4, 10, 8, 0, 0), 240, 300, 480, [Day(new(2027, 4, 10))]);

    private static ScheduleMonthInput Month(int month, IReadOnlySet<string>? dropped = null, params Pairing[] trips) =>
        new(new ParsedSchedule(2027, month, "test", [], trips, [], []), false, new HashSet<string>(), new HashSet<string>(), dropped);

    private static Dictionary<(int, int), ScheduleMonthInput> Both(IReadOnlySet<string>? marchDropped = null) => new()
    {
        [(2027, 3)] = Month(3, marchDropped, Carried),
        [(2027, 4)] = Month(4, null, Carried, AprilTrip),
    };

    private static long Regular(PayPeriod p, ScheduleMonthInput m) =>
        PayEngine.Gross(p, m, Profile, Rules).Lines.Where(l => l.Name == Rules.Lines.Regular).Sum(l => l.Cents);

    [Fact]
    public void A_trip_in_both_months_is_listed_once_from_the_month_it_starts_in()
    {
        var trips = CarryOver.Unique(Both());
        Assert.Equal([("T100", 3), ("T200", 4)], trips.Select(t => (t.Pairing.Code, t.Month)));

        // Only next month's schedule uploaded: its copy is the trip.
        var april = CarryOver.Unique(new Dictionary<(int, int), ScheduleMonthInput> { [(2027, 4)] = Month(4, null, Carried) });
        Assert.Equal(4, Assert.Single(april).Month);
    }

    [Fact]
    public void Its_hours_are_paid_once_each_in_the_month_they_fly()
    {
        var months = CarryOver.Shared(Both());
        var march = months[(2027, 3)];
        var april = months[(2027, 4)];

        // Each month's credit is its own days; the top-up goes with the last day.
        Assert.Equal(600, PayEngine.MonthCreditMinutes(march));
        Assert.Equal(400 + 300, PayEngine.MonthCreditMinutes(april));

        // The Mar 16–31 check pays March's two days, the Apr 1–15 check April's day and the top-up: the trip once in all.
        var lateMarch = PayCalendar.PeriodContaining(new(2027, 3, 20), Rules);
        var earlyApril = PayCalendar.PeriodContaining(new(2027, 4, 1), Rules);
        Assert.Equal(Hm.Pay(600, Profile.RateCentsPerHour), Regular(lateMarch, march));
        Assert.Equal(Hm.Pay(400 + 300, Profile.RateCentsPerHour), Regular(earlyApril, april));
    }

    [Fact]
    public void Each_months_schedule_shows_its_own_part_of_the_trip()
    {
        var march = PayEngine.PartIn(Carried, Month(3, null, Carried).Schedule, false, Profile, Rules);
        var april = PayEngine.PartIn(Carried, Month(4, null, Carried).Schedule, false, Profile, Rules);
        // March: two days and the time away until midnight Mar 31; April: the last day, its top-up and the rest of the time away.
        Assert.Equal((600, 2_400, 4, false), (march.CreditMinutes, march.AwayMinutes, march.RevenueLegs, march.Whole));
        Assert.Equal((400, 960, 2, false), (april.CreditMinutes, april.AwayMinutes, april.RevenueLegs, april.Whole));
        var whole = PayEngine.Trip(Carried, false, Profile, Rules).TotalCents;
        Assert.InRange(march.Pay.TotalCents + april.Pay.TotalCents, whole - 2, whole + 2); // the two parts are the trip, to the cent's rounding
        Assert.True(PayEngine.PartIn(AprilTrip, Month(4, null, AprilTrip).Schedule, false, Profile, Rules).Whole);
    }

    [Fact]
    public void Dropping_it_in_one_month_drops_it_in_both()
    {
        var months = CarryOver.Shared(Both(marchDropped: new HashSet<string> { Carried.Key }));
        Assert.True(Assert.Single(CarryOver.Unique(months), t => t.Pairing.Code == "T100").Dropped);
        Assert.Equal(300, PayEngine.MonthCreditMinutes(months[(2027, 4)])); // only the other April trip
        Assert.Equal(Hm.Pay(300, Profile.RateCentsPerHour), Regular(PayCalendar.PeriodContaining(new(2027, 4, 1), Rules), months[(2027, 4)]));
    }
}
