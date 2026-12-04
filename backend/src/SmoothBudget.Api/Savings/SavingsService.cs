using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Budget;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Core.Budgeting;

namespace SmoothBudget.Api.Savings;

/// <param name="MonthlyCents">The monthly amount you typed, or null for Auto (DECISIONS.md 344).</param>
/// <param name="PlannedCents">This month's amount for it, its share of the money set aside included.</param>
/// <param name="AmountWhy">Why that amount; <paramref name="AmountNote"/> is the short version when it doesn't fit ("Goal moves to Aug 2027").</param>
public record SavingsAccountDto(Guid Id, string Name, string? Mask, long BalanceCents, bool BalanceFromBank, long PaceCents,
    long? MonthlyCents = null, long PlannedCents = 0, long ExtraCents = 0, string? AmountWhy = null, string? AmountNote = null);

public record SavingsGoalDto(
    Guid Id, string Name, long TargetCents, Guid? AccountId, string? AccountName, long? ManualSavedCents, bool IsStarter,
    long SavedCents, long RemainingCents, int Percent, bool Reached, long MonthlyCents, string MonthlySource, int? MonthsToGo, DateOnly? ProjectedDate,
    DateOnly? TargetDate = null);

/// <param name="Transfers">Money moved into savings, newest first (DECISIONS.md 142): tracked from your accounts, nothing to enter.</param>
/// <param name="ThisMonthCents">Moved into savings this budget month.</param>
/// <param name="PlannedCents">What this month's budget plans for savings.</param>
public record SavingsSummaryDto(
    long TotalSavedCents, IReadOnlyList<SavingsAccountDto> Accounts, IReadOnlyList<SavingsGoalDto> Goals,
    IReadOnlyList<BalancePoint> History,
    IReadOnlyList<SavingsTransferDto>? Transfers = null, long ThisMonthCents = 0, long PlannedCents = 0,
    // Why the pay tasks hold this month's savings (DECISIONS.md 362), when they do.
    string? HeldNote = null);

public record SavingsTransferDto(DateOnly Date, long Cents, string Account, string Description);

/// <summary>One past savings transaction (DECISIONS.md 239): Cents positive into savings, negative out of it.</summary>
public record SavingsHistoryItemDto(Guid Id, DateOnly Date, long Cents, string Account, string Description, string? Goal);

public record GoalRequest(string Name, long TargetCents, Guid? AccountId, long? ManualSavedCents, DateOnly? TargetDate = null);
public record BalanceRequest(long BalanceCents);
public record SavingsAmountRequest(long? MonthlyCents);

/// <summary>
/// The Savings tab (SPEC 4.5): savings accounts, goals with progress and a projected date from account balances and
/// this month's planned savings, and a 12-month balance chart. The math is in <see cref="SavingsGoals"/>.
/// </summary>
public class SavingsService(AppDbContext db, BudgetMonthService months, TimeProvider clock)
{
    public const int PaceMonths = 3;
    public const long StarterTargetCents = 1_000_00;

    private sealed record SavingsTxn(Guid AccountId, DateOnly Date, long AmountCents, bool Pending, Guid? TransferAccountId);

    /// <summary>Every savings account in the budget (closed ones too), oldest first, their transactions and balances.</summary>
    private static async Task<(List<Account> Every, List<SavingsTxn> Txns, Dictionary<Guid, long> Balances)> BalancesAsync(AppDbContext db, Guid householdId, CancellationToken ct)
    {
        var everyAccount = await db.Accounts.AsNoTracking()
            .Where(a => a.HouseholdId == householdId && a.Type == AccountType.Savings && a.IncludedInBudget)
            .OrderBy(a => a.CreatedUtc).ThenBy(a => a.Id).ToListAsync(ct);
        var ids = everyAccount.Select(a => a.Id).ToList();
        var txns = await db.Transactions.AsNoTracking()
            .Where(t => t.HouseholdId == householdId && ids.Contains(t.AccountId))
            .Select(t => new SavingsTxn(t.AccountId, t.Date, t.AmountCents, t.Pending, t.TransferAccountId)).ToListAsync(ct);
        // A bank-synced balance is the bank's, with what's still pending counted, as on the account's own row (DECISIONS.md
        // 256, 304): money on its way in is saved already. Otherwise: the balance last given (by a CSV or by you), moved by
        // every transaction after that day, or the sum of all of them if none was ever given (DECISIONS.md 189).
        var balances = everyAccount.ToDictionary(a => a.Id, a => a.PlaidAccountId is not null
            ? a.CurrentBalanceCents - txns.Where(t => t.AccountId == a.Id && t.Pending).Sum(t => t.AmountCents)
            : a.CurrentBalanceCents - txns.Where(t => t.AccountId == a.Id && (a.BalanceAsOf is null || t.Date > a.BalanceAsOf)).Sum(t => t.AmountCents));
        return (everyAccount, txns, balances);
    }

    /// <summary>
    /// The open savings accounts, oldest first, with their balances and what their goals still need, for their Auto
    /// amounts (DECISIONS.md 344). Goals tracked by hand have no account to send money to, so they're left out.
    /// </summary>
    public static async Task<List<(Account Account, long BalanceCents, List<GoalNeed> Goals)>> NeedsAsync(AppDbContext db, Guid householdId, CancellationToken ct)
    {
        var (everyAccount, _, balances) = await BalancesAsync(db, householdId, ct);
        var goals = await db.SavingsGoals.AsNoTracking().Where(g => g.HouseholdId == householdId).OrderBy(g => g.SortOrder).ThenBy(g => g.CreatedUtc).ToListAsync(ct);
        var statuses = SavingsGoals.Status(goals.Select(Input).ToList(), balances, new Dictionary<Guid, long>(), DateOnly.MinValue);
        return everyAccount.Where(a => a.ClosedOn == null).Select(a => (a, balances[a.Id], goals.Where(g => g.AccountId == a.Id)
            .Select(g => new GoalNeed(g.Name, statuses.Single(s => s.Id == g.Id).RemainingCents)).ToList())).ToList();
    }

    /// <param name="amounts">This month's amount for each savings account (DECISIONS.md 344), by account.</param>
    public async Task<SavingsSummaryDto> SummaryAsync(Guid householdId, IReadOnlyDictionary<Guid, AccountAmount> amounts, CancellationToken ct)
    {
        await EnsureStarterAsync(householdId, ct);
        var (household, today, calendar) = await months.ContextAsync(householdId, ct);
        // A closed savings account (DECISIONS.md 318) is in the chart's past and in what moved into savings then, not in the
        // balances or the split now.
        var (everyAccount, txns, balances) = await BalancesAsync(db, householdId, ct);
        var accounts = everyAccount.Where(a => a.ClosedOn == null).ToList();
        var ids = everyAccount.Select(a => a.Id).ToList();
        // Money moved between two of your savings accounts isn't saving (DECISIONS.md 317): it stays out of the pace and of
        // what moved into savings, though the balances (and the chart) still follow it.
        bool BetweenSavings(Guid? other) => other is { } o && ids.Contains(o);

        // Pace: the last few complete budget months.
        var current = calendar.MonthContaining(today);
        var paceMonths = new List<BudgetMonthRange>();
        var m = current;
        for (var i = 0; i < PaceMonths; i++)
            paceMonths.Add(m = calendar.MonthContaining(m.Start.AddDays(-1)));
        var pace = accounts.ToDictionary(a => a.Id,
            a => SavingsGoals.Pace(txns.Where(t => t.AccountId == a.Id && !BetweenSavings(t.TransferAccountId)).Select(t => (t.Date, t.AmountCents)).ToList(), paceMonths));

        var goals = await db.SavingsGoals.AsNoTracking().Include(g => g.Account)
            .Where(g => g.HouseholdId == householdId).OrderBy(g => g.SortOrder).ThenBy(g => g.CreatedUtc).ToListAsync(ct);

        // The chart: total savings at the end of each of the last 12 budget months, and today.
        var ends = new List<DateOnly>();
        m = current;
        for (var i = 0; i < 12; i++)
            ends.Insert(0, (m = calendar.MonthContaining(m.Start.AddDays(-1))).End);
        ends.Add(today);
        // A closed account counts up to the day it closed: after that its money isn't in your savings.
        var history = ends.Select(d => new BalancePoint(d, everyAccount.Where(a => a.ClosedOn is not { } closed || d < closed).Sum(a =>
            SavingsGoals.History(balances[a.Id], txns.Where(t => t.AccountId == a.Id).Select(t => (t.Date, t.AmountCents)).ToList(), [d])[0].BalanceCents))).ToList();

        // Transfers into savings, tracked automatically: money into a savings account (or, with none linked, transfers out
        // of checking filed as savings).
        var savingsCats = await db.Categories.AsNoTracking().Where(c => c.HouseholdId == householdId && c.Type == CategoryType.SavingsTransfer).Select(c => c.Id).ToListAsync(ct);
        var moves = ids.Count > 0
            ? await db.Transactions.AsNoTracking().Where(t => t.HouseholdId == householdId && ids.Contains(t.AccountId) && t.AmountCents < 0
                                                              && (t.TransferAccountId == null || !ids.Contains(t.TransferAccountId.Value)))
                .OrderByDescending(t => t.Date).Take(60)
                .Select(t => new SavingsTransferDto(t.Date, -t.AmountCents, t.Account.Nickname ?? t.Account.Name, t.IsTransfer ? "Moved to savings" : t.Description)).ToListAsync(ct)
            : await db.Transactions.AsNoTracking().Where(t => t.HouseholdId == householdId && t.AmountCents > 0 && t.CategoryId != null && savingsCats.Contains(t.CategoryId.Value))
                .OrderByDescending(t => t.Date).Take(60)
                .Select(t => new SavingsTransferDto(t.Date, t.AmountCents, t.Account.Nickname ?? t.Account.Name, "Moved to savings")).ToListAsync(ct);
        var thisMonth = moves.Where(m => current.Contains(m.Date)).Sum(m => m.Cents);
        // The savings lines as the budget has them this month, a "this month only" change included (DECISIONS.md 251).
        var monthOnly = await BudgetMonthService.MonthOnlyLimitsAsync(db, householdId, current.Start, ct);
        var planned = (await db.Categories.AsNoTracking().Where(c => c.HouseholdId == householdId && c.Type == CategoryType.SavingsTransfer && !c.IsHidden)
            .Select(c => new { c.Id, c.MonthlyLimitCents }).ToListAsync(ct)).Sum(c => monthOnly.TryGetValue(c.Id, out var o) ? o : c.MonthlyLimitCents);

        // A goal's monthly amount is its account's amount this month (DECISIONS.md 344); with no savings account, the goals
        // tracked by hand get the savings line.
        var planByAccount = accounts.ToDictionary(a => a.Id, a => amounts.TryGetValue(a.Id, out var x) ? x.TotalCents : 0);
        var statuses = SavingsGoals.Status(goals.Select(Input).ToList(), balances, pace, today, planByAccount, accounts.Count == 0 ? planned : 0);

        return new SavingsSummaryDto(
            accounts.Sum(a => Math.Max(0, balances[a.Id])) + goals.Where(g => g.AccountId is null).Sum(g => g.ManualSavedCents ?? 0),
            accounts.OrderBy(a => a.Name).Select(a =>
            {
                var x = amounts.GetValueOrDefault(a.Id);
                return new SavingsAccountDto(a.Id, AccountNames.Short(a), a.Nickname is null ? a.Mask : null, balances[a.Id], a.PlaidAccountId is not null, pace[a.Id],
                    a.MonthlyCents, x?.TotalCents ?? 0, x?.ExtraCents ?? 0, x?.Why, x?.Note);
            }).ToList(),
            goals.Select(g =>
            {
                var s = statuses.Single(x => x.Id == g.Id);
                return new SavingsGoalDto(g.Id, g.Name, g.TargetCents, g.AccountId, g.Account is { } ga ? AccountNames.Short(ga) : null, g.ManualSavedCents, g.IsStarter,
                    s.SavedCents, s.RemainingCents, s.Percent, s.Reached, s.MonthlyCents, s.MonthlySource, s.MonthsToGo, s.ProjectedDate, g.TargetDate);
            }).ToList(),
            history, moves.Take(12).ToList(), thisMonth, planned);
    }

    /// <summary>The first goal is the rainy-day fund of about $1,000 (SPEC 4.5), on the first savings account if there is one.</summary>
    public async Task EnsureStarterAsync(Guid householdId, CancellationToken ct)
    {
        if (await db.SavingsGoals.AnyAsync(g => g.HouseholdId == householdId, ct))
            return;
        var account = await db.Accounts.Where(a => a.HouseholdId == householdId && a.Type == AccountType.Savings && a.IncludedInBudget && a.ClosedOn == null)
            .OrderBy(a => a.CreatedUtc).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        db.SavingsGoals.Add(new SavingsGoal
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, Name = "Rainy-day fund", TargetCents = StarterTargetCents, AccountId = account,
            ManualSavedCents = account is null ? 0 : null, IsStarter = true, CreatedUtc = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync(ct);
    }

    private static GoalInput Input(SavingsGoal g) =>
        new(g.Id, g.Name, g.TargetCents, g.AccountId, g.ManualSavedCents, g.IsStarter, g.SortOrder);
}

/// <summary>SPEC section 9: <c>GET/PUT /savings/goals</c>, plus the split between accounts and a CSV-only account's balance.</summary>
public static class SavingsEndpoints
{
    public const long MaxCents = 100_000_000_00;

    public static void MapSavingsEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/savings").RequireAuthorization();

        g.MapGet("", async (HttpContext ctx, SavingsService svc, Budget.AutoBudgetService auto, Budget.MoneyPlanService money, CancellationToken ct) =>
        {
            await auto.EnsureFreshAsync(ctx.User.HouseholdId(), ct); // "planned this month" is the budget's savings lines (DECISIONS.md 251)
            var amounts = await money.ThisMonthAsync(ctx.User.HouseholdId(), ct);
            var summary = await svc.SummaryAsync(ctx.User.HouseholdId(), amounts.Accounts.Where(a => a.Kind == MoneyKind.Savings).ToDictionary(a => a.Id), ct);
            return summary with { HeldNote = (await money.HeldNotesAsync(ctx.User.HouseholdId(), ct)).Savings };
        });

        // Every past savings transaction, newest first (DECISIONS.md 239): money into and out of your savings accounts, or,
        // with none linked, what you filed as savings (with the goal its line is for).
        g.MapGet("/transactions", async (HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            var householdId = ctx.User.HouseholdId();
            var ids = await db.Accounts.AsNoTracking()
                .Where(a => a.HouseholdId == householdId && a.Type == AccountType.Savings && a.IncludedInBudget).Select(a => a.Id).ToListAsync(ct);
            var goals = await db.SavingsGoals.AsNoTracking().Where(x => x.HouseholdId == householdId).Select(x => x.Name).ToListAsync(ct);
            var rows = ids.Count > 0
                ? await db.Transactions.AsNoTracking().Where(t => t.HouseholdId == householdId && ids.Contains(t.AccountId))
                    .OrderByDescending(t => t.Date).ThenBy(t => t.Merchant).Take(500)
                    .Select(t => new { t.Id, t.Date, Cents = -t.AmountCents, Account = t.Account.Nickname ?? t.Account.Name, t.IsTransfer, t.Merchant, t.Description, Line = (string?)null })
                    .ToListAsync(ct)
                : await db.Transactions.AsNoTracking()
                    .Where(t => t.HouseholdId == householdId && t.Category != null && t.Category.Type == CategoryType.SavingsTransfer)
                    .OrderByDescending(t => t.Date).ThenBy(t => t.Merchant).Take(500)
                    .Select(t => new { t.Id, t.Date, Cents = t.AmountCents, Account = t.Account.Nickname ?? t.Account.Name, t.IsTransfer, t.Merchant, t.Description, Line = (string?)t.Category!.Name })
                    .ToListAsync(ct);
            return rows.Select(t => new SavingsHistoryItemDto(t.Id, t.Date, t.Cents, t.Account,
                t.IsTransfer ? (t.Cents >= 0 ? "Moved to savings" : "Moved out of savings") : (string.IsNullOrWhiteSpace(t.Merchant) ? t.Description : t.Merchant),
                t.Line is not null && goals.Contains(t.Line) ? t.Line : null)).ToList();
        });

        g.MapPost("/goals", async (GoalRequest req, HttpContext ctx, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var householdId = ctx.User.HouseholdId();
            if (await ValidateAsync(req, householdId, db, ct) is { } problem) return problem;
            var order = await db.SavingsGoals.Where(x => x.HouseholdId == householdId).MaxAsync(x => (int?)x.SortOrder, ct) ?? -1;
            var goal = new SavingsGoal
            {
                Id = Guid.NewGuid(), HouseholdId = householdId, Name = req.Name.Trim(), TargetCents = req.TargetCents, AccountId = req.AccountId,
                ManualSavedCents = req.AccountId is null ? req.ManualSavedCents ?? 0 : null, TargetDate = req.TargetDate,
                SortOrder = order + 1, CreatedUtc = clock.GetUtcNow().UtcDateTime,
            };
            db.SavingsGoals.Add(goal);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { goal.Id });
        });

        g.MapPut("/goals/{id:guid}", async (Guid id, GoalRequest req, HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            var householdId = ctx.User.HouseholdId();
            var goal = await db.SavingsGoals.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
            if (goal is null) return Results.NotFound();
            if (await ValidateAsync(req, householdId, db, ct) is { } problem) return problem;
            (goal.Name, goal.TargetCents, goal.AccountId, goal.MonthlyCents) = (req.Name.Trim(), req.TargetCents, req.AccountId, null);
            goal.ManualSavedCents = req.AccountId is null ? req.ManualSavedCents ?? 0 : null;
            goal.TargetDate = req.TargetDate;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // The starter fund can't be removed (it's the first goal, SPEC 4.5); others can.
        g.MapDelete("/goals/{id:guid}", async (Guid id, HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            var goal = await db.SavingsGoals.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == ctx.User.HouseholdId(), ct);
            if (goal is null) return Results.NotFound();
            if (goal.IsStarter)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["id"] = ["The rainy-day fund is your starter goal; change its target instead."] });
            db.SavingsGoals.Remove(goal);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // Its monthly amount (DECISIONS.md 344): one you type, or Auto (null), from its goals once your cards are paid off.
        g.MapPut("/accounts/{id:guid}/amount", async (Guid id, SavingsAmountRequest req, HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            var a = await db.Accounts.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == ctx.User.HouseholdId() && x.Type == AccountType.Savings, ct);
            if (a is null) return Results.NotFound();
            if (req.MonthlyCents is < 0 or > MaxCents)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["monthlyCents"] = ["Enter an amount in dollars, or pick Auto."] });
            a.MonthlyCents = req.MonthlyCents;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // A savings account imported from CSV has no balance from a bank: you enter it. A bank-linked one follows the bank.
        g.MapPut("/accounts/{id:guid}/balance", async (Guid id, BalanceRequest req, HttpContext ctx, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var a = await db.Accounts.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == ctx.User.HouseholdId() && x.Type == AccountType.Savings, ct);
            if (a is null) return Results.NotFound();
            if (a.PlaidAccountId is not null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["balanceCents"] = ["This balance comes from your bank."] });
            if (req.BalanceCents is < 0 or > MaxCents)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["balanceCents"] = ["Enter the balance in dollars."] });
            a.CurrentBalanceCents = req.BalanceCents;
            // True as of today: only what comes in or goes out after today moves it (DECISIONS.md 189).
            var zone = await db.Households.Where(h => h.Id == a.HouseholdId).Select(h => h.TimeZoneId).SingleAsync(ct);
            a.BalanceAsOf = HomeSummaryService.TodayIn(zone, clock);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static async Task<IResult?> ValidateAsync(GoalRequest r, Guid householdId, AppDbContext db, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 120) errors["name"] = ["Give it a name (up to 120 characters)."];
        if (r.TargetCents is <= 0 or > MaxCents) errors["targetCents"] = ["Enter the target in dollars."];
        if (r.ManualSavedCents is < 0 or > MaxCents) errors["manualSavedCents"] = ["Enter what you've saved in dollars."];
        if (r.AccountId is { } a && !await db.Accounts.AnyAsync(x => x.Id == a && x.HouseholdId == householdId && x.Type == AccountType.Savings, ct))
            errors["accountId"] = ["Pick one of your savings accounts."];
        return errors.Count == 0 ? null : Results.ValidationProblem(errors);
    }
}
