using SmoothBudget.Core.Transactions;

namespace SmoothBudget.Core.Budgeting;

public enum CategoryHealth
{
    /// <summary>Within the limit with room to spare.</summary>
    OnTrack,
    /// <summary>Spending category with under 15% of its limit left.</summary>
    Low,
    /// <summary>Spent (or paid) more than the limit.</summary>
    Over,
}

/// <param name="SpentCents">For spending categories, what was spent. For bills, debt and savings, what was paid in.</param>
/// <param name="CardKeptCents">Spending left on a card with Payback off (DECISIONS.md 397): tracked here, never counted in
/// <paramref name="SpentCents"/> or against the limit.</param>
public sealed record CategoryStatus(Guid CategoryId, CategoryType Type, long LimitCents, long SpentCents, int TransactionCount, long CardKeptCents = 0)
{
    /// <summary>Limit minus spent. Negative means over.</summary>
    public long RemainingCents => LimitCents - SpentCents;

    public CategoryHealth Health =>
        SpentCents > LimitCents ? CategoryHealth.Over
        : Type == CategoryType.Variable && RemainingCents * 100 < LeftToSpendCalculator.LowThresholdPercent * LimitCents ? CategoryHealth.Low
        : CategoryHealth.OnTrack;
}

/// <summary>
/// Spent (or paid) against every category for one budget month, for the Budget screen (SPEC section 4.3).
/// Spending categories use exactly the rules of <see cref="LeftToSpendCalculator"/>, so their remaining
/// amounts add up to Left to Spend before any carried-in deficit. Debt-payment and savings categories
/// also count transfers, because a card payment or a move to savings is how those get paid.
/// </summary>
public static class CategoryBreakdownCalculator
{
    /// <param name="earlierCardChargesCents">Card charges from before the month that this month's card payments pay off
    /// (DECISIONS.md 429): Payback charges and bills since the payday before the month's first one. They counted as spending
    /// in their own month, so paying them off isn't a card payment this month either.</param>
    public static IReadOnlyList<CategoryStatus> Calculate(
        BudgetMonthRange month,
        IEnumerable<BudgetCategory> categories,
        IEnumerable<BudgetTransaction> transactions,
        long earlierCardChargesCents = 0)
    {
        ArgumentNullException.ThrowIfNull(month);
        var cats = categories.ToList();
        var byId = cats.ToDictionary(c => c.Id);
        var spent = cats.ToDictionary(c => c.Id, _ => 0L);
        var count = cats.ToDictionary(c => c.Id, _ => 0);

        var cardPayments = cats.ToDictionary(c => c.Id, _ => 0L);
        var kept = cats.ToDictionary(c => c.Id, _ => 0L);
        long cardPurchases = 0;
        foreach (var t in transactions)
        {
            if (t.CategoryId is not { } id || !byId.TryGetValue(id, out var c) || !CountsToward(month, c.Type, t))
                continue;
            count[id]++;
            // Left on the card: tracked in its category, but not spent from this month's money and not what a card
            // payment pays for.
            if (t.KeptUnder(c.Type))
            {
                kept[id] += LeftToSpendCalculator.OwnerShare(t);
                continue;
            }
            if (c.Type == CategoryType.DebtPayment && t.Kind == TransactionKind.CardPayment)
                cardPayments[id] += t.AmountCents;
            else
                spent[id] += LeftToSpendCalculator.OwnerShare(t);
            if (t.OnCreditCard && c.Type is CategoryType.Variable or CategoryType.FixedBill)
                cardPurchases += LeftToSpendCalculator.OwnerShare(t);
        }

        // A card payment first covers this month's card purchases, which already count in their own categories;
        // only what's paid beyond them pays down the balance (DECISIONS.md 85). Otherwise every card purchase
        // would count twice: once in Groceries, again when the card is paid. The same goes for the charges from just
        // before the month that the month's first check pays off (DECISIONS.md 429).
        var cover = Math.Max(0, cardPurchases) + Math.Max(0, earlierCardChargesCents);
        foreach (var c in cats.Where(c => cardPayments[c.Id] > 0))
        {
            var used = Math.Min(cover, cardPayments[c.Id]);
            cover -= used;
            spent[c.Id] += cardPayments[c.Id] - used;
        }

        return cats.Select(c => new CategoryStatus(c.Id, c.Type, c.MonthlyLimitCents, LeftToSpendCalculator.FloorAtZero(spent[c.Id]), count[c.Id],
            LeftToSpendCalculator.FloorAtZero(kept[c.Id]))).ToList();
    }

    /// <summary>The debt lines and the Card interest line: one pot of money for the cards (DECISIONS.md 254).</summary>
    public static HashSet<Guid> CardPool(IEnumerable<BudgetCategory> categories) =>
        categories.Where(c => c.Type == CategoryType.DebtPayment || c.CardInterest).Select(c => c.Id).ToHashSet();

    /// <summary>
    /// What's been paid on the debt lines this month (DECISIONS.md 254). Like <see cref="Calculate"/>, a card payment first
    /// covers this month's card purchases, but not the cards' interest: the minimums include the interest, so a payment
    /// that pays it is still paying the minimum.
    /// </summary>
    public static long DebtPaid(BudgetMonthRange month, IEnumerable<BudgetCategory> categories, IEnumerable<BudgetTransaction> transactions,
        long earlierCardChargesCents = 0)
    {
        var byId = categories.ToDictionary(c => c.Id);
        long paid = 0, cardPayments = 0, cardPurchases = 0;
        foreach (var t in transactions)
        {
            if (t.CategoryId is not { } id || !byId.TryGetValue(id, out var c) || !CountsToward(month, c.Type, t) || t.KeptUnder(c.Type))
                continue;
            if (c.Type == CategoryType.DebtPayment && t.Kind == TransactionKind.CardPayment)
                cardPayments += t.AmountCents;
            else if (c.Type == CategoryType.DebtPayment)
                paid += LeftToSpendCalculator.OwnerShare(t);
            if (t.OnCreditCard && c.Type is CategoryType.Variable or CategoryType.FixedBill && !c.CardInterest)
                cardPurchases += LeftToSpendCalculator.OwnerShare(t);
        }
        return Math.Max(0, paid + Math.Max(0, cardPayments - Math.Max(0, cardPurchases) - Math.Max(0, earlierCardChargesCents)));
    }

    /// <summary>
    /// Whether a transaction already filed under a category of this type counts toward it this month. Debt and
    /// savings categories count transfers out (that's how they get paid), but never the receiving side of one,
    /// so filing both sides of a transfer doesn't cancel it out or count it twice.
    /// </summary>
    public static bool CountsToward(BudgetMonthRange month, CategoryType type, BudgetTransaction t) =>
        month.Contains(t.Date)
        && (type is CategoryType.DebtPayment or CategoryType.SavingsTransfer ? !t.IsTransfer || t.AmountCents > 0 : !t.IsTransfer);
}
