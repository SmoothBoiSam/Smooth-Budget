namespace SmoothBudget.Core.Budgeting;

/// <summary>
/// A fixed contribution from the partner toward one category (SPEC section 3: "$800 a month toward rent"). It arrives
/// between <see cref="WindowFromDay"/> and <see cref="WindowToDay"/> of the budget month (Appendix D: the 18th to 24th).
/// </summary>
/// <param name="ComingBy">You said this month's is coming late, by this day (DECISIONS.md 458): it counts until then.</param>
/// <param name="Declined">You said this month's isn't coming.</param>
public sealed record ContributionArrangement(Guid Id, Guid CategoryId, long ExpectedCents, int WindowFromDay = 18, int WindowToDay = 24,
    DateOnly? ComingBy = null, bool Declined = false);

/// <summary>Money in from the partner. <see cref="LabeledContribution"/>: you said it's her contribution; <see cref="LabeledOther"/>: you said it isn't.</summary>
/// <param name="CountsForMonthStart">
/// Sent early (DECISIONS.md 166): you said it's for the budget month starting on this date, so it counts there, as her
/// contribution, and not in the month it landed in.
/// </param>
public sealed record PartnerDeposit(Guid Id, DateOnly Date, long AmountCents, bool LabeledContribution = false, bool LabeledOther = false,
    DateOnly? CountsForMonthStart = null)
{
    /// <summary>Counts toward <paramref name="month"/>: it landed there (and wasn't moved), or you moved it there.</summary>
    public bool CountsIn(BudgetMonthRange month) => CountsForMonthStart is { } m ? m == month.Start : month.Contains(Date);
}

public enum ContributionState
{
    /// <summary>Not here yet, and the window hasn't passed: it still counts (the owner's decision).</summary>
    Expected,
    /// <summary>Arrived at the expected amount.</summary>
    Received,
    /// <summary>Arrived, but not the expected amount: flagged (Appendix D).</summary>
    DifferentAmount,
    /// <summary>The window passed with nothing from her: flagged, and Left to Spend is recomputed without it.</summary>
    Late,
}

/// <param name="ShortfallCents">What Left to Spend loses: the missing amount once the window has passed (0 before then).</param>
/// <param name="ComingBy">Coming late, by this day, as you said (DECISIONS.md 458).</param>
/// <param name="Declined">You said it isn't coming this month.</param>
public sealed record ContributionStatus(
    Guid ArrangementId, Guid CategoryId, ContributionState State, long ExpectedCents, long ReceivedCents, Guid? MatchedDepositId,
    DateOnly WindowStart, DateOnly WindowEnd, long ShortfallCents, DateOnly? ComingBy = null, bool Declined = false);

/// <summary>
/// Matches the partner's fixed contributions for one budget month (SPEC section 3 and Appendix D):
/// <list type="bullet">
/// <item>A deposit you labeled as her contribution wins, anywhere in the budget month, as does one you said she sent
/// early for this month (DECISIONS.md 166); otherwise the
/// <b>largest</b> deposit from her inside the window (not one you labeled as something else) is the contribution.</item>
/// <item>Until the window ends, an unmatched contribution is <b>expected</b> and still counts toward Left to Spend.</item>
/// <item>After it ends with nothing matched, it's <b>late</b>: Left to Spend is recomputed without it (the whole amount).</item>
/// <item>A matched amount that isn't the expected one is flagged; if it's less, the difference is missing from
/// Left to Spend once the window has passed (an extra amount never raises limits, SPEC section 3).</item>
/// </list>
/// With several arrangements, each takes the largest deposit not already matched, in arrangement order.
/// </summary>
public static class PartnerContributions
{
    public static IReadOnlyList<ContributionStatus> Match(
        IReadOnlyList<ContributionArrangement> arrangements, BudgetMonthRange month, IReadOnlyList<PartnerDeposit> deposits, DateOnly today)
    {
        var used = new HashSet<Guid>();
        var result = new List<ContributionStatus>();
        foreach (var a in arrangements)
        {
            var (start, end) = Window(month, a.WindowFromDay, a.WindowToDay);
            // Coming late, as you said (DECISIONS.md 458): it still counts until that day, and her biggest payment from the
            // window's start to then is the one, over a smaller one you marked as hers.
            var late = !a.Declined && a.ComingBy is { } by && by > end ? by : (DateOnly?)null;
            var until = late ?? end;
            var inMonth = deposits.Where(d => d.CountsIn(month) && !used.Contains(d.Id) && d.AmountCents > 0).ToList();
            var match = late is not null
                ? inMonth.Where(d => d.LabeledContribution || d.CountsForMonthStart is not null || (!d.LabeledOther && d.Date >= start && d.Date <= until))
                    .OrderByDescending(d => d.AmountCents).ThenBy(d => d.Date).FirstOrDefault()
                : inMonth.Where(d => d.LabeledContribution || d.CountsForMonthStart is not null)
                      .OrderByDescending(d => d.AmountCents).ThenBy(d => d.Date).FirstOrDefault()
                  ?? inMonth.Where(d => !d.LabeledOther && d.Date >= start && d.Date <= end)
                      .OrderByDescending(d => d.AmountCents).ThenBy(d => d.Date).FirstOrDefault();
            var passed = today > until || (a.Declined && today > end);
            if (match is null)
            {
                result.Add(new ContributionStatus(a.Id, a.CategoryId, passed ? ContributionState.Late : ContributionState.Expected,
                    a.ExpectedCents, 0, null, start, end, passed ? a.ExpectedCents : 0, late, a.Declined));
                continue;
            }
            used.Add(match.Id);
            var state = match.AmountCents == a.ExpectedCents ? ContributionState.Received : ContributionState.DifferentAmount;
            var shortfall = passed ? Math.Max(0, a.ExpectedCents - match.AmountCents) : 0; // the rest may still come until the window ends
            result.Add(new ContributionStatus(a.Id, a.CategoryId, state, a.ExpectedCents, match.AmountCents, match.Id, start, end, shortfall, late, a.Declined));
        }
        return result;
    }

    public const int EarlyDays = 14;

    /// <summary>
    /// Her transfers that may be this month's contribution sent early (DECISIONS.md 166): from the last
    /// <see cref="EarlyDays"/> days before <paramref name="month"/> starts, not already the contribution of the month
    /// they landed in, not labeled as something else, and not moved anywhere yet. Newest first.
    /// </summary>
    public static IReadOnlyList<PartnerDeposit> EarlyCandidates(BudgetMonthRange month, IReadOnlyList<PartnerDeposit> deposits, IReadOnlySet<Guid> matchedWhereTheyLanded) =>
        deposits.Where(d => d.AmountCents > 0 && d.CountsForMonthStart is null && !d.LabeledOther && !matchedWhereTheyLanded.Contains(d.Id)
                            && d.Date < month.Start && d.Date >= month.Start.AddDays(-EarlyDays))
            .OrderByDescending(d => d.Date).ToList();

    /// <summary>
    /// The window inside a budget month: the first date in the month whose day is <paramref name="fromDay"/>, through
    /// <paramref name="toDay"/> (a budget month starting the 7th has its 18th-24th in the first calendar month).
    /// </summary>
    public static (DateOnly Start, DateOnly End) Window(BudgetMonthRange month, int fromDay, int toDay)
    {
        var start = month.Start;
        while (start <= month.End && start.Day != Math.Min(fromDay, DateTime.DaysInMonth(start.Year, start.Month)))
            start = start.AddDays(1);
        if (start > month.End) start = month.Start; // a window day the month doesn't contain: the whole month
        var end = start.AddDays(Math.Max(0, toDay - fromDay));
        return (start, end > month.End ? month.End : end);
    }
}
