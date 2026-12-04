using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Budget;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Plaid;
using SmoothBudget.Core.Budgeting;
using SmoothBudget.Core.Debt;
using SmoothBudget.Core.Security;

namespace SmoothBudget.Api.Debt;

/// <param name="NeedsDetails">APR or minimum missing, so it isn't in the payoff plan yet.</param>
/// <param name="PaidOffBy">The month it reaches $0 under your plan.</param>
public record DebtDto(
    Guid Id, string Name, string? Mask, bool IsCard, long BalanceCents, int? AprBps, long? MinimumCents, int? DueDay, DateOnly? NextDueDate,
    long? CreditLimitCents, int? UtilizationPercent, long StartingBalanceCents, DateOnly StartedOn, bool FromBank, bool IsHidden,
    bool NeedsDetails, DateOnly? PaidOffBy, long InterestCents,
    // The balance comes from the bank (a linked card), so it isn't editable here.
    bool BalanceFromBank = false,
    // Interest charged on it this year, and the latest charge (DECISIONS.md 232).
    long InterestChargedThisYearCents = 0, long? LastInterestCents = null, DateOnly? LastInterestDate = null,
    // A card that isn't bank-linked (DECISIONS.md 253): the balance you typed and when; what's owed follows from there.
    long? TypedBalanceCents = null, DateOnly? TypedOn = null,
    // The card's account, whose page in More → Accounts is where it's edited (DECISIONS.md 326). Null for a loan.
    Guid? AccountId = null,
    // Its monthly amount (DECISIONS.md 344): the one you typed (null: Auto), a card's payoff date, and this month's amount
    // with its share of the money set aside, why, and a short note when Auto's amount doesn't fit.
    long? MonthlyCents = null, DateOnly? PayoffBy = null, long PlannedCents = 0, long ExtraCents = 0, string? AmountWhy = null, string? AmountNote = null);

public record DebtSeriesDto(Guid Id, string Name);

/// <param name="Month">The first day of the month: for a past point, owed at that month's end; the first projected point is now.</param>
/// <param name="ByAccount">Each card's or loan's balance, in the group's <see cref="DebtGroupDto.Series"/> order.</param>
public record DebtPointDto(DateOnly Month, long TotalCents, IReadOnlyList<long> ByAccount);

/// <summary>Credit (your cards) or Loans on the Debt page (DECISIONS.md 344).</summary>
/// <param name="LimitCents">The cards' credit limits added up (null when none is known, and always for loans).</param>
/// <param name="Past">The last 12 months' ends, oldest first (none for loans: they have no transactions to work back from).</param>
/// <param name="Projection">From now, a month at a time, at this month's amounts, until it's paid off.</param>
/// <param name="MonthlyCents">This month's amounts for the group added up.</param>
public record DebtGroupDto(long OwedCents, long? LimitCents, IReadOnlyList<DebtSeriesDto> Series, IReadOnlyList<DebtPointDto> Past,
    IReadOnlyList<DebtPointDto> Projection, DateOnly? PaidOffBy, bool NeverPaysOff, long MonthlyCents);

/// <param name="OwedCents">Cards and loans together.</param>
public record DebtSummaryDto(long OwedCents, int NeedsDetailsCount, IReadOnlyList<DebtDto> Debts, DebtGroupDto? Credit, DebtGroupDto? Loans);

public record DebtRequest(string Name, long? BalanceCents, int? AprBps, long? MinimumCents, int? DueDay, long? CreditLimitCents, long? StartingBalanceCents, bool IsHidden = false);
public record DebtAmountRequest(long? MonthlyCents, DateOnly? PayoffBy);
public record FromBankResult(int Updated, string? Message);

/// <summary>
/// The Debt tab (SPEC 4.4): your cards (followed from their accounts) and loans, the payoff plan under your
/// strategy with its debt-free date, the other strategy for comparison, and progress since tracking started.
/// The math is <see cref="DebtPayoff"/>; this only gathers the inputs.
/// </summary>
public class DebtService(AppDbContext db, PlaidClient plaid, SecretBox secrets, TimeProvider clock, ILogger<DebtService> log)
{
    /// <summary>Every credit card gets a debt row the first time it's seen, and card balances follow their accounts.</summary>
    public async Task<List<DebtAccount>> SyncCardsAsync(Guid householdId, CancellationToken ct)
    {
        var today = await TodayAsync(householdId, ct);
        var cards = await db.Accounts.Where(a => a.HouseholdId == householdId && a.Type == AccountType.CreditCard && a.IncludedInBudget && a.ClosedOn == null).ToListAsync(ct);
        var debts = await db.DebtAccounts.Include(d => d.Account).Where(d => d.HouseholdId == householdId).ToListAsync(ct);
        foreach (var card in cards)
        {
            var owed = Math.Max(0, -card.CurrentBalanceCents);
            var d = debts.FirstOrDefault(x => x.AccountId == card.Id);
            if (d is null)
            {
                d = new DebtAccount
                {
                    Id = Guid.NewGuid(), HouseholdId = householdId, AccountId = card.Id, Account = card, Name = card.Name,
                    BalanceCents = owed, StartingBalanceCents = owed, StartedOn = today, CreatedUtc = clock.GetUtcNow().UtcDateTime,
                };
                db.DebtAccounts.Add(d);
                debts.Add(d);
            }
            if (card.PlaidAccountId is not null)
                d.BalanceCents = owed; // a bank-linked card follows its account; a CSV-only card's balance is yours to enter
            if (card.CreditLimitCents is { } limit)
                d.CreditLimitCents = limit;
        }
        await FollowTypedBalancesAsync(householdId, debts, ct);
        await db.SaveChangesAsync(ct);
        // A closed card leaves Debt (DECISIONS.md 318); its payments stay in the months they were made.
        return debts.Where(d => d.AccountId is null || d.Account!.IncludedInBudget && d.Account.ClosedOn == null).ToList();
    }

    /// <summary>
    /// A card that isn't bank-linked follows what the app can see (DECISIONS.md 253): the balance you typed, plus what was
    /// charged to it on later days (purchases, fees and interest, less refunds, from its uploads), less what it was paid
    /// on later days. A payment counts as it leaves checking, before the card's next upload shows it
    /// (<see cref="CardPayments"/>, which never counts both sides). Typing the balance again starts over from that day.
    /// </summary>
    private async Task FollowTypedBalancesAsync(Guid householdId, List<DebtAccount> debts, CancellationToken ct)
    {
        var typed = debts.Where(d => d.Account is { PlaidAccountId: null } && d.TypedOn is not null && d.TypedBalanceCents is not null).ToList();
        if (typed.Count == 0) return;
        var from = typed.Min(d => d.TypedOn!.Value).AddDays(1);
        var cardIds = typed.Select(d => d.AccountId!.Value).ToList();
        var charges = await db.Transactions.AsNoTracking()
            .Where(t => t.HouseholdId == householdId && cardIds.Contains(t.AccountId) && t.Date >= from && !t.IsTransfer
                        && t.Kind != Core.Transactions.TransactionKind.CardPayment)
            .Select(t => new { t.AccountId, t.Date, t.AmountCents }).ToListAsync(ct);
        var payments = await CardPayments.LoadAsync(db, householdId, from, null, ct);
        foreach (var d in typed)
        {
            var on = d.TypedOn!.Value;
            d.BalanceCents = Math.Max(0, d.TypedBalanceCents!.Value
                + charges.Where(t => t.AccountId == d.AccountId && t.Date > on).Sum(t => t.AmountCents)
                - payments.Where(p => p.CardAccountId == d.AccountId && p.Date > on).Sum(p => p.Cents));
        }
    }

    /// <summary>
    /// The Debt page (DECISIONS.md 344): your cards' Credit (each card's balance and their total over the last year, and
    /// where this month's amounts take them, under the cards' combined limit) and, when you have any, your Loans the same
    /// way. A loan never adds to the credit limit. Each card and loan with its amount this month.
    /// </summary>
    /// <param name="amounts">This month's amount for each account, as the budget plans it.</param>
    public async Task<DebtSummaryDto> SummaryAsync(Guid householdId, MonthlyAmountsResult amounts, CancellationToken ct)
    {
        var debts = await SyncCardsAsync(householdId, ct);
        var h = await db.Households.AsNoTracking().SingleAsync(x => x.Id == householdId, ct);
        var today = Home.HomeSummaryService.TodayIn(h.TimeZoneId, clock);
        var start = new DateOnly(today.Year, today.Month, 1);
        var visible = debts.Where(d => !d.IsHidden).ToList();
        var byId = amounts.Accounts.ToDictionary(a => a.Id);
        long Monthly(DebtAccount d) => byId.TryGetValue(d.Id, out var a) ? a.TotalCents : Math.Min(d.MinimumPaymentCents ?? 0, d.BalanceCents);

        // Each group's plan: every debt in it gets its amount this month, every month, the extra shared the same way; a
        // debt paid off frees its amount for the others (DebtPayoff.SimulateShares).
        PayoffResult? Simulate(List<DebtAccount> group)
        {
            var owing = group.Where(d => d.BalanceCents > 0).ToList();
            if (owing.Count == 0) return null;
            var inputs = owing.Select(Input).Select(i => i with { MinimumCents = Math.Min(i.MinimumCents, i.BalanceCents) }).ToList();
            var extra = Math.Max(0, owing.Sum(Monthly) - inputs.Sum(i => i.MinimumCents));
            var weights = owing.ToDictionary(d => d.Id, d => Math.Max(0, Monthly(d) - Math.Min(d.MinimumPaymentCents ?? 0, d.BalanceCents)));
            return DebtPayoff.SimulateShares(inputs, extra, weights);
        }
        var cards = visible.Where(d => d.AccountId is not null).ToList();
        var loans = visible.Where(d => d.AccountId is null).ToList();
        var cardPlan = Simulate(cards);
        var loanPlan = Simulate(loans);
        DateOnly? MonthOf(int? m) => m is { } n ? start.AddMonths(n) : null;
        DateOnly? PaidOffBy(DebtAccount d)
        {
            var plan = d.AccountId is null ? loanPlan : cardPlan;
            var outcome = plan?.Debts.FirstOrDefault(o => o.Id == d.Id);
            return outcome?.PaidOffInMonth is { } m ? MonthOf(m) : null;
        }

        // Interest charged, from the Card interest line's charges tied to each debt (DECISIONS.md 232).
        var interestLine = await db.Categories.AsNoTracking()
            .Where(c => c.HouseholdId == householdId && c.Type == CategoryType.FixedBill && c.Name == Core.Transactions.CardInterest.CategoryName)
            .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        var yearStart = new DateOnly(today.Year, 1, 1);
        var charged = interestLine is not { } lineId ? [] : await db.Transactions.AsNoTracking()
            .Where(t => t.HouseholdId == householdId && t.CategoryId == lineId && t.DebtAccountId != null && t.Date >= today.AddYears(-1))
            .Select(t => new { Debt = t.DebtAccountId!.Value, t.Date, t.AmountCents }).ToListAsync(ct);
        var interestByDebt = charged.GroupBy(x => x.Debt).ToDictionary(g => g.Key, g => (
            Year: g.Where(x => x.Date >= yearStart).Sum(x => x.AmountCents),
            Last: g.OrderByDescending(x => x.Date).First()));

        var dtos = visible.Concat(debts.Where(d => d.IsHidden))
            .OrderBy(d => d.IsHidden).ThenBy(d => d.AccountId is null).ThenByDescending(d => d.AprBps ?? -1).ThenByDescending(d => d.BalanceCents)
            .Select(d =>
            {
                var limit = d.CreditLimitCents;
                var amount = byId.GetValueOrDefault(d.Id);
                return new DebtDto(d.Id, d.Account?.Nickname ?? d.Name, d.Account?.Nickname is null ? d.Account?.Mask : null, d.AccountId is not null, d.BalanceCents, d.AprBps, d.MinimumPaymentCents, d.DueDay,
                    d.DueDay is { } day ? NextDue(today, day) : null, limit,
                    limit is > 0 ? (int)Math.Round(d.BalanceCents * 100m / limit.Value, MidpointRounding.AwayFromZero) : null,
                    d.StartingBalanceCents, d.StartedOn, d.FromBank, d.IsHidden,
                    !d.IsHidden && d.BalanceCents > 0 && (d.AprBps is null || d.MinimumPaymentCents is null),
                    d.IsHidden ? null : PaidOffBy(d), 0, d.Account?.PlaidAccountId is not null,
                    interestByDebt.TryGetValue(d.Id, out var i) ? Math.Max(0, i.Year) : 0, i.Last?.AmountCents, i.Last?.Date,
                    d.Account is { PlaidAccountId: null } ? d.TypedBalanceCents : null, d.Account is { PlaidAccountId: null } ? d.TypedOn : null,
                    d.AccountId, d.MonthlyCents, d.AccountId is null ? null : d.PayoffBy, amount?.TotalCents ?? 0, amount?.ExtraCents ?? 0, amount?.Why, amount?.Note);
            }).ToList();

        // The last 12 months (DECISIONS.md 141): each card's balance worked back from its transactions (a purchase after a
        // month's end wasn't owed yet; a payment after it still was). Loans have no transactions to work back from, so their
        // chart starts today.
        var cardIds = cards.Select(d => d.AccountId!.Value).ToList();
        var since = start.AddMonths(-12);
        var cardTxns = await db.Transactions.AsNoTracking().Where(t => cardIds.Contains(t.AccountId) && t.Date >= since)
            .Select(t => new { t.AccountId, t.Date, t.AmountCents }).ToListAsync(ct);
        var first = cardIds.Count == 0 ? null : await db.Transactions.Where(t => cardIds.Contains(t.AccountId)).MinAsync(t => (DateOnly?)t.Date, ct);
        var past = new List<DebtPointDto>();
        for (var i = 12; i >= 1; i--)
        {
            var m = start.AddMonths(-i);
            var end = m.AddMonths(1).AddDays(-1);
            if (first is null || end < first) continue;
            var each = cards.Select(d => Math.Max(0, d.BalanceCents - cardTxns.Where(t => t.AccountId == d.AccountId && t.Date > end).Sum(t => t.AmountCents))).ToList();
            past.Add(new DebtPointDto(m, each.Sum(), each));
        }

        static List<DebtPointDto> Projection(List<DebtAccount> group, PayoffResult? plan, DateOnly start)
        {
            var now = group.Select(d => Math.Max(0, d.BalanceCents)).ToList();
            var points = new List<DebtPointDto> { new(start, now.Sum(), now) };
            if (plan is null || plan.NeverPaysOff) return points;
            foreach (var m in plan.Schedule)
            {
                var each = group.Select(d => m.BalancesCents.GetValueOrDefault(d.Id)).ToList();
                points.Add(new DebtPointDto(start.AddMonths(m.Month), each.Sum(), each));
            }
            return points;
        }
        DebtGroupDto Group(List<DebtAccount> group, PayoffResult? plan, List<DebtPointDto> history, long? limit) => new(
            group.Sum(d => d.BalanceCents), limit, group.Select(d => new DebtSeriesDto(d.Id, Label(d))).ToList(), history, Projection(group, plan, start),
            plan is null ? null : plan.NeverPaysOff ? null : MonthOf(plan.Months), plan?.NeverPaysOff ?? false, group.Sum(Monthly));

        // The credit limit is the cards' limits only (DECISIONS.md 344): a loan's original amount isn't credit you can use.
        var limit = cards.Sum(d => d.CreditLimitCents ?? 0);
        return new DebtSummaryDto(
            visible.Sum(d => d.BalanceCents), dtos.Count(d => d.NeedsDetails), dtos,
            cards.Count > 0 ? Group(cards, cardPlan, past, limit > 0 ? limit : null) : null,
            loans.Count > 0 ? Group(loans, loanPlan, [], null) : null);
    }

    /// <summary>The debts ready for the plan, for the budget generator and the sweep (cards only).</summary>
    public async Task<List<DebtInput>> CardInputsAsync(Guid householdId, CancellationToken ct)
    {
        var debts = await SyncCardsAsync(householdId, ct);
        return debts.Where(d => !d.IsHidden && d.AccountId is not null && d.BalanceCents > 0 && d.AprBps is not null && d.MinimumPaymentCents is not null)
            .Select(Input).ToList();
    }

    /// <summary>
    /// Fills APR, minimum and due day from the bank (Plaid Liabilities) where it shares them, without overwriting
    /// what you typed in. Many connections don't include card details; that's fine, you enter them by hand.
    /// </summary>
    public async Task<FromBankResult> FromBankAsync(Guid householdId, CancellationToken ct)
    {
        await SyncCardsAsync(householdId, ct);
        var items = await db.PlaidItems.Where(i => i.HouseholdId == householdId).ToListAsync(ct);
        if (items.Count == 0)
            return new FromBankResult(0, "No bank connections. Enter your APRs and minimums by hand.");
        var debts = await db.DebtAccounts.Include(d => d.Account)
            .Where(d => d.HouseholdId == householdId && d.Account != null && d.Account.PlaidAccountId != null).ToListAsync(ct);
        int updated = 0, unavailable = 0;
        foreach (var item in items)
        {
            LiabilitiesGetResponse r;
            try
            {
                r = await plaid.GetLiabilitiesAsync(secrets.Decrypt(item.AccessTokenEncrypted), ct);
            }
            catch (PlaidException ex)
            {
                log.LogInformation("Liabilities unavailable for item {ItemId}: {ErrorCode}", item.Id, ex.ErrorCode);
                unavailable++;
                continue;
            }
            foreach (var c in r.Liabilities.Credit ?? [])
            {
                var d = debts.FirstOrDefault(x => x.Account!.PlaidAccountId == c.AccountId && x.Account.PlaidItemId == item.Id);
                if (d is null) continue;
                var changed = false;
                var apr = c.Aprs?.FirstOrDefault(a => a.AprType == "purchase_apr") ?? c.Aprs?.FirstOrDefault();
                if (apr is not null && (d.AprBps is null || d.FromBank))
                {
                    d.AprBps = (int)Math.Round(apr.AprPercentage * 100m, MidpointRounding.AwayFromZero);
                    changed = true;
                }
                if (c.MinimumPaymentAmount is { } min && (d.MinimumPaymentCents is null || d.FromBank))
                {
                    d.MinimumPaymentCents = (long)Math.Round(min * 100m, MidpointRounding.AwayFromZero);
                    changed = true;
                }
                if (c.NextPaymentDueDate is { } due && (d.DueDay is null || d.FromBank))
                {
                    // A due date on the last day of its month means "the last day" (stored as 31), so it moves with the month.
                    d.DueDay = due.Day == DateTime.DaysInMonth(due.Year, due.Month) ? 31 : due.Day;
                    changed = true;
                }
                if (changed)
                {
                    d.FromBank = true;
                    updated++;
                }
            }
        }
        await db.SaveChangesAsync(ct);
        return new FromBankResult(updated, unavailable == items.Count
            ? "Your bank connection doesn't share card details (APR, minimum). Enter them by hand; they're on your statement."
            : updated == 0 ? "Nothing new from your bank." : null);
    }

    private static DebtInput Input(DebtAccount d) => new(d.Id, Label(d), d.BalanceCents, d.AprBps ?? 0, d.MinimumPaymentCents ?? 0);

    public static string Label(DebtAccount d) => d.Account is { } a ? AccountNames.Label(d.Name, a.Mask, a.Nickname) : d.Name;

    /// <summary>The next due date on or after today. Day 31 means "the last day of the month"; any day past the end of a short month falls on its last day.</summary>
    public static DateOnly NextDue(DateOnly today, int dueDay)
    {
        DateOnly In(DateOnly month) => new(month.Year, month.Month, Math.Min(dueDay, DateTime.DaysInMonth(month.Year, month.Month)));
        var thisMonth = In(today);
        return thisMonth >= today ? thisMonth : In(today.AddMonths(1));
    }

    private async Task<DateOnly> TodayAsync(Guid householdId, CancellationToken ct) =>
        Home.HomeSummaryService.TodayIn(await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct), clock);
}
