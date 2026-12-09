namespace SmoothBudget.Core.Recurrence;

/// <summary>How a repeating thing repeats (Smooth Life plan 4.1, DECISIONS.md 331).</summary>
public enum RepeatKind
{
    /// <summary>Every N days counted from a fixed first day.</summary>
    EveryDays,
    /// <summary>Every week on the chosen weekdays.</summary>
    Weekly,
    /// <summary>Every month on one day (or the last day).</summary>
    Monthly,
    /// <summary>Every year on one month and day.</summary>
    Yearly,
    /// <summary>N days after the last time it was done, so a late one pushes the next one back.</summary>
    AfterDone,
}

/// <summary>
/// When something repeats, and how far it may move to land on a day you're home. Build one with the static helpers
/// (<see cref="EveryDays"/>, <see cref="Weekly"/>, <see cref="Monthly"/>, <see cref="Yearly"/>, <see cref="AfterDone"/>)
/// and add flex or grace with <c>with</c> or <see cref="Flex"/>.
/// </summary>
/// <param name="Every">Days for EveryDays and AfterDone.</param>
/// <param name="Anchor">EveryDays: a day it falls on.</param>
/// <param name="Weekdays">Weekly: the days it falls on.</param>
/// <param name="Day">Monthly and Yearly: the day of the month; <see cref="LastDay"/> means the month's last day. A day
/// past the month's end (the 31st in April) falls on its last day.</param>
/// <param name="Month">Yearly: the month (1-12).</param>
/// <param name="FlexEarly">How many days before its ideal date it may be planned.</param>
/// <param name="FlexLate">How many days after its ideal date it may be planned.</param>
/// <param name="GraceDays">Days past its planned date before it nags.</param>
public sealed record RecurrenceRule(
    RepeatKind Kind, int Every = 1, DateOnly? Anchor = null, IReadOnlyList<DayOfWeek>? Weekdays = null, int Day = 1, int Month = 1,
    int FlexEarly = 0, int FlexLate = 0, int GraceDays = 0)
{
    public const int LastDay = -1;

    public static RecurrenceRule EveryDays(int days, DateOnly anchor) => new(RepeatKind.EveryDays, Math.Max(1, days), anchor);
    public static RecurrenceRule Weekly(params DayOfWeek[] days) => new(RepeatKind.Weekly, Weekdays: days.Distinct().ToArray());
    public static RecurrenceRule Monthly(int day) => new(RepeatKind.Monthly, Day: day);
    public static RecurrenceRule Yearly(int month, int day) => new(RepeatKind.Yearly, Day: day, Month: month);
    public static RecurrenceRule AfterDone(int days) => new(RepeatKind.AfterDone, Math.Max(1, days));

    /// <summary>"Give or take <paramref name="days"/>": the same flex on both sides.</summary>
    public RecurrenceRule Flex(int days) => this with { FlexEarly = days, FlexLate = days };

    public bool IsFixed => Kind != RepeatKind.AfterDone;
}

/// <summary>What a day looks like for planning around trips (plan 4.1.1).</summary>
public enum DayStatus
{
    /// <summary>You're home (no duty, or home that morning or evening).</summary>
    Home,
    /// <summary>Reserve: you could be called, so it's used only when no clear home day fits.</summary>
    Maybe,
    /// <summary>Away flying, or a Days event marked Away.</summary>
    Away,
}

/// <summary>How a planned date fits.</summary>
public enum PlanFit
{
    /// <summary>On a home day inside the window.</summary>
    Home,
    /// <summary>On a reserve day inside the window: no home day fit.</summary>
    Maybe,
    /// <summary>Nothing fit inside the window: on the closest home day outside it (see <see cref="PlannedDate.DaysOutside"/>).</summary>
    Outside,
    /// <summary>No home day anywhere near: nothing planned.</summary>
    NoHomeDay,
}

/// <summary>One planned occurrence.</summary>
/// <param name="Ideal">The date it would fall on with no trips in the way.</param>
/// <param name="WindowStart">The earliest it may be planned (ideal less the early flex).</param>
/// <param name="WindowEnd">The latest it may be planned (ideal plus the late flex).</param>
/// <param name="Planned">The day it's planned for. Null only when <see cref="Fit"/> is NoHomeDay.</param>
/// <param name="DaysOutside">For Outside: days past the window's end (positive, "late by 2 days") or before its start
/// (negative). Zero otherwise.</param>
/// <param name="Missed">Moved: the day it was planned for, which went by without it being done (DECISIONS.md 401).</param>
public sealed record PlannedDate(DateOnly Ideal, DateOnly WindowStart, DateOnly WindowEnd, DateOnly? Planned, PlanFit Fit, int DaysOutside = 0, DateOnly? Missed = null);

/// <summary>Where a planned occurrence stands today.</summary>
/// <param name="DaysUntil">Days from today to the planned date: 0 today, negative when overdue.</param>
/// <param name="Nag">Overdue by more than the rule's grace.</param>
public sealed record DueState(int DaysUntil, bool Nag)
{
    public bool Overdue => DaysUntil < 0;

    /// <summary>"Due today", "Due tomorrow", "Due in 3 days", "1 day overdue".</summary>
    public string Label => DaysUntil switch
    {
        0 => "Due today",
        1 => "Due tomorrow",
        > 1 => $"Due in {DaysUntil} days",
        -1 => "1 day overdue",
        _ => $"{-DaysUntil} days overdue",
    };
}

/// <summary>
/// "When is this next due?" for anything that repeats, from bills to pet care (Smooth Life plan 4.1 and 4.1.1). Pure
/// functions, like PayCalendar: nothing here is stored. A plan is worked out every time, so a new schedule, an Away event
/// or a picked-up trip moves it at once.
/// </summary>
public static class Repeat
{
    /// <summary>How far past the window to look for a home day before giving up.</summary>
    public const int OutsideSearchDays = 60;

    /// <summary>
    /// The next ideal date. AfterDone: the last time it was done plus N days (today, if it's never been done). A fixed
    /// schedule: the first date whose window starts after the last time it was done, so doing it a little early inside
    /// its window counts for that date; never done, the first date on or after <paramref name="from"/>.
    /// </summary>
    public static DateOnly Ideal(RecurrenceRule rule, DateOnly? lastDone, DateOnly from)
    {
        if (rule.Kind == RepeatKind.AfterDone) return lastDone is { } done ? done.AddDays(rule.Every) : from;
        if (lastDone is not { } last) return FixedOnOrAfter(rule, from);
        // The first date whose window starts after the last done day: d - early > last, so d >= last + early + 1.
        return FixedOnOrAfter(rule, last.AddDays(rule.FlexEarly + 1));
    }

    /// <summary>The next occurrence, planned on a day you're home when <paramref name="availability"/> is given.</summary>
    public static PlannedDate Next(RecurrenceRule rule, DateOnly? lastDone, DateOnly from, Func<DateOnly, DayStatus>? availability = null) =>
        Plan(Ideal(rule, lastDone, from), rule.FlexEarly, rule.FlexLate, availability);

    /// <summary>
    /// Every occurrence planned between <paramref name="from"/> and <paramref name="to"/>, in order. AfterDone gives at
    /// most one, the next, since later ones follow from when it's actually done. A fixed schedule gives each date, each
    /// planned on its own.
    /// </summary>
    public static IReadOnlyList<PlannedDate> Occurrences(
        RecurrenceRule rule, DateOnly? lastDone, DateOnly from, DateOnly to, Func<DateOnly, DayStatus>? availability = null)
    {
        static bool Inside(PlannedDate p, DateOnly from, DateOnly to) => (p.Planned ?? p.Ideal) >= from && (p.Planned ?? p.Ideal) <= to;
        var list = new List<PlannedDate>();
        var next = Next(rule, lastDone, from, availability);
        if (!rule.IsFixed)
        {
            if (Inside(next, from, to)) list.Add(next);
            return list;
        }
        // Each later date, up to the range's end plus its flex (a date just past the range can be planned inside it).
        for (var ideal = next.Ideal; ideal <= to.AddDays(rule.FlexEarly); ideal = FixedOnOrAfter(rule, ideal.AddDays(1)))
        {
            var p = ideal == next.Ideal ? next : Plan(ideal, rule.FlexEarly, rule.FlexLate, availability);
            if (Inside(p, from, to)) list.Add(p);
        }
        return list;
    }

    /// <summary>
    /// Plans one date (plan 4.1.1): the home day in the window closest to the ideal date, the earlier one on a tie (doing it
    /// the day before you leave beats doing it late). Then a reserve ("maybe") day the same way. Then the closest home day
    /// outside the window, flagged with how far outside it is. Then nothing.
    /// </summary>
    public static PlannedDate Plan(DateOnly ideal, int flexEarly, int flexLate, Func<DateOnly, DayStatus>? availability)
    {
        var start = ideal.AddDays(-Math.Max(0, flexEarly));
        var end = ideal.AddDays(Math.Max(0, flexLate));
        if (availability is null) return new(ideal, start, end, ideal, PlanFit.Home);

        foreach (var (want, fit) in new[] { (DayStatus.Home, PlanFit.Home), (DayStatus.Maybe, PlanFit.Maybe) })
            if (ClosestInWindow(ideal, start, end, d => availability(d) == want) is { } day)
                return new(ideal, start, end, day, fit);

        for (var k = 1; k <= OutsideSearchDays; k++)
        {
            if (availability(start.AddDays(-k)) == DayStatus.Home) return new(ideal, start, end, start.AddDays(-k), PlanFit.Outside, -k);
            if (availability(end.AddDays(k)) == DayStatus.Home) return new(ideal, start, end, end.AddDays(k), PlanFit.Outside, k);
        }
        return new(ideal, start, end, null, PlanFit.NoHomeDay);
    }

    /// <summary>
    /// A planned day that went by without it being done moves to the next open day (DECISIONS.md 401): today or the first
    /// day after it you're home, else the first reserve day, else today. Not missed (today or later), it stays as planned.
    /// </summary>
    public static PlannedDate Reschedule(PlannedDate plan, DateOnly today, Func<DateOnly, DayStatus>? availability)
    {
        var was = plan.Planned ?? plan.Ideal;
        if (was >= today) return plan;
        DateOnly? First(DayStatus want)
        {
            for (var k = 0; k <= OutsideSearchDays; k++)
                if (availability!(today.AddDays(k)) == want) return today.AddDays(k);
            return null;
        }
        var (day, fit) = availability is null ? (today, PlanFit.Home)
            : First(DayStatus.Home) is { } home ? (home, PlanFit.Home)
            : First(DayStatus.Maybe) is { } maybe ? (maybe, PlanFit.Maybe)
            : (today, PlanFit.Home);
        return plan with { Planned = day, Fit = fit, DaysOutside = 0, Missed = was };
    }

    /// <summary>Where a planned occurrence stands today, and whether it's past its grace.</summary>
    public static DueState Status(PlannedDate plan, DateOnly today, int graceDays = 0)
    {
        var until = (plan.Planned ?? plan.Ideal).DayNumber - today.DayNumber;
        return new DueState(until, until < -Math.Max(0, graceDays));
    }

    private static DateOnly? ClosestInWindow(DateOnly ideal, DateOnly start, DateOnly end, Func<DateOnly, bool> ok)
    {
        var reach = Math.Max(ideal.DayNumber - start.DayNumber, end.DayNumber - ideal.DayNumber);
        for (var k = 0; k <= reach; k++)
        {
            var before = ideal.AddDays(-k);
            if (before >= start && ok(before)) return before;
            var after = ideal.AddDays(k);
            if (k > 0 && after <= end && ok(after)) return after;
        }
        return null;
    }

    /// <summary>The first date of a fixed schedule on or after <paramref name="day"/>.</summary>
    public static DateOnly FixedOnOrAfter(RecurrenceRule rule, DateOnly day)
    {
        switch (rule.Kind)
        {
            case RepeatKind.EveryDays:
            {
                var anchor = rule.Anchor ?? day;
                var gap = day.DayNumber - anchor.DayNumber;
                // Round up to the next whole step (C#'s division already rounds a negative gap up, toward zero).
                var steps = gap >= 0 ? (gap + rule.Every - 1) / rule.Every : gap / rule.Every;
                return anchor.AddDays(steps * rule.Every);
            }
            case RepeatKind.Weekly:
            {
                var days = rule.Weekdays is { Count: > 0 } w ? w : [day.DayOfWeek];
                for (var k = 0; k < 7; k++)
                    if (days.Contains(day.AddDays(k).DayOfWeek)) return day.AddDays(k);
                return day;
            }
            case RepeatKind.Monthly:
            {
                var d = InMonth(day.Year, day.Month, rule.Day);
                if (d >= day) return d;
                var next = new DateOnly(day.Year, day.Month, 1).AddMonths(1);
                return InMonth(next.Year, next.Month, rule.Day);
            }
            case RepeatKind.Yearly:
            {
                var d = InMonth(day.Year, rule.Month, rule.Day);
                return d >= day ? d : InMonth(day.Year + 1, rule.Month, rule.Day);
            }
            default:
                return day;
        }
    }

    private static DateOnly InMonth(int year, int month, int day)
    {
        var last = DateTime.DaysInMonth(year, month);
        return new DateOnly(year, month, day == RecurrenceRule.LastDay || day > last ? last : Math.Max(1, day));
    }
}
