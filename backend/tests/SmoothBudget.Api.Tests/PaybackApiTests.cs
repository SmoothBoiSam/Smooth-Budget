using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Budget;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Transactions;
using SmoothBudget.Core.Budgeting;
using SmoothBudget.Core.Transactions;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Payback (DECISIONS.md 397): a card purchase is left on the card unless you turn Payback on for it. Left there, it's
/// tracked in its category but not counted; charges from before the switch still count; a bill on a card always counts.
/// </summary>
public class PaybackApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static async Task<BudgetSummaryDto> SummaryAsync(HttpClient c) => (await c.GetFromJsonAsync<BudgetSummaryDto>("/api/budget/summary", Json))!;

    private static BudgetCategoryLineDto Line(BudgetSummaryDto s, string name) => s.Groups.SelectMany(g => g.Categories).Single(l => l.Name == name);

    [Fact]
    public async Task A_card_charge_counts_only_with_Payback_on()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 6, 19, 0, 0, TimeSpan.Zero)); // the switch day, in a month that runs Nov 7 to Dec 6
        var c = app.CreateClient();
        var me = await (await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json))
            .Content.ReadFromJsonAsync<MeResponse>(Json);
        var household = me!.HouseholdId;
        Assert.True((await c.PostAsJsonAsync("/api/budget/categories", new CategoryRequest("Groceries", CategoryType.Variable, 400_00), Json)).IsSuccessStatusCode);
        Assert.True((await c.PostAsJsonAsync("/api/budget/categories", new CategoryRequest("Phone", CategoryType.FixedBill, 50_00), Json)).IsSuccessStatusCode);
        var before = await SummaryAsync(c);
        var groceries = Line(before, "Groceries").Id;
        var phone = Line(before, "Phone").Id;

        var cardId = Guid.NewGuid();
        var newCharge = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Accounts.Add(new Account
            {
                Id = cardId, HouseholdId = household, Name = "Test Card", Mask = "4444", Type = AccountType.CreditCard,
                Source = DataSource.Csv, CreatedUtc = DateTime.UtcNow,
            });
            Transaction Charge(Guid id, int day, long cents, Guid category) => new()
            {
                Id = id, HouseholdId = household, AccountId = cardId, CategoryId = category, Date = new DateOnly(2026, 12, day), AmountCents = cents,
                Merchant = "TEST SHOP", Description = "TEST", Kind = TransactionKind.Purchase, Source = DataSource.Csv, CreatedUtc = DateTime.UtcNow,
            };
            db.Transactions.AddRange(
                Charge(newCharge, 6, 80_00, groceries), // from the switch on: left on the card
                Charge(Guid.NewGuid(), 3, 30_00, groceries), // before it: still Payback
                Charge(Guid.NewGuid(), 6, 50_00, phone)); // a bill: always paid
            await db.SaveChangesAsync();
        }

        var off = await SummaryAsync(c);
        Assert.Equal((30_00L, 80_00L), (Line(off, "Groceries").SpentCents, Line(off, "Groceries").CardKeptCents));
        Assert.Equal(50_00, Line(off, "Phone").SpentCents);
        Assert.Equal(before.LeftToSpendCents - 30_00, off.LeftToSpendCents);
        var listed = (await c.GetFromJsonAsync<TransactionListDto>("/api/transactions", Json))!.Items.Single(t => t.Id == newCharge);
        Assert.Equal((true, false), (listed.OnCard, listed.Payback));

        // Payback on: it counts against the category and Left to Spend.
        var on = await c.PatchAsJsonAsync($"/api/transactions/{newCharge}", new UpdateTransactionRequest(groceries, false, null, Payback: true), Json);
        Assert.True(on.IsSuccessStatusCode, await on.Content.ReadAsStringAsync());
        Assert.True((await on.Content.ReadFromJsonAsync<UpdateTransactionResult>(Json))!.Transaction.Payback);
        var counted = await SummaryAsync(c);
        Assert.Equal((110_00L, 0L), (Line(counted, "Groceries").SpentCents, Line(counted, "Groceries").CardKeptCents));
        Assert.Equal(off.LeftToSpendCents - 80_00, counted.LeftToSpendCents);

        // Filing it again without saying leaves Payback as it was; off puts it back on the card.
        await c.PatchAsJsonAsync($"/api/transactions/{newCharge}", new UpdateTransactionRequest(groceries, false, null), Json);
        Assert.Equal(110_00, Line(await SummaryAsync(c), "Groceries").SpentCents);
        await c.PatchAsJsonAsync($"/api/transactions/{newCharge}", new UpdateTransactionRequest(groceries, false, null, Payback: false), Json);
        Assert.Equal(off.LeftToSpendCents, (await SummaryAsync(c)).LeftToSpendCents);

        // A refund on the card always counts (DECISIONS.md 417): it comes off the category with Payback off or never set.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Transactions.AddRange(
                new Transaction
                {
                    Id = Guid.NewGuid(), HouseholdId = household, AccountId = cardId, CategoryId = groceries, Date = new DateOnly(2026, 12, 6), AmountCents = -12_00,
                    Merchant = "TEST SHOP", Description = "TEST", Kind = TransactionKind.Refund, Source = DataSource.Csv, CreatedUtc = DateTime.UtcNow,
                },
                new Transaction
                {
                    Id = Guid.NewGuid(), HouseholdId = household, AccountId = cardId, CategoryId = groceries, Date = new DateOnly(2026, 12, 6), AmountCents = -8_00,
                    Merchant = "TEST SHOP", Description = "TEST", Kind = TransactionKind.Refund, Payback = false, Source = DataSource.Csv, CreatedUtc = DateTime.UtcNow,
                });
            await db.SaveChangesAsync();
        }
        var refunded = await SummaryAsync(c);
        Assert.Equal((10_00L, 80_00L), (Line(refunded, "Groceries").SpentCents, Line(refunded, "Groceries").CardKeptCents));
        Assert.Equal(off.LeftToSpendCents + 20_00, refunded.LeftToSpendCents);
    }
}
