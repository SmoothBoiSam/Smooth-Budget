namespace SmoothBudget.Core.Pay;

/// <summary>
/// One leg as live flight data saw it (L13): when it left the gate and got to the next one (any one zone: only the time
/// between them is used), how many minutes after its scheduled arrival it got in (the schedule prints each airport's local
/// time, so lateness is worked out where the zones are known), whether it was cancelled, and holding you entered.
/// </summary>
public sealed record LegActual(DateTime? Out, DateTime? In, bool Cancelled, int HoldingMinutes = 0, int? InLateMinutes = null);

/// <summary>
/// Pay from live flight data (L13, DECISIONS.md 432), by the flight attendant policy manual's compensation rules: a leg
/// credits the greater of its scheduled (historical) block and its actual block, a deadhead its scheduled block; a duty
/// day the greatest of its legs, one hour for every two of actual duty, the minimum day and the credit printed on the
/// schedule (which carries its duty and premium guarantees); a trip the greater of its days and its actual time away from
/// base ÷ 4. Per diem follows the actual time away. A cancelled leg keeps its original credit. Pay never drops below what
/// was scheduled: every rule is "the greater of".
/// </summary>
public static class LivePay
{
    /// <summary>The trip with each leg's, day's and its own credit and time away worked out from what flew.</summary>
    /// <param name="actuals">By (date, flight, origin), the same key the live legs use.</param>
    public static (Pairing Pairing, bool Live) Adjust(Pairing p, IReadOnlyDictionary<(DateOnly, string, string), LegActual> actuals, PayRules rules)
    {
        var live = false;
        var days = new List<DutyDay>(p.Days.Count);
        int? finalLate = null;
        foreach (var d in p.Days)
        {
            var any = false;
            DateTime? lastIn = null;
            var legs = d.Legs.Select(l =>
            {
                if (!actuals.TryGetValue((d.Date, l.Flight, l.Origin.ToUpperInvariant()), out var a)) return l;
                any = true;
                if (a.In is { } i && !a.Cancelled) lastIn = i;
                if (a.Cancelled || l.Deadhead || a.Out is not { } o || a.In is not { } n || n <= o) return l;
                var block = (int)Math.Round((n - o).TotalMinutes);
                return l with { CreditMinutes = Math.Max(l.CreditMinutes, block), BlockMinutes = block };
            }).ToList();
            if (!any)
            {
                days.Add(d);
                continue;
            }
            live = true;
            var legSum = legs.Sum(l => l.CreditMinutes);
            // Released after the day's last leg gets in: the printed duty, longer (or shorter) by how late it got in.
            var lastLeg = d.Legs.LastOrDefault();
            int? late = lastLeg is not null && actuals.TryGetValue((d.Date, lastLeg.Flight, lastLeg.Origin.ToUpperInvariant()), out var la) && !la.Cancelled && la.In is not null
                ? la.InLateMinutes ?? 0 : null;
            var duty = Math.Max(0, d.DutyMinutes + (late ?? 0));
            var credit = Math.Max(Math.Max(d.CreditMinutes, legSum), duty / Math.Max(1, rules.DutyHoursPerCreditHour));
            if (d.Legs.Count > 0) credit = Math.Max(credit, rules.MinDayCreditMinutes);
            days.Add(d with
            {
                Legs = legs, LegCreditMinutes = legSum, CreditMinutes = credit, DutyMinutes = duty, Release = d.Release.AddMinutes(late ?? 0),
                BlockMinutes = legs.Sum(l => l.BlockMinutes),
            });
            if (d == p.Days[^1] && late is { } l) finalLate = l;
        }
        if (!live) return (p, false);
        // Time away from base: the actual release of the last day once it has flown, the schedule's until then.
        var tafb = Math.Max(0, p.TafbMinutes + (finalLate ?? 0));
        var daySum = days.Sum(d => d.CreditMinutes);
        var tripCredit = Math.Max(Math.Max(p.CreditMinutes, daySum), tafb / Math.Max(1, rules.TafbHoursPerCreditHour));
        return (p with { Days = days, CreditMinutes = tripCredit, TafbMinutes = tafb, BlockMinutes = days.Sum(d => d.BlockMinutes) }, true);
    }

    /// <summary>Holding pay (L13): the minutes you entered, at the flat holding rate, prorated by the minute.</summary>
    public static long Holding(int minutes, PayRules rules) => (long)Math.Round(minutes * rules.HoldingCentsPerHour / 60m, MidpointRounding.AwayFromZero);
}
