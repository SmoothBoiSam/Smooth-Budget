namespace SmoothBudget.Core.Pay;

/// <summary>
/// A trip across the end of a month (a carry-out, then the next month's carry-in) is in both months' schedules, whole
/// (DECISIONS.md 460). It's one trip: listed once, its overtime and dropped marks shared by both copies, and its hours
/// credited to the month each day is in, as the pay rules say.
/// </summary>
public static class CarryOver
{
    /// <summary>One trip as everything outside pay sees it.</summary>
    /// <param name="Year">The month whose schedule this copy is from: the month it starts in, if that one's uploaded.</param>
    public sealed record Trip(int Year, int Month, Pairing Pairing, bool Dropped);

    /// <summary>
    /// Each trip once: the copy from the month it starts in, else the one with the most days.
    /// </summary>
    public static List<Trip> Unique(IReadOnlyDictionary<(int Year, int Month), ScheduleMonthInput> months) =>
        Shared(months).SelectMany(m => m.Value.Schedule.Pairings
                .Select(p => new Trip(m.Key.Year, m.Key.Month, p, m.Value.DroppedKeys?.Contains(p.Key) == true)))
            .GroupBy(t => Id(t.Pairing))
            .Select(g => g.OrderByDescending(t => t.Year == g.Key.Day.Year && t.Month == g.Key.Day.Month).ThenByDescending(t => t.Pairing.Days.Count).First())
            .OrderBy(t => t.Pairing.Start).ToList();

    /// <summary>
    /// Each month as it was imported, with a carried-over trip dropped or marked overtime in both months when it is in
    /// either: you mark it once, wherever you see it.
    /// </summary>
    public static Dictionary<(int Year, int Month), ScheduleMonthInput> Shared(IReadOnlyDictionary<(int Year, int Month), ScheduleMonthInput> months)
    {
        var copies = months.SelectMany(m => m.Value.Schedule.Pairings.Select(p => (Month: m.Key, Input: m.Value, Pairing: p)))
            .GroupBy(x => Id(x.Pairing)).Where(g => g.Count() > 1).ToList();
        if (copies.Count == 0) return months.ToDictionary(m => m.Key, m => m.Value);

        var dropped = months.ToDictionary(m => m.Key, m => new HashSet<string>(m.Value.DroppedKeys ?? new HashSet<string>()));
        var overtime = months.ToDictionary(m => m.Key, m => new HashSet<string>(m.Value.OvertimeKeys));
        foreach (var g in copies)
        {
            var isDropped = g.Any(x => x.Input.DroppedKeys?.Contains(x.Pairing.Key) == true);
            var isOvertime = g.Any(x => x.Input.OvertimeKeys.Contains(x.Pairing.Key));
            foreach (var x in g)
            {
                if (isDropped) dropped[x.Month].Add(x.Pairing.Key);
                if (isOvertime) overtime[x.Month].Add(x.Pairing.Key);
            }
        }
        return months.ToDictionary(m => m.Key, m => m.Value with { DroppedKeys = dropped[m.Key], OvertimeKeys = overtime[m.Key] });
    }

    /// <summary>The same trip in two months' schedules: its code and the day it starts.</summary>
    public static (string Code, DateOnly Day) Id(Pairing p) => (p.Code, DateOnly.FromDateTime(p.Start));

    /// <summary>A day counts toward its own month's credit: hours flown in a month are credited to that month.</summary>
    public static bool InMonth(ParsedSchedule s, DateOnly day) => day.Year == s.Year && day.Month == s.Month;
}
