using System.Linq.Expressions;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Budgeting;
using SmoothBudget.Core.Transactions;

namespace SmoothBudget.Api.Transactions;

/// <summary>
/// Payback (DECISIONS.md 397): a purchase or refund on a credit card is left on the card unless you turn Payback on for
/// it. Left on the card, it's tracked in its spending category (and the budget generator still plans for it) but doesn't
/// count against the budget or Left to Spend, and nothing is sent to the card for it. With Payback on, it counts like
/// spending from checking and the pay tasks send it to the card. A bill on a card is always paid that way. Charges dated
/// before <see cref="Since"/> count as Payback unless you say otherwise, so the months before the switch don't change.
/// A refund always counts (DECISIONS.md 417): it comes off its category and off what's sent to the card, with no switch.
/// </summary>
public static class PaybackRule
{
    /// <summary>The day Payback began: earlier card charges are Payback until you change one.</summary>
    public static readonly DateOnly Since = new(2026, 12, 6);

    /// <summary>
    /// For a query over one card's charges: those paid from checking, which is all but spending (or unfiled) left on the
    /// card.
    /// </summary>
    public static readonly Expression<Func<Transaction, bool>> PaidFromChecking = t =>
        (t.Payback ?? t.Date < Since) || t.IsTransfer || t.Kind != TransactionKind.Purchase
        || (t.CategoryId != null && t.Category!.Type != CategoryType.Variable);
}
