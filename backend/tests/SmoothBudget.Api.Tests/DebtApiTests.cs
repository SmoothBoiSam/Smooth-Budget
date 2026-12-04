using System.Net;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Budget;
using SmoothBudget.Api.Debt;
using SmoothBudget.Api.Import;
using SmoothBudget.Api.Plaid;
using SmoothBudget.Core.Budgeting;
using SmoothBudget.Core.Debt;

namespace SmoothBudget.Api.Tests;

/// <summary>Milestone 5: the Debt tab, card details from the bank, and the sweep going to the highest APR. All data invented.</summary>
public class DebtApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private async Task<(HttpClient Client, Guid Household)> NewUserAsync()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
        var client = app.CreateClient();
        var reg = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"));
        return (client, (await reg.Content.ReadFromJsonAsync<MeResponse>(Json))!.HouseholdId);
    }

    private static async Task<DebtSummaryDto> Summary(HttpClient c) =>
        (await c.GetFromJsonAsync<DebtSummaryDto>("/api/debt", Json))!;

    private static Task<HttpResponseMessage> Put(HttpClient c, DebtDto d, long? balance, int? apr, long? min, int? due = null, long? limit = null) =>
        c.PutAsJsonAsync($"/api/debt/{d.Id}", new DebtRequest(d.Name, balance, apr, min, due, limit, null), Json);

    [Fact]
    public async Task A_card_becomes_a_debt_that_needs_its_APR_and_then_gets_a_payoff_plan()
    {
        var (c, _) = await NewUserAsync();
        await c.PostAsJsonAsync("/api/accounts", new { name = "Test Visa", type = "CreditCard", mask = "4321" }, Json);

        var s = await Summary(c);
        var card = Assert.Single(s.Debts);
        Assert.Equal((true, 0L, false), (card.IsCard, card.BalanceCents, card.BalanceFromBank)); // a CSV card: no balance from a bank yet
        Assert.Null(s.Credit!.PaidOffBy); // nothing owed yet
        Assert.Null(s.Loans);

        // A CSV-only card: you enter the balance too. $5,000 at 18% paying the $150 minimum (Auto) → 47 months (the
        // amortization example).
        Assert.Equal(HttpStatusCode.NoContent, (await Put(c, card, 5_000_00, 1800, 150_00, due: 25, limit: 10_000_00)).StatusCode);
        s = await Summary(c);
        card = s.Debts.Single();
        Assert.Equal((false, 50, 5_000_00L), (card.NeedsDetails, card.UtilizationPercent!.Value, card.StartingBalanceCents));
        Assert.Equal(new DateOnly(2026, 11, 25), card.NextDueDate);
        Assert.Equal((150_00L, (long?)null), (card.PlannedCents, card.MonthlyCents));
        var credit = s.Credit!;
        Assert.Equal((5_000_00L, 10_000_00L, 150_00L), (credit.OwedCents, credit.LimitCents!.Value, credit.MonthlyCents));
        Assert.Equal(new DateOnly(2030, 10, 1), credit.PaidOffBy); // 47 months after November 2026
        Assert.Equal(48, credit.Projection.Count); // today plus every month
        Assert.Equal((new DateOnly(2026, 11, 1), 5_000_00L), (credit.Projection[0].Month, credit.Projection[0].TotalCents));
        Assert.Equal([5_000_00L], credit.Projection[0].ByAccount);
        Assert.Equal(new DateOnly(2030, 10, 1), card.PaidOffBy);

        // An extra you set on top of the minimum (DECISIONS.md 355): $100 more pays it off sooner.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync($"/api/debt/{card.Id}/amount", new DebtAmountRequest(100_00), Json)).StatusCode);
        s = await Summary(c);
        Assert.Equal((250_00L, 100_00L), (s.Debts.Single().PlannedCents, s.Debts.Single().MonthlyCents!.Value));
        Assert.Equal("The $150.00 minimum and the $100.00 extra you set.", s.Debts.Single().AmountWhy);
        Assert.True(s.Credit!.Projection.Count < 48);

        // No extra: just the minimum. Back on Auto, the minimum too (no budget here: nothing is left over).
        await c.PutAsJsonAsync($"/api/debt/{card.Id}/amount", new DebtAmountRequest(0), Json);
        Assert.Equal(150_00, (await Summary(c)).Debts.Single().PlannedCents);
        await c.PutAsJsonAsync($"/api/debt/{card.Id}/amount", new DebtAmountRequest(null), Json);
        card = (await Summary(c)).Debts.Single();
        Assert.Equal((150_00L, (long?)null, "The $150.00 minimum."), (card.PlannedCents, card.MonthlyCents, card.AmountWhy));
    }

    [Fact]
    public async Task A_card_added_by_hand_can_start_with_its_credit_limit()
    {
        // DECISIONS.md 356.
        var (c, _) = await NewUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/accounts", new { name = "Test Checking", type = "Checking", balanceCents = 100_00, creditLimitCents = 1_000_00 }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/accounts", new { name = "Test Store", type = "CreditCard", owedCents = 0, creditLimitCents = 0 }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/accounts", new { name = "Test Store", type = "CreditCard", owedCents = 0, aprBps = 20_000 }, Json)).StatusCode);
        Assert.True((await c.PostAsJsonAsync("/api/accounts", new { name = "Test Store", type = "CreditCard", owedCents = 600_00, creditLimitCents = 3_000_00, aprBps = 2199 }, Json)).IsSuccessStatusCode);

        // DECISIONS.md 358: and its APR.
        var s = await Summary(c);
        Assert.Equal((600_00L, 3_000_00L, 2199), (s.Debts.Single().BalanceCents, s.Debts.Single().CreditLimitCents!.Value, s.Debts.Single().AprBps!.Value));
        Assert.Equal(3_000_00, s.Credit!.LimitCents);
    }

    [Fact]
    public async Task A_loan_gets_its_own_card_and_never_adds_to_the_credit_limit()
    {
        // DECISIONS.md 344.
        var (c, _) = await NewUserAsync();
        var made = await c.PostAsJsonAsync("/api/accounts", new { name = "Test Visa", type = "CreditCard", mask = "4321", owedCents = 1_000_00 }, Json);
        var card = (await Summary(c)).Debts.Single();
        await Put(c, card, 1_000_00, 2400, 40_00, limit: 5_000_00);
        await c.PostAsJsonAsync("/api/debt", new DebtRequest("Car loan", 8_000_00, 649, 250_00, 15, 14_000_00, 10_000_00), Json);

        var s = await Summary(c);
        Assert.Equal(9_000_00, s.OwedCents);
        Assert.Equal((1_000_00L, 5_000_00L), (s.Credit!.OwedCents, s.Credit.LimitCents!.Value));
        Assert.Equal(["Test Visa ••4321"], s.Credit.Series.Select(x => x.Name));
        Assert.Equal((8_000_00L, (long?)null, 250_00L), (s.Loans!.OwedCents, s.Loans.LimitCents, s.Loans.MonthlyCents));
        Assert.Equal(["Car loan"], s.Loans.Series.Select(x => x.Name));
        Assert.Empty(s.Loans.Past); // no transactions to work back from
        Assert.Equal(0, s.Loans.Projection[^1].TotalCents);
        var loan = s.Debts.Single(d => !d.IsCard);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/debt/{loan.Id}/amount", new DebtAmountRequest(-1), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/debt/{loan.Id}")).StatusCode);
        Assert.Null((await Summary(c)).Loans);
    }

    [Fact]
    public async Task Card_details_come_from_the_bank_when_it_shares_them_but_never_overwrite_yours()
    {
        var (c, _) = await NewUserAsync();
        var publicToken = app.Plaid.NewLogin(
            new FakePlaid.Account("acc-visa", "Fake Visa", "1111", "credit", "credit card", Balance: 2_400m, Limit: 6_000m),
            new FakePlaid.Account("acc-mc", "Fake Mastercard", "2222", "credit", "credit card", Balance: 300m, Limit: 1_000m));
        var access = app.Plaid.AccessTokenFor(publicToken);
        var link = (await (await c.PostAsJsonAsync("/api/plaid/exchange", new ExchangeRequest(publicToken), Json)).Content.ReadFromJsonAsync<LinkResultDto>(Json))!;
        await c.PostAsJsonAsync($"/api/plaid/items/{link.ItemId}/accounts",
            new ConfirmAccountsRequest(link.Accounts.Select(a => new AccountMappingRequest(a.PlaidAccountId, "new", null)).ToList()), Json);

        var s = await Summary(c);
        var visa = s.Debts.Single(d => d.Name == "Fake Visa");
        Assert.Equal((2_400_00L, 40, true, true), (visa.BalanceCents, visa.UtilizationPercent!.Value, visa.BalanceFromBank, visa.NeedsDetails));

        app.Plaid.Liabilities[access] = [("acc-visa", 24.99m, 72m, "2026-12-03"), ("acc-mc", 19.99m, 35m, "2026-11-28")];
        var r = (await (await c.PostAsync("/api/debt/from-bank", null)).Content.ReadFromJsonAsync<FromBankResult>(Json))!;
        Assert.Equal((2, (string?)null), (r.Updated, r.Message));
        s = await Summary(c);
        visa = s.Debts.Single(d => d.Name == "Fake Visa");
        Assert.Equal((2499, 72_00L, 3, true, false), (visa.AprBps!.Value, visa.MinimumCents!.Value, visa.DueDay!.Value, visa.FromBank, visa.NeedsDetails));
        Assert.Equal(0, s.NeedsDetailsCount);

        // You correct the minimum; the bank's next answer doesn't overwrite it.
        await Put(c, visa, null, 2499, 80_00, 3);
        app.Plaid.Liabilities[access] = [("acc-visa", 26.99m, 75m, "2027-01-03")];
        await c.PostAsync("/api/debt/from-bank", null);
        visa = (await Summary(c)).Debts.Single(d => d.Name == "Fake Visa");
        Assert.Equal((2499, 80_00L, false), (visa.AprBps!.Value, visa.MinimumCents!.Value, visa.FromBank));
    }

    [Fact]
    public async Task A_bank_that_doesnt_share_card_details_says_so()
    {
        var (c, _) = await NewUserAsync();
        var publicToken = app.Plaid.NewLogin(new FakePlaid.Account("acc-visa", "Fake Visa", "1111", "credit", "credit card", Balance: 500m));
        var link = (await (await c.PostAsJsonAsync("/api/plaid/exchange", new ExchangeRequest(publicToken), Json)).Content.ReadFromJsonAsync<LinkResultDto>(Json))!;
        await c.PostAsJsonAsync($"/api/plaid/items/{link.ItemId}/accounts",
            new ConfirmAccountsRequest([new(link.Accounts.Single().PlaidAccountId, "new", null)]), Json);

        var r = (await (await c.PostAsync("/api/debt/from-bank", null)).Content.ReadFromJsonAsync<FromBankResult>(Json))!;
        Assert.Equal(0, r.Updated);
        Assert.Contains("doesn't share card details", r.Message);
    }

    [Fact]
    public async Task Bad_input_is_rejected()
    {
        var (c, _) = await NewUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/debt", new DebtRequest("X", 100_00, 20_000, 10_00, null, null, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/debt", new DebtRequest("X", null, 1000, 10_00, null, null, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/debt", new DebtRequest("X", 100_00, 1000, 10_00, 32, null, null), Json)).StatusCode);
    }

    [Fact]
    public async Task A_leftover_on_Auto_goes_to_the_highest_APR()
    {
        // DECISIONS.md 344: with no card or savings account, Auto sends it to the highest-APR loan, never more than it owes.
        var (c, household) = await NewUserAsync();
        await c.PostAsJsonAsync("/api/debt", new DebtRequest("Low loan", 3_000_00, 1299, 60_00, null, null, null), Json);
        await c.PostAsJsonAsync("/api/debt", new DebtRequest("High loan", 500_00, 2899, 25_00, null, null, null), Json);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.AppDbContext>();
        var items = await MoneyPlans.SweepAsync(db, household, new DateOnly(2026, 11, 1), 100_00, CancellationToken.None);
        Assert.Equal([("High loan", 100_00L)], items.Select(i => (i.Destination, i.AmountCents)));
        items = await MoneyPlans.SweepAsync(db, household, new DateOnly(2026, 11, 1), 600_00, CancellationToken.None);
        Assert.Equal(600_00, items.Sum(i => i.AmountCents));
        Assert.True(items.Single(i => i.Destination == "High loan").AmountCents <= 500_00 + 12_08); // what it owes, with a month's interest
    }

    [Fact]
    public async Task A_card_that_is_not_bank_linked_follows_its_payments_and_charges_from_the_day_you_type_its_balance()
    {
        var (c, household) = await NewUserAsync(); // Nov 20
        await c.PostAsJsonAsync("/api/accounts", new { name = "Sample Rewards", type = "CreditCard", mask = "4321" }, Json);
        await c.PostAsJsonAsync("/api/accounts", new { name = "Test Checking", type = "Checking", mask = "1111" }, Json);
        var card = (await Summary(c)).Debts.Single();
        await Put(c, card, 5_000_00, 1800, 150_00);
        card = (await Summary(c)).Debts.Single();
        Assert.Equal((5_000_00L, 5_000_00L, new DateOnly(2026, 11, 20)), (card.BalanceCents, card.TypedBalanceCents!.Value, card.TypedOn!.Value));

        Guid cardAccount;
        async Task AddAsync(bool onCard, int day, long cents, Core.Transactions.TransactionKind kind, string merchant, bool transfer = false)
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<Data.AppDbContext>();
            var account = db.Accounts.Single(a => a.HouseholdId == household && (a.Type == Data.AccountType.CreditCard) == onCard).Id;
            db.Transactions.Add(new Data.Transaction
            {
                Id = Guid.NewGuid(), HouseholdId = household, AccountId = account, Date = new DateOnly(2026, 11, day), AmountCents = cents,
                Merchant = merchant, Description = merchant, Kind = kind, IsTransfer = transfer, CreatedUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }
        using (var scope = app.Services.CreateScope())
            cardAccount = scope.ServiceProvider.GetRequiredService<Data.AppDbContext>().Accounts.Single(a => a.HouseholdId == household && a.Type == Data.AccountType.CreditCard).Id;
        Assert.NotEqual(Guid.Empty, cardAccount);

        // Its next upload: what was charged up to the day you typed the balance is already in it; later charges add.
        await AddAsync(true, 19, 99_00, Core.Transactions.TransactionKind.Purchase, "TEST SHOP");
        await AddAsync(true, 20, 12_00, Core.Transactions.TransactionKind.Purchase, "TEST SHOP");
        await AddAsync(true, 21, 40_00, Core.Transactions.TransactionKind.Purchase, "TEST SHOP");
        await AddAsync(true, 22, 10_00, Core.Transactions.TransactionKind.Fee, "LATE FEE");
        await AddAsync(true, 22, -5_00, Core.Transactions.TransactionKind.Refund, "TEST SHOP");
        // A payment leaves checking: it counts right away, before the card's own upload shows it (DECISIONS.md 253).
        await AddAsync(false, 22, 55_00, Core.Transactions.TransactionKind.CardPayment, "SAMPLE REWARDS PAYMENT", transfer: true);
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 23, 19, 0, 0, TimeSpan.Zero));
        Assert.Equal(5_000_00 + 40_00 + 10_00 - 5_00 - 55_00, (await Summary(c)).Debts.Single().BalanceCents);

        // The card's upload then shows the same payment: it isn't taken off twice.
        await AddAsync(true, 21, -55_00, Core.Transactions.TransactionKind.CardPayment, "PAYMENT THANK YOU", transfer: true);
        card = (await Summary(c)).Debts.Single();
        Assert.Equal(4_990_00, card.BalanceCents);

        // Saving the form without changing the number keeps following from the day you typed it.
        await Put(c, card, 4_990_00, 1900, 150_00);
        card = (await Summary(c)).Debts.Single();
        Assert.Equal((4_990_00L, 5_000_00L, new DateOnly(2026, 11, 20)), (card.BalanceCents, card.TypedBalanceCents!.Value, card.TypedOn!.Value));

        // Typing what the card's own app says starts over from today.
        await Put(c, card, 4_900_00, 1900, 150_00);
        card = (await Summary(c)).Debts.Single();
        Assert.Equal((4_900_00L, 4_900_00L, new DateOnly(2026, 11, 23)), (card.BalanceCents, card.TypedBalanceCents!.Value, card.TypedOn!.Value));

        // More → Accounts shows what Debt says it owes, not what its uploads alone add up to (DECISIONS.md 323).
        var listed = (await c.GetFromJsonAsync<List<Accounts.ManagedAccountDto>>("/api/accounts/manage", Json))!.Single(a => a.Id == cardAccount);
        Assert.Equal(-4_900_00, listed.BalanceCents);
        Assert.Equal(-4_900_00, (await c.GetFromJsonAsync<List<Accounts.AccountBalanceDto>>("/api/accounts/balances?type=card", Json))!.Single().BalanceCents);
    }

    [Fact]
    public async Task A_new_card_starts_with_what_it_owes_and_follows_its_charges_from_there()
    {
        var (c, household) = await NewUserAsync(); // Nov 20
        // Only a card owes, and never less than nothing.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/accounts", new { name = "Test Checking", type = "Checking", owedCents = 10_00 }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/accounts", new { name = "Sample Card", type = "CreditCard", owedCents = -1 }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/accounts", new { name = "Sample Card", type = "CreditCard", balanceCents = -10_00 }, Json)).StatusCode);

        var made = await c.PostAsJsonAsync("/api/accounts", new { name = "Sample Card", type = "CreditCard", mask = "4321", owedCents = 1_250_00 }, Json);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        var account = (await made.Content.ReadFromJsonAsync<AccountDto>(Json))!;
        var card = (await Summary(c)).Debts.Single();
        Assert.Equal((1_250_00L, 1_250_00L, 1_250_00L, new DateOnly(2026, 11, 20)),
            (card.BalanceCents, card.StartingBalanceCents, card.TypedBalanceCents!.Value, card.TypedOn!.Value));
        // It's edited on its account's page (DECISIONS.md 326), where it's named too: saving its details keeps the name.
        Assert.Equal(account.Id, card.AccountId);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync($"/api/debt/{card.Id}", new DebtRequest("Other name", 1_250_00, 1999, 40_00, 5, null, null), Json)).StatusCode);
        card = (await Summary(c)).Debts.Single();
        Assert.Equal(("Sample Card", 1999, 40_00L), (card.Name, card.AprBps!.Value, card.MinimumCents!.Value));

        // An upload's older charges are already in what it owes; a later one adds.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Data.AppDbContext>();
            foreach (var (day, cents) in new[] { (12, 80_00L), (21, 30_00L) })
                db.Transactions.Add(new Data.Transaction
                {
                    Id = Guid.NewGuid(), HouseholdId = household, AccountId = account.Id, Date = new DateOnly(2026, 11, day), AmountCents = cents,
                    Merchant = "TEST SHOP", Description = "TEST SHOP", Kind = Core.Transactions.TransactionKind.Purchase, CreatedUtc = DateTime.UtcNow,
                });
            await db.SaveChangesAsync();
        }
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 22, 19, 0, 0, TimeSpan.Zero));
        Assert.Equal(1_280_00, (await Summary(c)).Debts.Single().BalanceCents);
        var listed = (await c.GetFromJsonAsync<List<Accounts.ManagedAccountDto>>("/api/accounts/manage", Json))!.Single(a => a.Id == account.Id);
        Assert.Equal(-1_280_00, listed.BalanceCents);
    }

    [Fact]
    public void A_card_line_short_of_the_plan_keeps_every_minimum_and_trims_the_extra()
    {
        // Auto gives the $575 left over to the highest-APR card, but the month's card line (cards and loan) holds $900, not
        // $1,000 (the savings line was raised to what's already been sent): the Visa's extra gives way, never a minimum.
        var visa = new MoneyAccount(Guid.NewGuid(), "Visa", MoneyKind.Card, 3_000_00, AprBps: 2499, MinimumCents: 100_00);
        var master = new MoneyAccount(Guid.NewGuid(), "Mastercard", MoneyKind.Card, 1_000_00, AprBps: 1999, MinimumCents: 40_00);
        var loan = new MoneyAccount(Guid.NewGuid(), "Car loan", MoneyKind.Loan, 8_000_00, AprBps: 649, MinimumCents: 285_00);
        var rainy = new MoneyAccount(Guid.NewGuid(), "Rainy day", MoneyKind.Savings, 0);
        var parts = MoneyPlans.ForLines(new MoneyPlan(new DateOnly(2026, 11, 1), [visa, master, loan, rainy], true), 900_00, 100_00);

        Assert.Equal((575_00L, 40_00L, 285_00L, 100_00L), (parts[visa.Id], parts[master.Id], parts[loan.Id], parts[rainy.Id]));
        // The plan gave savings nothing (the cards come first), so its $100 is the line's, not money left over.
        var fitted = MoneyPlans.Fitted(new MoneyPlan(new DateOnly(2026, 11, 1), [visa, master, loan, rainy], true), 900_00, 100_00);
        Assert.Equal("$100.00: what your budget's savings line holds this month.", fitted.Accounts.Single(x => x.Id == rainy.Id).Why);

        // A line short of even the minimums shares them in proportion.
        var tight = MoneyPlans.ForLines(new MoneyPlan(new DateOnly(2026, 11, 1), [visa, master, loan, rainy], true), 212_50, 0);
        Assert.Equal((50_00L, 20_00L, 142_50L), (tight[visa.Id], tight[master.Id], tight[loan.Id]));
    }
}
