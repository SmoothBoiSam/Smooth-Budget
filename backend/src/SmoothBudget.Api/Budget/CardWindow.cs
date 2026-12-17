using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Budgeting;
using SmoothBudget.Core.Pay;
using SmoothBudget.Core.Transactions;

namespace SmoothBudget.Api.Budget;

/// <summary>
/// The card charges a budget month's checks pay off (DECISIONS.md 179, 183, 429): from the payday before the month's first
/// one (the day that check landed, once it has: 303), Payback charges and bills (397). A skipped "Pay off what you charged"
/// from before Payback (195) leaves its charges on the card. Without pay dates the window is the month itself.
/// </summary>
public static class CardWindow
{
    public sealed record Charge(Guid AccountId, DateOnly Date, long AmountCents);

    /// <summary>The card window's charges through <paramref name="to"/>, and the day it starts.</summary>
    public static async Task<(DateOnly From, List<Charge> Charges)> LoadAsync(AppDbContext db, Guid householdId, BudgetMonthRange range, DateOnly today,
        DateOnly to, CancellationToken ct)
    {
        var from = range.Start;
        PayRules? rules = null;
        Dictionary<DateOnly, DateOnly> landedOn = [];
        if (await db.ScheduleMonths.AnyAsync(m => m.HouseholdId == householdId, ct) || await db.PayStubs.AnyAsync(s => s.HouseholdId == householdId, ct))
        {
            var profile = await db.PayProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.HouseholdId == householdId, ct);
            rules = profile is null ? PayRules.Default : Payday.PaydayService.RulesOf(profile);
            landedOn = await Payday.PaydayService.LandedOnAsync(db, householdId, today, ct);
            var before = Payday.PaydayService.PeriodStart(Payday.PaydayService.PaydayBefore(PayCalendar.From(range.Start, rules).First().PayDate, rules), landedOn);
            if (before < from) from = before;
        }
        var cardIds = await db.Accounts.AsNoTracking().Where(a => a.HouseholdId == householdId && a.IncludedInBudget && a.Type == AccountType.CreditCard)
            .Select(a => a.Id).ToListAsync(ct);
        if (cardIds.Count == 0) return (from, []);
        var charges = await db.Transactions.AsNoTracking()
            .Where(t => t.HouseholdId == householdId && cardIds.Contains(t.AccountId) && !t.IsTransfer && t.Kind != TransactionKind.CardPayment
                        && t.Date >= from && t.Date <= to)
            .Where(Transactions.PaybackRule.PaidFromChecking) // spending left on a card stays there (DECISIONS.md 397)
            .Select(t => new Charge(t.AccountId, t.Date, t.AmountCents)).ToListAsync(ct);
        if (rules is null || charges.Count == 0) return (from, charges);
        // A skipped "Pay off what you charged" (DECISIONS.md 195): those charges stay on the card as debt. They're still
        // spending in their categories.
        var prefix = Payday.PaydayService.SkipPrefix + "cardspend:";
        var skips = await db.PaydayChecklistItems.AsNoTracking()
            .Where(x => x.HouseholdId == householdId && x.Key.StartsWith(prefix) && x.PayDate > from && x.PayDate <= to.AddDays(3))
            .Select(x => new { x.PayDate, x.Key }).ToListAsync(ct);
        foreach (var skip in skips)
        {
            if (!Guid.TryParse(skip.Key[prefix.Length..], out var cardId)) continue;
            var start = Payday.PaydayService.PeriodStart(Payday.PaydayService.PaydayBefore(skip.PayDate, rules), landedOn);
            var end = Payday.PaydayService.PeriodStart(skip.PayDate, landedOn);
            charges.RemoveAll(t => t.AccountId == cardId && t.Date >= start && t.Date < end);
        }
        return (from, charges);
    }

    /// <summary>
    /// The charges from before the month that its card payments pay off (DECISIONS.md 429): they were spending in the month
    /// they were made, so paying them isn't a card payment this month. Only while the month is running.
    /// </summary>
    public static async Task<long> EarlierAsync(AppDbContext db, Guid householdId, BudgetMonthRange range, DateOnly today, CancellationToken ct)
    {
        var (_, charges) = await LoadAsync(db, householdId, range, today, range.Start.AddDays(-1), ct);
        return Math.Max(0, charges.Sum(t => t.AmountCents));
    }

    /// <summary>
    /// The least this month's card lines can be (DECISIONS.md 429): each card's minimum, or what's been paid toward its balance
    /// this month (payments beyond the window's charges) when that's more, plus each loan's payment. One card paid extra
    /// doesn't pay another's minimum, as the lines added together would.
    /// </summary>
    public static async Task<long> FloorAsync(AppDbContext db, Guid householdId, BudgetMonthRange range, DateOnly today, CancellationToken ct)
    {
        var debts = await db.DebtAccounts.AsNoTracking().Where(d => d.HouseholdId == householdId && !d.IsHidden && d.BalanceCents > 0)
            .Select(d => new { d.AccountId, Minimum = Math.Min(d.MinimumPaymentCents ?? 0, d.BalanceCents) }).ToListAsync(ct);
        if (debts.Count == 0) return 0;
        var to = today < range.End ? today : range.End;
        var (from, charges) = await LoadAsync(db, householdId, range, today, to, ct);
        var paid = await Debt.CardPayments.LoadAsync(db, householdId, range.Start, to, ct);
        long floor = debts.Where(d => d.AccountId is null).Sum(d => d.Minimum);
        foreach (var card in debts.Where(d => d.AccountId is not null).GroupBy(d => d.AccountId!.Value))
        {
            // Payments first pay off the window's charges; refunds beyond them lower the balance but aren't payments.
            var toward = paid.Where(p => p.CardAccountId == card.Key).Sum(p => p.Cents) - Math.Max(0, charges.Where(t => t.AccountId == card.Key).Sum(t => t.AmountCents));
            floor += Math.Max(card.Sum(d => d.Minimum), toward);
        }
        return floor;
    }
}
