using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Debt;

namespace SmoothBudget.Api.Debt;

/// <summary>One calendar month's interest charged, across every card and loan (DECISIONS.md 237).</summary>
public record InterestMonthDto(DateOnly Month, long Cents, bool Current);

/// <summary>One interest charge, and the card or loan it was charged on when known.</summary>
public record InterestChargeDto(Guid Id, DateOnly Date, string Merchant, long AmountCents, Guid? DebtId, string? DebtName);

/// <summary>One payment to a card or loan (DECISIONS.md 240), as a positive amount.</summary>
public record DebtPaymentDto(Guid Id, DateOnly Date, string Merchant, long AmountCents, Guid? DebtId, string? DebtName);

/// <summary>The Debt tab's interest: the last 12 months, and every charge (newest first).</summary>
public record InterestHistoryDto(IReadOnlyList<InterestMonthDto> Months, IReadOnlyList<InterestChargeDto> Charges, long LastYearCents);

/// <summary>SPEC 4.4 and section 9: <c>GET /debt</c> (summary and projection), each debt's monthly amount (DECISIONS.md 344).</summary>
public static class DebtEndpoints
{
    public const int MaxAprBps = 10_000; // 100%
    public const long MaxCents = 100_000_000_00; // $100M: anything bigger is a typo

    public static void MapDebtEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/debt").RequireAuthorization();

        g.MapGet("", async (HttpContext ctx, DebtService debts, Budget.AutoBudgetService auto, Budget.MoneyPlanService money, CancellationToken ct) =>
        {
            // The projection uses this month's amounts as the budget plans them (DECISIONS.md 344): refresh it first, so a
            // debt you just edited doesn't show against the plan from before the edit.
            await auto.EnsureFreshAsync(ctx.User.HouseholdId(), ct);
            return Results.Ok(await debts.SummaryAsync(ctx.User.HouseholdId(), await money.ThisMonthAsync(ctx.User.HouseholdId(), ct), ct));
        });

        // Its monthly amount (DECISIONS.md 344): one you type, never below the minimum, or Auto (null); and a card's payoff
        // date for Auto.
        g.MapPut("/{id:guid}/amount", async (Guid id, DebtAmountRequest req, HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            var d = await db.DebtAccounts.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == ctx.User.HouseholdId(), ct);
            if (d is null) return Results.NotFound();
            if (req.MonthlyCents is < 0 or > MaxCents)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["monthlyCents"] = ["Enter an amount in dollars, or pick Auto."] });
            if (req.PayoffBy is not null && d.AccountId is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["payoffBy"] = ["A loan pays off on its own schedule."] });
            (d.MonthlyCents, d.PayoffBy) = (req.MonthlyCents, req.PayoffBy);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // Interest charged (DECISIONS.md 237): the Card interest line's charges, by calendar month for the chart and one by one.
        g.MapGet("/interest", async (HttpContext ctx, AppDbContext db, CardInterestService interest, TimeProvider clock, CancellationToken ct) =>
        {
            var householdId = ctx.User.HouseholdId();
            await interest.EnsureAsync(householdId, ct); // interest still in spending moves, and gets its card
            var tz = await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct);
            var today = Home.HomeSummaryService.TodayIn(tz, clock);
            var line = await db.Categories.AsNoTracking()
                .Where(c => c.HouseholdId == householdId && c.Type == Core.Budgeting.CategoryType.FixedBill && c.Name == Core.Transactions.CardInterest.CategoryName)
                .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
            var debts = await db.DebtAccounts.AsNoTracking().Where(d => d.HouseholdId == householdId)
                .Select(d => new { d.Id, d.Name, Mask = d.Account != null ? d.Account.Mask : null, Nick = d.Account != null ? d.Account.Nickname : null }).ToDictionaryAsync(d => d.Id, ct);
            var charges = line is not { } lineId ? [] : await db.Transactions.AsNoTracking()
                .Where(t => t.HouseholdId == householdId && t.CategoryId == lineId && t.AmountCents > 0)
                .OrderByDescending(t => t.Date).ThenBy(t => t.Merchant).Take(500)
                .Select(t => new { t.Id, t.Date, t.Merchant, t.AmountCents, t.DebtAccountId }).ToListAsync(ct);

            var thisMonth = new DateOnly(today.Year, today.Month, 1);
            var months = Enumerable.Range(0, 12).Select(i => thisMonth.AddMonths(i - 11))
                .Select(m => new InterestMonthDto(m, charges.Where(t => t.Date >= m && t.Date < m.AddMonths(1)).Sum(t => t.AmountCents), m == thisMonth))
                .ToList();
            string? Name(Guid? id) => id is { } d && debts.TryGetValue(d, out var x) ? AccountNames.Label(x.Name, x.Mask, x.Nick) : null;
            return Results.Ok(new InterestHistoryDto(months,
                charges.Select(t => new InterestChargeDto(t.Id, t.Date, t.Merchant, t.AmountCents, t.DebtAccountId, Name(t.DebtAccountId))).ToList(),
                months.Sum(m => m.Cents)));
        });

        // Past payments (DECISIONS.md 240, 244): payments each card received (its own account's side, or the payment leaving
        // checking when the card's side isn't in yet), and payments you filed toward a loan or a debt without a linked account.
        g.MapGet("/payments", async (HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            var householdId = ctx.User.HouseholdId();
            var debts = await db.DebtAccounts.AsNoTracking().Where(d => d.HouseholdId == householdId)
                .Select(d => new { d.Id, d.Name, d.AccountId, Mask = d.Account != null ? d.Account.Mask : null, Nick = d.Account != null ? d.Account.Nickname : null }).ToListAsync(ct);
            var byAccount = debts.Where(d => d.AccountId is not null).GroupBy(d => d.AccountId!.Value).ToDictionary(g => g.Key, g => g.First().Id);
            var unlinked = debts.Where(d => d.AccountId is null).Select(d => d.Id).ToList();
            var onCards = (await CardPayments.LoadAsync(db, householdId, null, null, ct)).Take(500)
                .Select(p => new { p.Id, p.Date, p.Merchant, p.Cents, AccountId = p.CardAccountId, Debt = (Guid?)null }).ToList();
            var toward = await db.Transactions.AsNoTracking()
                .Where(t => t.HouseholdId == householdId && t.DebtAccountId != null && unlinked.Contains(t.DebtAccountId.Value) && t.AmountCents > 0
                            && t.Category != null && t.Category.Type == Core.Budgeting.CategoryType.DebtPayment)
                .OrderByDescending(t => t.Date).Take(500)
                .Select(t => new { t.Id, t.Date, t.Merchant, Cents = t.AmountCents, t.AccountId, Debt = t.DebtAccountId }).ToListAsync(ct);
            string? Name(Guid? id) => debts.FirstOrDefault(d => d.Id == id) is { } d ? AccountNames.Label(d.Name, d.Mask, d.Nick) : null;
            return onCards.Concat(toward)
                .Select(t =>
                {
                    var debt = t.Debt ?? (byAccount.TryGetValue(t.AccountId, out var id) ? id : null);
                    return new DebtPaymentDto(t.Id, t.Date, t.Merchant, t.Cents, debt, Name(debt));
                })
                .OrderByDescending(p => p.Date).ThenBy(p => p.Merchant).Take(500).ToList();
        });

        // A loan or other debt entered by hand (cards are added automatically from their accounts).
        g.MapPost("", async (DebtRequest req, HttpContext ctx, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (Validate(req, manual: true) is { } problem) return problem;
            var balance = req.BalanceCents!.Value;
            var d = new DebtAccount
            {
                Id = Guid.NewGuid(), HouseholdId = ctx.User.HouseholdId(), Name = req.Name.Trim(), BalanceCents = balance,
                AprBps = req.AprBps, MinimumPaymentCents = req.MinimumCents, DueDay = req.DueDay, CreditLimitCents = req.CreditLimitCents,
                StartingBalanceCents = req.StartingBalanceCents ?? balance, StartedOn = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime),
                CreatedUtc = clock.GetUtcNow().UtcDateTime,
            };
            db.DebtAccounts.Add(d);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { d.Id });
        });

        g.MapPut("/{id:guid}", async (Guid id, DebtRequest req, HttpContext ctx, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var d = await db.DebtAccounts.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == ctx.User.HouseholdId(), ct);
            if (d is null) return Results.NotFound();
            var bankBalance = d.AccountId is not null && await db.Accounts.AnyAsync(a => a.Id == d.AccountId && a.PlaidAccountId != null, ct);
            if (Validate(req, manual: !bankBalance) is { } problem) return problem;
            if (d.AprBps != req.AprBps || d.MinimumPaymentCents != req.MinimumCents || d.DueDay != req.DueDay)
                d.FromBank = false; // yours now: the bank won't overwrite it
            if (d.AccountId is null)
                d.Name = req.Name.Trim(); // a card is named on its account's page (DECISIONS.md 326)
            d.AprBps = req.AprBps;
            d.MinimumPaymentCents = req.MinimumCents;
            d.DueDay = req.DueDay;
            d.IsHidden = req.IsHidden;
            if (!bankBalance)
            {
                if (d.StartingBalanceCents == 0 && req.StartingBalanceCents is null)
                    d.StartingBalanceCents = req.BalanceCents!.Value; // first time you enter it: that's where you started
                // A card that isn't bank-linked follows its payments and charges from the day you type its balance
                // (DECISIONS.md 253). Saving the form without changing the number doesn't start that over.
                if (d.AccountId is not null && (d.TypedOn is null || d.BalanceCents != req.BalanceCents!.Value))
                {
                    var zone = await db.Households.Where(h => h.Id == d.HouseholdId).Select(h => h.TimeZoneId).SingleAsync(ct);
                    (d.TypedBalanceCents, d.TypedOn) = (req.BalanceCents!.Value, Home.HomeSummaryService.TodayIn(zone, clock));
                }
                d.BalanceCents = req.BalanceCents!.Value; // a bank-linked card's balance comes from its account
            }
            if (req.CreditLimitCents is not null || d.AccountId is null)
                d.CreditLimitCents = req.CreditLimitCents;
            if (req.StartingBalanceCents is { } start)
                d.StartingBalanceCents = start;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // Cards can only be hidden (they come back with their account); loans can be removed.
        g.MapDelete("/{id:guid}", async (Guid id, HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            var d = await db.DebtAccounts.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == ctx.User.HouseholdId(), ct);
            if (d is null) return Results.NotFound();
            if (d.AccountId is not null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["id"] = ["A card follows its account. Hide it instead."] });
            db.DebtAccounts.Remove(d);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/from-bank", async (HttpContext ctx, DebtService debts, CancellationToken ct) =>
            await debts.FromBankAsync(ctx.User.HouseholdId(), ct));
    }

    private static IResult? Validate(DebtRequest r, bool manual)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 120) errors["name"] = ["Give it a name (up to 120 characters)."];
        if (manual && r.BalanceCents is null or < 0 or > MaxCents) errors["balanceCents"] = ["Enter what you owe."];
        if (r.AprBps is < 0 or > MaxAprBps) errors["aprBps"] = ["APR is between 0% and 100%."];
        if (r.MinimumCents is < 0 or > MaxCents) errors["minimumCents"] = ["Enter the minimum payment in dollars."];
        if (r.DueDay is < 1 or > 31) errors["dueDay"] = ["Pick a day from 1 to 31."];
        if (r.CreditLimitCents is < 0 or > MaxCents) errors["creditLimitCents"] = ["Enter the limit in dollars."];
        if (r.StartingBalanceCents is < 0 or > MaxCents) errors["startingBalanceCents"] = ["Enter what you owed when you started."];
        return errors.Count == 0 ? null : Results.ValidationProblem(errors);
    }
}
