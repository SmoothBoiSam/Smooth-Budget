using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Core.Tests;

/// <summary>
/// Smooth Life L1 (plan 4.1 and 4.1.1, DECISIONS.md 331): repeating dates, flex, and planning on days you're home. Every
/// schedule here is made up.
/// </summary>
public class RecurrenceTests
{
    private static DateOnly D(int month, int day) => new(2027, month, day);
    private static DateTime At(int month, int day, int hour, int minute = 0) => new(2027, month, day, hour, minute, 0);

    // ---- Fixed schedules and from-last-done ----

    [Fact]
    public void Monthly_on_the_31st_falls_on_each_months_last_day()
    {
        var rule = RecurrenceRule.Monthly(31);
        Assert.Equal(D(2, 28), Repeat.Ideal(rule, null, D(2, 1)));
        Assert.Equal(D(4, 30), Repeat.Ideal(rule, null, D(4, 1)));
        Assert.Equal(D(5, 31), Repeat.Ideal(RecurrenceRule.Monthly(RecurrenceRule.LastDay), null, D(5, 2)));
    }

    [Fact]
    public void Weekly_every_N_days_and_yearly_find_the_next_date()
    {
        Assert.Equal(D(3, 5), Repeat.Ideal(RecurrenceRule.Weekly(DayOfWeek.Friday, DayOfWeek.Monday), null, D(3, 3))); // a Wednesday
        Assert.Equal(D(3, 15), Repeat.Ideal(RecurrenceRule.EveryDays(14, D(3, 1)), null, D(3, 2)));
        Assert.Equal(D(2, 15), Repeat.Ideal(RecurrenceRule.EveryDays(14, D(3, 1)), null, D(2, 10))); // before the anchor
        Assert.Equal(new DateOnly(2028, 2, 29), Repeat.Ideal(RecurrenceRule.Yearly(2, 29), null, D(3, 1)));
        Assert.Equal(D(2, 28), Repeat.Ideal(RecurrenceRule.Yearly(2, 29), null, D(1, 1))); // not a leap year
    }

    [Fact]
    public void From_last_done_counts_from_the_day_it_was_actually_done()
    {
        var feed = RecurrenceRule.AfterDone(10);
        Assert.Equal(D(3, 11), Repeat.Ideal(feed, D(3, 1), D(3, 5)));
        Assert.Equal(D(3, 14), Repeat.Ideal(feed, D(3, 4), D(3, 5))); // done late: the next one moves back
        Assert.Equal(D(3, 5), Repeat.Ideal(feed, null, D(3, 5))); // never done: due now
    }

    [Fact]
    public void A_fixed_date_done_early_inside_its_window_counts_for_that_date()
    {
        var rent = RecurrenceRule.Monthly(1).Flex(3);
        Assert.Equal(D(4, 1), Repeat.Ideal(rent, D(2, 27), D(2, 27))); // the Mar 1 one is done
        Assert.Equal(D(3, 1), Repeat.Ideal(rent, D(2, 20), D(2, 20))); // too early to count for Mar 1
    }

    [Fact]
    public void Occurrences_lists_each_fixed_date_but_only_the_next_from_last_done()
    {
        var weekly = Repeat.Occurrences(RecurrenceRule.Weekly(DayOfWeek.Monday), null, D(3, 1), D(3, 31));
        Assert.Equal([D(3, 1), D(3, 8), D(3, 15), D(3, 22), D(3, 29)], weekly.Select(p => p.Planned!.Value));
        var feeds = Repeat.Occurrences(RecurrenceRule.AfterDone(10), D(3, 1), D(3, 1), D(3, 31));
        Assert.Equal(D(3, 11), Assert.Single(feeds).Planned);
    }

    // ---- Flex and home days ----

    [Fact]
    public void With_no_trips_it_lands_on_the_ideal_date()
    {
        var p = Repeat.Next(RecurrenceRule.AfterDone(10).Flex(3), D(3, 1), D(3, 1), HomeDays.From([]));
        Assert.Equal((D(3, 11), PlanFit.Home, D(3, 8), D(3, 14)), (p.Planned!.Value, p.Fit, p.WindowStart, p.WindowEnd));
    }

    [Fact]
    public void A_late_report_leaves_the_first_day_home_and_an_early_one_doesnt()
    {
        var rule = RecurrenceRule.AfterDone(10).Flex(3); // ideal Mar 11
        var lateReport = HomeDays.From([new AwayTrip(At(3, 11, 13, 30), At(3, 13, 16, 0))]);
        Assert.Equal(D(3, 11), Repeat.Next(rule, D(3, 1), D(3, 1), lateReport).Planned);

        var earlyReport = HomeDays.From([new AwayTrip(At(3, 11, 5, 45), At(3, 13, 21, 0))]);
        // Away Mar 11-13: the 10th is 1 day before the ideal date, the 14th 3 days after, so the 10th wins.
        Assert.Equal(D(3, 10), Repeat.Next(rule, D(3, 1), D(3, 1), earlyReport).Planned);
    }

    [Fact]
    public void An_early_release_leaves_the_last_day_home_and_a_late_one_doesnt()
    {
        var rule = new RecurrenceRule(RepeatKind.AfterDone, 10, FlexEarly: 0, FlexLate: 4); // can't go early; ideal Mar 11
        var trip = (int releaseHour) => HomeDays.From([new AwayTrip(At(3, 9, 6, 0), At(3, 12, releaseHour, 0))]);
        Assert.Equal(D(3, 12), Repeat.Next(rule, D(3, 1), D(3, 1), trip(17)).Planned);
        Assert.Equal(D(3, 13), Repeat.Next(rule, D(3, 1), D(3, 1), trip(19)).Planned);
    }

    [Fact]
    public void A_one_day_trip_is_home_if_either_end_leaves_time_at_home()
    {
        var rule = RecurrenceRule.AfterDone(10); // no flex: Mar 11 or nothing in the window
        var turn = HomeDays.From([new AwayTrip(At(3, 11, 5, 0), At(3, 11, 14, 0))]); // home by the afternoon
        Assert.Equal((D(3, 11), PlanFit.Home), (Repeat.Next(rule, D(3, 1), D(3, 1), turn).Planned!.Value, Repeat.Next(rule, D(3, 1), D(3, 1), turn).Fit));
        var allDay = HomeDays.From([new AwayTrip(At(3, 11, 5, 0), At(3, 11, 22, 0))]);
        Assert.NotEqual(PlanFit.Home, Repeat.Next(rule, D(3, 1), D(3, 1), allDay).Fit);
    }

    [Fact]
    public void On_a_tie_the_earlier_day_wins()
    {
        // Away only on the ideal day: the day before and the day after are equally close.
        var away = HomeDays.From([new AwayTrip(At(3, 11, 6, 0), At(3, 11, 22, 0))]);
        Assert.Equal(D(3, 10), Repeat.Next(RecurrenceRule.AfterDone(10).Flex(2), D(3, 1), D(3, 1), away).Planned);
    }

    [Fact]
    public void Reserve_days_are_used_only_when_no_home_day_fits()
    {
        var rule = RecurrenceRule.AfterDone(10).Flex(2); // window Mar 9-13
        var reserveAll = HomeDays.From([], reserveDays: Days(D(3, 9), D(3, 13)));
        var p = Repeat.Next(rule, D(3, 1), D(3, 1), reserveAll);
        Assert.Equal((D(3, 11), PlanFit.Maybe), (p.Planned!.Value, p.Fit));

        // A home day at the window's edge beats a reserve day on the ideal date.
        var oneHome = HomeDays.From([], reserveDays: Days(D(3, 9), D(3, 12)));
        var q = Repeat.Next(rule, D(3, 1), D(3, 1), oneHome);
        Assert.Equal((D(3, 13), PlanFit.Home), (q.Planned!.Value, q.Fit));
    }

    [Fact]
    public void Days_marked_away_count_as_away()
    {
        var vacation = HomeDays.From([], awayDays: [(D(3, 9), D(3, 12))]);
        Assert.Equal(D(3, 13), Repeat.Next(RecurrenceRule.AfterDone(10).Flex(2), D(3, 1), D(3, 1), vacation).Planned);
    }

    [Fact]
    public void When_nothing_fits_it_goes_on_the_closest_home_day_outside_and_says_how_far()
    {
        var rule = new RecurrenceRule(RepeatKind.AfterDone, 10, FlexEarly: 1, FlexLate: 1); // window Mar 10-12
        var longTrip = HomeDays.From([new AwayTrip(At(3, 7, 6, 0), At(3, 13, 22, 0))]); // away Mar 7-13
        var p = Repeat.Next(rule, D(3, 1), D(3, 1), longTrip);
        Assert.Equal((D(3, 14), PlanFit.Outside, 2), (p.Planned!.Value, p.Fit, p.DaysOutside)); // late by 2 days

        var monthAway = HomeDays.From([], awayDays: [(D(1, 1), D(6, 30))]);
        var none = Repeat.Next(rule, D(3, 1), D(3, 1), monthAway);
        Assert.Equal((null, PlanFit.NoHomeDay), (none.Planned, none.Fit));
    }

    [Fact]
    public void A_trip_that_releases_after_midnight_keeps_the_next_morning_away()
    {
        var redEye = HomeDays.From([new AwayTrip(At(3, 10, 14, 0), At(3, 11, 1, 30))]);
        Assert.Equal(DayStatus.Home, redEye(D(3, 10))); // reported in the afternoon
        Assert.Equal(DayStatus.Home, redEye(D(3, 11))); // released 01:30, home that evening
        var longer = HomeDays.From([new AwayTrip(At(3, 10, 14, 0), At(3, 12, 19, 0))]);
        Assert.Equal(DayStatus.Away, longer(D(3, 11)));
    }

    [Fact]
    public void Cutoffs_can_be_changed()
    {
        var trip = new AwayTrip(At(3, 11, 10, 0), At(3, 13, 20, 0));
        Assert.Equal(DayStatus.Away, HomeDays.From([trip])(D(3, 11)));
        var relaxed = HomeDays.From([trip], cutoffs: new HomeDayCutoffs(new TimeOnly(9, 0), new TimeOnly(21, 0)));
        Assert.Equal((DayStatus.Home, DayStatus.Home), (relaxed(D(3, 11)), relaxed(D(3, 13))));
    }

    [Fact]
    public void A_missed_day_moves_to_the_next_open_day()
    {
        // DECISIONS.md 401: planned for 3/3 and not done by 3/5, while away 3/5 to 3/7: it moves to 3/8, the first day home.
        Func<DateOnly, DayStatus> home = d => d >= D(3, 5) && d <= D(3, 7) ? DayStatus.Away : DayStatus.Home;
        var plan = Repeat.Plan(D(3, 3), 0, 1, home);
        var moved = Repeat.Reschedule(plan, D(3, 5), home);
        Assert.Equal((D(3, 8), PlanFit.Home, (DateOnly?)D(3, 3), D(3, 3)), (moved.Planned, moved.Fit, moved.Missed, moved.Ideal));
        // Home today: today. Not missed yet: as planned.
        Assert.Equal(D(3, 4), Repeat.Reschedule(plan, D(3, 4), _ => DayStatus.Home).Planned);
        Assert.Equal(plan, Repeat.Reschedule(plan, D(3, 3), home));
    }

    // ---- Due and grace ----

    [Fact]
    public void Status_says_when_its_due_and_nags_only_past_the_grace()
    {
        var p = Repeat.Next(RecurrenceRule.AfterDone(10), D(3, 1), D(3, 1));
        Assert.Equal("Due in 3 days", Repeat.Status(p, D(3, 8)).Label);
        Assert.Equal("Due tomorrow", Repeat.Status(p, D(3, 10)).Label);
        Assert.Equal("Due today", Repeat.Status(p, D(3, 11)).Label);
        var late = Repeat.Status(p, D(3, 13), graceDays: 2);
        Assert.Equal(("2 days overdue", true, false), (late.Label, late.Overdue, late.Nag));
        Assert.True(Repeat.Status(p, D(3, 14), graceDays: 2).Nag);
    }

    private static List<DateOnly> Days(DateOnly from, DateOnly to)
    {
        var list = new List<DateOnly>();
        for (var d = from; d <= to; d = d.AddDays(1)) list.Add(d);
        return list;
    }
}
