namespace SmoothBudget.Core.Budgeting;

/// <param name="ClosingNetCents">The month's final Left to Spend: unspent minus overspent across spending categories, minus any deficit carried in,
/// a partner shortfall, spending not filed and a plan beyond the month's money (the last three are kept for showing why).</param>
/// <param name="SurplusCents">What's left over, to sweep toward debt or savings. Zero when there's a deficit.</param>
/// <param name="DeficitCents">What carries into next month as "Carried over". Zero when there's a surplus.</param>
public sealed record MonthCloseResult(
    BudgetMonthRange Month,
    long TotalUnspentCents,
    long TotalOverspentCents,
    long CarriedInDeficitCents,
    long ClosingNetCents,
    long SurplusCents,
    long DeficitCents,
    IReadOnlyList<CategoryStatus> Categories,
    long PartnerShortfallCents = 0,
    long UnfiledSpendingCents = 0,
    long OverplannedCents = 0);

/// <summary>
/// Closes a budget month (SPEC section 3, "Rollover and carry-forward"): nets the variance across all
/// spending categories (total unspent minus total overspent). A deficit carried in from the month before
/// is part of that net, so it's paid back before anything counts as surplus (DECISIONS.md 65). The result:
/// <list type="bullet">
/// <item>a surplus is never spendable next month; it becomes a sweep toward debt or savings;</item>
/// <item>a deficit carries into next month and is subtracted from its Left to Spend.</item>
/// </list>
/// Each category keeps its own over or under for the record; only the month-level net carries.
/// </summary>
public static class MonthCloseCalculator
{
    public static MonthCloseResult Close(
        BudgetMonthRange month,
        IEnumerable<BudgetCategory> categories,
        IEnumerable<BudgetTransaction> transactions,
        long carriedInDeficitCents,
        long partnerShortfallCents = 0,
        long moneyInCents = 0,
        long earlierCardChargesCents = 0)
    {
        if (carriedInDeficitCents < 0)
            throw new ArgumentOutOfRangeException(nameof(carriedInDeficitCents), "A carried-in deficit is a positive amount of cents.");
        ArgumentOutOfRangeException.ThrowIfNegative(partnerShortfallCents);

        var cats = categories.ToList();
        var txns = transactions.ToList();
        var lines = CategoryBreakdownCalculator.Calculate(month, cats, txns, earlierCardChargesCents);
        var spending = lines.Where(l => l.Type == CategoryType.Variable).ToList();

        var unspent = spending.Where(l => l.RemainingCents > 0).Sum(l => l.RemainingCents);
        var overspent = spending.Where(l => l.RemainingCents < 0).Sum(l => -l.RemainingCents);
        // A partner contribution that never came (or came short) is missing money, like a deficit (SPEC section 3).
        // So is spending still not filed when the month closes, and a plan that went beyond the month's money
        // (DECISIONS.md 177-178): the sweep must never send money that isn't there.
        var unfiled = LeftToSpendCalculator.UnfiledSpending(month, cats, txns);
        var overplanned = LeftToSpendCalculator.Overplanned(month, cats, txns, moneyInCents, earlierCardChargesCents);
        var net = unspent - overspent - carriedInDeficitCents - partnerShortfallCents - unfiled - overplanned;

        return new MonthCloseResult(month, unspent, overspent, carriedInDeficitCents, net,
            SurplusCents: Math.Max(0, net),
            DeficitCents: Math.Max(0, -net),
            lines, partnerShortfallCents, unfiled, overplanned);
    }
}


/// <summary>No longer used (DECISIONS.md 344): kept for the household's old column.</summary>
public enum SweepTarget { Debt = 0, Savings = 1, Split = 2 }

public enum SweepKind { Debt = 0, Savings = 1 }

/// <param name="Destination">What to tell the user: "Send $X to {Destination}".</param>
public sealed record SweepItem(SweepKind Kind, long AmountCents, string Destination);

public static class SweepPlanner
{
    /// <summary>
    /// Turns a closed month's leftover into "send $X to …" items (DECISIONS.md 344): shared by the extra money's
    /// percentages, the same ones each month's set-aside money follows, with no card or loan sent more than it owes. The
    /// app can't move money, so these become checklist items. With nowhere to send it (no card owed, no savings account),
    /// it's one <paramref name="fallbackKind"/> item to <paramref name="fallback"/>, or "debt or savings".
    /// </summary>
    public static IReadOnlyList<SweepItem> Plan(long surplusCents, IReadOnlyList<MoneyAccount> accounts, IReadOnlyList<AccountPercent> percents, string? fallback = null, SweepKind fallbackKind = SweepKind.Savings)
    {
        if (surplusCents <= 0)
            return [];
        var (parts, unplaced) = MonthlyAmounts.ShareOut(surplusCents, accounts, percents);
        var items = accounts.Where(a => parts.GetValueOrDefault(a.Id) > 0)
            .Select(a => new SweepItem(a.IsDebt ? SweepKind.Debt : SweepKind.Savings, parts[a.Id], a.Name)).ToList();
        if (unplaced > 0)
            items.Add(new SweepItem(fallback is null ? SweepKind.Savings : fallbackKind, unplaced, fallback ?? "debt or savings"));
        return items;
    }
}
