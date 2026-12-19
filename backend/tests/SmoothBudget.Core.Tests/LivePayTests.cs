using SmoothBudget.Core.Pay;

namespace SmoothBudget.Core.Tests;

/// <summary>Pay from what flew (L13, DECISIONS.md 432), by the compensation rules. The trip is invented.</summary>
public class LivePayTests
{
    private static readonly DateOnly Day = new(2027, 3, 3);
    private static readonly PayRules Rules = PayRules.Default;

    /// <summary>A one-day trip: report 06:00, two one-hour legs (07:00 and 09:00), a deadhead home at 11:00; the 4:12 minimum day.</summary>
    private static Pairing Trip()
    {
        var legs = new List<ScheduleLeg>
        {
            new(1, "5001", "DEN", "COS", new(7, 0), new(8, 0), 60, 60, false),
            new(2, "5002", "COS", "DEN", new(9, 0), new(10, 0), 60, 60, false),
            new(3, "5003", "DEN", "GJT", new(11, 0), new(12, 0), 60, 60, true),
        };
        var day = new DutyDay(Day, new(6, 0), new(12, 15), 180, 180, 252, 375, legs);
        return new Pairing("P1 03/03", "P1", Day.ToDateTime(new TimeOnly(6, 0)), 180, 252, 375, [day]);
    }

    /// <summary>Scheduled arrivals, for how late each leg got in.</summary>
    private static readonly Dictionary<string, TimeOnly> Arrives = new() { ["5001"] = new(8, 0), ["5002"] = new(10, 0), ["5003"] = new(12, 0) };

    private static Dictionary<(DateOnly, string, string), LegActual> Flew(params (string Flight, string Origin, int OutH, int OutM, int InH, int InM, bool Cancelled)[] legs) =>
        legs.ToDictionary(l => (Day, l.Flight, l.Origin), l => new LegActual(Day.ToDateTime(new TimeOnly(l.OutH, l.OutM)), Day.ToDateTime(new TimeOnly(l.InH, l.InM)), l.Cancelled,
            InLateMinutes: (int)(new TimeOnly(l.InH, l.InM) - Arrives[l.Flight]).TotalMinutes));

    [Fact]
    public void Nothing_flown_yet_changes_nothing()
    {
        var (p, live) = LivePay.Adjust(Trip(), new Dictionary<(DateOnly, string, string), LegActual>(), Rules);
        Assert.False(live);
        Assert.Equal(252, p.CreditMinutes);
    }

    [Fact]
    public void A_long_leg_credits_its_actual_block_but_the_minimum_day_still_wins_when_it_is_more()
    {
        var (p, live) = LivePay.Adjust(Trip(), Flew(("5001", "DEN", 7, 0, 8, 40, false), ("5002", "COS", 9, 0, 10, 0, false)), Rules);
        Assert.True(live);
        Assert.Equal((100, 60, 60), (p.Days[0].Legs[0].CreditMinutes, p.Days[0].Legs[1].CreditMinutes, p.Days[0].Legs[2].CreditMinutes));
        Assert.Equal(252, p.Days[0].CreditMinutes); // 3:40 of legs is less than the 4:12 day
        Assert.Equal(252, p.CreditMinutes);
    }

    [Fact]
    public void A_long_day_pays_one_hour_for_every_two_of_duty_and_the_trip_covers_the_time_away()
    {
        // The deadhead home gets in at 21:00: released 21:15, 15:15 of duty, so 7:37 of credit. A deadhead credits its
        // scheduled block however late it runs.
        var (p, _) = LivePay.Adjust(Trip(), Flew(("5001", "DEN", 7, 0, 8, 0, false), ("5002", "COS", 9, 0, 10, 0, false), ("5003", "DEN", 19, 0, 21, 0, false)), Rules);
        Assert.Equal(60, p.Days[0].Legs[2].CreditMinutes);
        Assert.Equal((915, 457), (p.Days[0].DutyMinutes, p.Days[0].CreditMinutes));
        Assert.Equal((915, 457), (p.TafbMinutes, p.CreditMinutes));
        Assert.Equal(new TimeOnly(21, 15), p.Days[0].Release);
    }

    [Fact]
    public void A_cancelled_leg_keeps_its_credit_and_pay_never_drops_below_the_schedule()
    {
        var (p, _) = LivePay.Adjust(Trip(), Flew(("5001", "DEN", 7, 0, 7, 50, false), ("5002", "COS", 9, 0, 9, 0, true)), Rules);
        Assert.Equal((60, 60), (p.Days[0].Legs[0].CreditMinutes, p.Days[0].Legs[1].CreditMinutes)); // early and cancelled: as scheduled
        Assert.True(p.CreditMinutes >= 252);
    }

    [Fact]
    public void Holding_pays_the_flat_rate_by_the_minute()
    {
        Assert.Equal(15_00, LivePay.Holding(60, Rules));
        Assert.Equal(1_75, LivePay.Holding(7, Rules));
    }
}
