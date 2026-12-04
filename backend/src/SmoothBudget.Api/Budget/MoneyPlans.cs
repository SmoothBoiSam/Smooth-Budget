using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Budgeting;
using SmoothBudget.Core.Transactions;

namespace SmoothBudget.Api.Budget;

/// <summary>
/// Your cards, loans and savings accounts as the budget plans them (DECISIONS.md 344): each one's monthly amount (typed or
/// Auto) and percent of the extra money. The math is <see cref="MonthlyAmounts"/>; this gathers the inputs.
/// </summary>
public static class MoneyPlans
{
    /// <summary>
    /// Every card and loan (not hidden, and a card's account still open and in the budget), highest APR first with loans
    /// after cards, then every open savings account in the budget, oldest first. Card balances are as last synced; a card
    /// not yet seen on the Debt page counts at its account's balance, with no APR or minimum yet.
    /// </summary>
    /// <param name="month">The budget month's label (its calendar month).</param>
    public static async Task<MoneyPlan> LoadAsync(AppDbContext db, Guid householdId, DateOnly month, CancellationToken ct)
    {
        var auto = await db.Households.AsNoTracking().Where(h => h.Id == householdId).Select(h => h.ExtraAuto).SingleAsync(ct);
        var debts = await db.DebtAccounts.AsNoTracking().Include(d => d.Account)
            .Where(d => d.HouseholdId == householdId && !d.IsHidden && (d.AccountId == null || d.Account!.IncludedInBudget && d.Account.ClosedOn == null))
            .ToListAsync(ct);
        var list = debts.OrderBy(d => d.AccountId is null ? 1 : 0).ThenByDescending(d => d.AprBps ?? -1).ThenByDescending(d => d.BalanceCents).ThenBy(d => d.Name)
            .Select(d => new MoneyAccount(d.Id, Debt.DebtService.Label(d), d.AccountId is null ? MoneyKind.Loan : MoneyKind.Card, Math.Max(0, d.BalanceCents),
                d.AprBps ?? 0, d.MinimumPaymentCents ?? 0, d.MonthlyCents, null, d.ExtraPercent))
            .ToList();
        var unseen = await db.Accounts.AsNoTracking()
            .Where(a => a.HouseholdId == householdId && a.Type == AccountType.CreditCard && a.IncludedInBudget && a.ClosedOn == null
                        && !db.DebtAccounts.Any(d => d.AccountId == a.Id))
            .OrderBy(a => a.CurrentBalanceCents).ToListAsync(ct);
        list.AddRange(unseen.Select(a => new MoneyAccount(a.Id, AccountNames.Label(a), MoneyKind.Card, Math.Max(0, -a.CurrentBalanceCents))));
        foreach (var (a, balance, goals) in await Savings.SavingsService.NeedsAsync(db, householdId, ct))
            list.Add(new MoneyAccount(a.Id, AccountNames.Label(a), MoneyKind.Savings, balance, TypedCents: a.MonthlyCents, Goals: goals, Percent: a.ExtraPercent));
        return new MoneyPlan(month, list, auto);
    }

    /// <summary>
    /// What each account gets of the month's lines as the budget has them (the pay period tasks send this): the plan for
    /// that much money, then each side matched to its own line if they differ (you changed a line by hand, or the
    /// automatic budget fit it to the month): each account's minimum, payment or typed amount first, then the rest by its
    /// share of the extra. A side with nothing planned shares its line by minimums, or else sends it to its first account.
    /// </summary>
    /// <param name="debtCents">The card line plus Card interest: the interest is paid on the cards (DECISIONS.md 172).</param>
    /// <returns>By account id: its part of its line this month.</returns>
    public static Dictionary<Guid, long> ForLines(MoneyPlan plan, long debtCents, long savingsCents) => Split(plan, debtCents, savingsCents).Parts;

    /// <summary>
    /// The plan matched to the month's lines (see <see cref="ForLines"/>), for the Debt and Savings pages: what's planned
    /// for each account stays (a typed amount or minimum is never cut: DECISIONS.md 347), and its share of the money set
    /// aside is whatever its part of its line holds beyond that.
    /// </summary>
    public static MonthlyAmountsResult Fitted(MoneyPlan plan, long debtCents, long savingsCents)
    {
        var (r, parts) = Split(plan, debtCents, savingsCents);
        var cardsOwe = plan.Accounts.Any(a => a.Kind == MoneyKind.Card && a.BalanceCents > 0);
        return r with
        {
            Accounts = r.Accounts.Select(a =>
            {
                if (!parts.TryGetValue(a.Id, out var part)) return a;
                var extra = Math.Max(0, part - a.PlannedCents);
                // Savings the plan gave nothing that its line still holds (raised to what's already been sent, or set by
                // hand): that's the line, not money left over (DECISIONS.md 354).
                if (a.Kind == MoneyKind.Savings && a.PlannedCents == 0 && a.ExtraCents == 0 && extra > 0)
                    return a with { ExtraCents = extra, Why = $"{Core.Pay.PayEngine.Dollars(extra)}: what your budget's savings line holds this month.", Note = null };
                var (why, note) = MonthlyAmounts.Explain(plan.Accounts.First(x => x.Id == a.Id), a.PlannedCents, extra, r.SetAsideCents, cardsOwe);
                return a with { ExtraCents = extra, Why = why, Note = note };
            }).ToList(),
        };
    }

    private static (MonthlyAmountsResult Plan, Dictionary<Guid, long> Parts) Split(MoneyPlan plan, long debtCents, long savingsCents)
    {
        var r = MonthlyAmounts.Plan(debtCents + savingsCents, plan.Accounts, plan.AutoPercents);
        var result = new Dictionary<Guid, long>();
        MoneyAccount Of(AccountAmount a) => plan.Accounts.First(x => x.Id == a.Id);
        void Side(Func<AccountAmount, bool> pick, long line)
        {
            var side = r.Accounts.Where(pick).ToList();
            if (side.Count == 0) return;
            line = Math.Max(0, line);
            // What's planned (minimums, payments, typed amounts) comes first, so a line that holds less than the plan never
            // shaves one account's minimum to pay another's extra (DECISIONS.md 354); only a line short of even those shares
            // them in proportion.
            var planned = side.Select(a => a.PlannedCents).ToList();
            if (planned.Sum() > 0 && line <= planned.Sum())
            {
                var short_ = MoneySplit.Divide(line, planned);
                for (var i = 0; i < side.Count; i++) result[side[i].Id] = short_[i];
                return;
            }
            var weights = side.Select(a => a.ExtraCents).ToList();
            if (weights.Sum() <= 0) weights = planned;
            if (weights.Sum() <= 0)
                weights = side.Select(a => Of(a) is { IsDebt: true } x ? Math.Max(0, Math.Min(x.MinimumCents, x.BalanceCents)) : 0).ToList();
            if (weights.Sum() <= 0)
            {
                var first = side.FindIndex(a => Of(a) is var x && (!x.IsDebt || x.BalanceCents > 0));
                weights = side.Select((_, i) => i == first ? 1L : 0L).ToList();
            }
            var extra = MoneySplit.Divide(line - planned.Sum(), weights);
            for (var i = 0; i < side.Count; i++) result[side[i].Id] = planned[i] + extra[i];
        }
        Side(a => a.Kind != MoneyKind.Savings, debtCents);
        Side(a => a.Kind == MoneyKind.Savings, savingsCents);
        return (r, result);
    }

    /// <summary>
    /// A closed month's leftover, shared by the extra money's percentages (DECISIONS.md 344). With nowhere to send it (no
    /// balance known and no savings account), it goes to your first card, or else your savings line.
    /// </summary>
    public static async Task<IReadOnlyList<SweepItem>> SweepAsync(AppDbContext db, Guid householdId, DateOnly month, long surplusCents, CancellationToken ct)
    {
        if (surplusCents <= 0) return [];
        var plan = await LoadAsync(db, householdId, month, ct);
        var savingsLine = await db.Categories.AsNoTracking().Where(c => c.HouseholdId == householdId && c.Type == CategoryType.SavingsTransfer && !c.IsHidden)
            .OrderBy(c => c.SortOrder).Select(c => c.Name).FirstOrDefaultAsync(ct);
        var card = plan.Accounts.FirstOrDefault(a => a.Kind == MoneyKind.Card);
        return SweepPlanner.Plan(surplusCents, plan.Accounts, MonthlyAmounts.Percents(plan.Accounts, plan.AutoPercents),
            card?.Name ?? savingsLine, card is null ? SweepKind.Savings : SweepKind.Debt);
    }
}

/// <summary>The money plan for the services that need it (DECISIONS.md 344).</summary>
public class MoneyPlanService(AppDbContext db, Debt.DebtService debts, BudgetMonthService months)
{
    /// <summary>This budget month's plan of accounts, card balances freshly synced.</summary>
    public async Task<MoneyPlan> PlanAsync(Guid householdId, CancellationToken ct)
    {
        await debts.SyncCardsAsync(householdId, ct);
        var current = await months.EnsureCurrentAsync(householdId, ct);
        var (_, _, calendar) = await months.ContextAsync(householdId, ct);
        return await MoneyPlans.LoadAsync(db, householdId, calendar.MonthContaining(current.StartDate).Label, ct);
    }

    /// <summary>
    /// This month's amount for each account, as the budget plans it: the plan for the money its card and savings lines
    /// hold (a "this month only" change included), each side matched to its own line, as the pay tasks send it.
    /// </summary>
    public async Task<MonthlyAmountsResult> ThisMonthAsync(Guid householdId, CancellationToken ct)
    {
        var plan = await PlanAsync(householdId, ct);
        var (debt, savings) = await LinesAsync(householdId, ct);
        return MoneyPlans.Fitted(plan, debt, savings);
    }

    /// <summary>
    /// Why the pay tasks hold the month's card payment or savings lines (DECISIONS.md 362), for the Debt and Savings pages:
    /// what's already sent, or a change that starts next month. Null for a side held to nothing different.
    /// </summary>
    public async Task<(string? Debt, string? Savings)> HeldNotesAsync(Guid householdId, CancellationToken ct)
    {
        var current = await months.EnsureCurrentAsync(householdId, ct);
        if (BudgetMonthService.Holds(current) is not { } holds) return (null, null);
        var monthOnly = await BudgetMonthService.MonthOnlyLimitsAsync(db, householdId, current.StartDate, ct, withHolds: false);
        var lines = await db.Categories.AsNoTracking().Where(c => c.HouseholdId == householdId && !c.IsHidden)
            .Select(c => new BudgetMonthService.HeldLine(c.Id, c.Name, c.Type, c.MonthlyLimitCents, c.SortOrder)).ToListAsync(ct);
        lines = lines.Select(l => monthOnly.TryGetValue(l.Id, out var o) ? l with { LimitCents = o } : l).ToList();
        var (_, _, calendar) = await months.ContextAsync(householdId, ct);
        var held = BudgetMonthService.Held(lines, await BudgetMonthService.OwedAsync(db, householdId, ct), holds,
            $"in {calendar.MonthContaining(current.StartDate).Label.AddMonths(1):MMMM}");
        string? Note(bool savings) => held.Where(h => lines.First(l => l.Id == h.Key).Type == CategoryType.SavingsTransfer == savings)
            .Select(h => h.Value.Note).FirstOrDefault();
        return (Note(false), Note(true));
    }

    /// <summary>The month's card lines plus Card interest (while anything is owed), and its savings lines.</summary>
    public async Task<(long Debt, long Savings)> LinesAsync(Guid householdId, CancellationToken ct)
    {
        var current = await months.EnsureCurrentAsync(householdId, ct);
        var monthOnly = await BudgetMonthService.MonthOnlyLimitsAsync(db, householdId, current.StartDate, ct);
        var categories = await db.Categories.AsNoTracking().Where(c => c.HouseholdId == householdId && !c.IsHidden).ToListAsync(ct);
        long Limit(Category c) => monthOnly.TryGetValue(c.Id, out var o) ? o : c.MonthlyLimitCents;
        var owed = await db.DebtAccounts.AnyAsync(d => d.HouseholdId == householdId && !d.IsHidden && d.BalanceCents > 0, ct);
        return (categories.Where(c => c.Type == CategoryType.DebtPayment).Sum(Limit)
                + (owed ? categories.Where(c => CardInterest.IsInterestCategory(c.Name, c.Type)).Sum(Limit) : 0),
            categories.Where(c => c.Type == CategoryType.SavingsTransfer).Sum(Limit));
    }
}
