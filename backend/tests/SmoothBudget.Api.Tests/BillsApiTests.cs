using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Bills;
using SmoothBudget.Api.Budget;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Import;
using SmoothBudget.Api.Seeding;
using SmoothBudget.Api.Transactions;
using SmoothBudget.Core.Transactions;

namespace SmoothBudget.Api.Tests;

/// <summary>Milestone 6: bills and subscriptions are found, a price change is flagged, and the budget uses current prices. All data invented.</summary>
public class BillsApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private const string ChaseCard = "Transaction Date,Post Date,Description,Category,Type,Amount,Memo";
    private const string ChaseChecking = "Details,Posting Date,Description,Amount,Type,Balance,Check or Slip #";

    private async Task<HttpClient> NewUserAsync()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 6, 19, 0, 0, TimeSpan.Zero));
        var client = app.CreateClient();
        var reg = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"));
        var household = (await reg.Content.ReadFromJsonAsync<MeResponse>(Json))!.HouseholdId;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Categories.AddRange(DemoSeeder.DefaultCategories(household));
        await db.SaveChangesAsync();
        return client;
    }

    private static async Task<Guid> AccountAsync(HttpClient c, string type, string mask) =>
        (await (await c.PostAsJsonAsync("/api/accounts", new { name = $"Test {type}", type, mask }, Json)).Content.ReadFromJsonAsync<AccountDto>(Json))!.Id;

    private static async Task ImportAsync(HttpClient c, Guid account, string header, IEnumerable<string> rows)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(header + "\n" + string.Join("\n", rows), Encoding.UTF8, "text/csv"), "file", "x.csv");
        form.Add(new StringContent(account.ToString()), "accountId");
        var res = await c.PostAsync("/api/import/csv", form);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
    }

    private static Task<RecurringSummaryDto?> Bills(HttpClient c) => c.GetFromJsonAsync<RecurringSummaryDto>("/api/recurring", Json);

    /// <summary>StreamCo at $15.49 from May to September, $17.99 in October (labeled "Entertainment" by the bank); a varying electric bill; weekly groceries.</summary>
    private async Task<HttpClient> HistoryAsync()
    {
        var c = await NewUserAsync();
        var card = await AccountAsync(c, "CreditCard", "4321");
        var checking = await AccountAsync(c, "Checking", "1111");
        var stream = new[] { 5, 6, 7, 8, 9 }.Select(m => $"{m:00}/03/2026,{m:00}/04/2026,STREAMCO.COM,Entertainment,Sale,-15.49,")
            .Append("10/03/2026,10/04/2026,STREAMCO.COM,Entertainment,Sale,-17.99,");
        var groceries = Enumerable.Range(0, 20).Select(i => new DateOnly(2026, 6, 2).AddDays(i * 7))
            .Select((d, i) => $"{d:MM/dd/yyyy},{d:MM/dd/yyyy},CORNER GROCERY #12,Groceries,Sale,-{40 + i * 3 % 50}.{i:00},");
        await ImportAsync(c, card, ChaseCard, stream.Concat(groceries));
        long[] electric = [92_10, 81_44, 104_90, 131_02, 118_75, 88_60];
        await ImportAsync(c, checking, ChaseChecking, electric.Select((a, i) =>
            $"DEBIT,{5 + i:00}/12/2026,\"CITY ELECTRIC 5550001 WEB PMT\",-{a / 100}.{a % 100:00},ACH_DEBIT,1000.00,,"));
        return c;
    }

    /// <summary>
    /// An app store billing $2.99 all year and $10.99 until June, then $11.99 from July (DECISIONS.md 181), filed as
    /// spending, so the app asks about them (in a bill line, the old price would already be part of its bill, 407).
    /// </summary>
    private async Task<HttpClient> AppStoreAsync()
    {
        var c = await NewUserAsync();
        var card = await AccountAsync(c, "CreditCard", "4321");
        string Row(int m, int day, string amount) => $"{m:00}/{day:00}/2026,{m:00}/{day:00}/2026,APPLE.COM/BILL,Shopping,Sale,-{amount},";
        await ImportAsync(c, card, ChaseCard, Enumerable.Range(1, 10).Select(m => Row(m, 14, "2.99"))
            .Concat(Enumerable.Range(1, 6).Select(m => Row(m, 20, "10.99")))
            .Concat(Enumerable.Range(7, 4).Select(m => Row(m, 20, "11.99"))));
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var me = (await c.GetFromJsonAsync<MeResponse>("/api/auth/me", Json))!.HouseholdId;
        var shopping = await db.Categories.Where(x => x.HouseholdId == me && x.Type == SmoothBudget.Core.Budgeting.CategoryType.Variable).OrderBy(x => x.Name).Select(x => x.Id).FirstAsync();
        await db.Transactions.Where(t => t.HouseholdId == me).ExecuteUpdateAsync(u => u.SetProperty(t => t.CategoryId, shopping).SetProperty(t => t.CategorySource, CategorySource.User));
        return c;
    }

    [Fact]
    public async Task A_bill_whose_price_changed_can_be_merged_into_one()
    {
        var c = await AppStoreAsync();
        var s = (await Bills(c))!;
        var older = s.Items.Single(i => i.AmountCents == 10_99);
        var newer = s.Items.Single(i => i.AmountCents == 11_99);
        // Asked once, on the new price; the old one doesn't also ask whether it stopped.
        Assert.Equal((older.Key, 10_99L, new DateOnly(2026, 6, 20)), (newer.SameAs!.Key, newer.SameAs.AmountCents, newer.SameAs.LastDate));
        Assert.Equal(("possiblyCanceled", newer.Key), (older.Status, older.ReplacedBy));
        Assert.Null(s.Items.Single(i => i.AmountCents == 2_99).SameAs);

        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(older.Key, MergeInto: newer.Key), Json)).StatusCode);
        var after = (await Bills(c))!;
        Assert.Equal(2, after.Items.Count);
        var merged = after.Items.Single(i => i.Key == newer.Key);
        Assert.Equal((11_99L, 10_99L, new DateOnly(2026, 7, 20), 10, "active"),
            (merged.AmountCents, merged.PreviousAmountCents!.Value, merged.PriceChangedOn!.Value, merged.Occurrences, merged.Status));
        Assert.Equal(10, merged.Charges.Count);
        Assert.Null(merged.SameAs);
    }

    [Fact]
    public async Task Any_two_bills_can_be_joined_split_apart_again_or_turned_into_spending()
    {
        // DECISIONS.md 197. Joining two bills the app never suggested (here the $2.99 one into the $11.99 one): the latest
        // charges don't share a price, so it's planned at the median of its last 6 charges, the latest 3 counting double
        // (DECISIONS.md 402), and isn't a price change.
        var c = await AppStoreAsync();
        var s = (await Bills(c))!;
        var small = s.Items.Single(i => i.AmountCents == 2_99);
        var newer = s.Items.Single(i => i.AmountCents == 11_99);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(small.Key, MergeInto: newer.Key), Json)).StatusCode);
        var joined = (await Bills(c))!.Items.Single(i => i.Key == newer.Key);
        Assert.Equal((1, true, "active", 11_99L, (long?)null), (joined.MergedCount, joined.Varies, joined.Status, joined.AmountCents, joined.PreviousAmountCents));
        Assert.Equal(14, joined.Charges.Count);

        // Split apart: both are bills of their own again, and the app doesn't suggest joining them again.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(newer.Key, Split: true), Json)).StatusCode);
        var split = (await Bills(c))!;
        Assert.Equal(3, split.Items.Count);
        Assert.Equal((0, false, 11_99L), (split.Items.Single(i => i.Key == newer.Key).MergedCount, split.Items.Single(i => i.Key == newer.Key).Varies,
            split.Items.Single(i => i.Key == newer.Key).AmountCents));

        // Not a bill: its charges go to the spending category you pick, and it leaves the bills.
        Guid shopping, rent;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var me = (await c.GetFromJsonAsync<MeResponse>("/api/auth/me", Json))!.HouseholdId;
            shopping = await db.Categories.Where(x => x.HouseholdId == me && x.Type == SmoothBudget.Core.Budgeting.CategoryType.Variable).Select(x => x.Id).FirstAsync();
            rent = await db.Categories.Where(x => x.HouseholdId == me && x.Type == SmoothBudget.Core.Budgeting.CategoryType.FixedBill).Select(x => x.Id).FirstAsync();
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/recurring/not-a-bill", new NotABillRequest(small.Key, rent), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/recurring/not-a-bill", new NotABillRequest(small.Key, shopping), Json)).StatusCode);
        var after = (await Bills(c))!;
        Assert.DoesNotContain(after.Items, i => i.Key == small.Key);
        Assert.Contains(after.Dismissed, i => i.Key == small.Key && i.CategoryId == shopping);
    }

    [Fact]
    public async Task Keep_looking_finds_a_bill_at_its_new_price()
    {
        // DECISIONS.md 200. A plan whose price went up, with tax making each new charge a few cents different, so it never
        // shows up as a bill of its own and the old one looks stopped.
        var c = await NewUserAsync();
        var card = await AccountAsync(c, "CreditCard", "4321");
        // The store bills another subscription too, so it's tracked per price.
        string Row(int m, string amount, int day = 11) => $"{m:00}/{day:00}/2026,{m:00}/{day:00}/2026,APPLE.COM/BILL,Shopping,Sale,-{amount},";
        await ImportAsync(c, card, ChaseCard, Enumerable.Range(1, 6).Select(m => Row(m, "25.95"))
            .Concat([Row(7, "28.31"), Row(8, "28.37"), Row(9, "28.33"), Row(10, "28.35")])
            .Concat(Enumerable.Range(1, 10).Select(m => Row(m, "2.99", 14))));
        var plan = (await Bills(c))!.Items.Single(i => i.AmountCents == 25_95);
        Assert.Equal(("possiblyCanceled", (DateOnly?)null), (plan.Status, plan.LookingSince));

        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(plan.Key, KeepLooking: true), Json)).StatusCode);
        var found = (await Bills(c))!.Items.Single(i => i.Key == plan.Key);
        Assert.Equal(("priceUp", 28_35L, 25_95L, 4, 10), (found.Status, found.AmountCents, found.PreviousAmountCents!.Value, found.Found, found.Charges.Count));
        Assert.NotNull(found.LookingSince);

        // Stop looking: it's back to the old charges, which look stopped.
        await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(plan.Key, KeepLooking: false), Json);
        Assert.Equal("possiblyCanceled", (await Bills(c))!.Items.Single(i => i.Key == plan.Key).Status);
        Assert.Equal(2, (await Bills(c))!.Items.Count); // the 2.99 one was never touched
    }

    [Fact]
    public async Task Saying_two_bills_are_different_stops_the_question()
    {
        var c = await AppStoreAsync();
        var s = (await Bills(c))!;
        var older = s.Items.Single(i => i.AmountCents == 10_99);
        var newer = s.Items.Single(i => i.AmountCents == 11_99);

        await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(older.Key, NotSameAs: newer.Key), Json);
        var after = (await Bills(c))!;
        Assert.Equal(3, after.Items.Count);
        Assert.All(after.Items, i => Assert.Null(i.SameAs));
        Assert.Null(after.Items.Single(i => i.Key == older.Key).ReplacedBy); // now it asks whether it stopped, as usual
    }

    [Fact]
    public async Task Recurring_items_are_found_and_the_price_change_is_flagged()
    {
        var c = await HistoryAsync();
        var s = (await Bills(c))!;

        Assert.Equal(["City Electric", "Streamco"], s.Items.Select(i => i.Name).Order()); // groceries aren't a bill
        var stream = s.Items.Single(i => i.Name == "Streamco");
        Assert.Equal(("Subscription", "Monthly", "priceUp", 17_99L, 15_49L), (stream.Kind, stream.Frequency, stream.Status, stream.AmountCents, stream.PreviousAmountCents!.Value));
        Assert.Equal((new DateOnly(2026, 11, 3), "Entertainment", false), (stream.NextExpected, stream.CategoryName, stream.InBillCategory));
        // Each charge, newest first, so you can see when the price changed (DECISIONS.md 167).
        Assert.Equal(6, stream.Charges.Count);
        Assert.Equal((new DateOnly(2026, 10, 3), 17_99L), (stream.Charges[0].Date, stream.Charges[0].AmountCents));
        Assert.Equal((new DateOnly(2026, 5, 3), 15_49L), (stream.Charges[^1].Date, stream.Charges[^1].AmountCents));
        var electric = s.Items.Single(i => i.Name == "City Electric");
        Assert.Equal(("Bill", "active", 88_60L), (electric.Kind, electric.Status, electric.AmountCents));

        Assert.Equal((17_99L + 88_60L, (17_99L + 88_60L) * 12), (s.MonthlyCents, s.AnnualCents));
        Assert.Equal(1, s.AlertCount);

        // "Got it" clears the flag until the price changes again.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(stream.Key, AcknowledgePrice: true), Json)).StatusCode);
        Assert.Equal("active", (await Bills(c))!.Items.Single(i => i.Key == stream.Key).Status);
    }

    [Fact]
    public async Task A_streaming_charge_labeled_entertainment_becomes_its_own_bill_and_the_budget_uses_the_new_price()
    {
        var c = await HistoryAsync();
        var stream = (await Bills(c))!.Items.Single(i => i.Name == "Streamco");

        var res = await c.PostAsJsonAsync("/api/recurring/track-as-bill", new TrackAsBillRequest(stream.Key), Json);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());

        var after = (await Bills(c))!.Items.Single(i => i.Key == stream.Key);
        Assert.Equal(("Streamco", true, true), (after.CategoryName, after.InBillCategory, after.Confirmed));
        var txns = (await c.GetFromJsonAsync<TransactionListDto>("/api/transactions?from=2026-01-01&to=2026-12-31", Json))!.Items;
        Assert.All(txns.Where(t => t.Merchant == "STREAMCO.COM"), t => Assert.Equal(("Streamco", "User"), (t.CategoryName, t.CategorySource)));

        // A new charge follows the merchant rule onto the same line.
        var card = (await c.GetFromJsonAsync<List<AccountDto>>("/api/accounts", Json))!.Single(a => a.Mask == "4321").Id;
        await ImportAsync(c, card, ChaseCard, ["11/03/2026,11/04/2026,STREAMCO.COM,Entertainment,Sale,-17.99,"]);
        txns = (await c.GetFromJsonAsync<TransactionListDto>("/api/transactions?from=2026-01-01&to=2026-12-31", Json))!.Items;
        Assert.Equal("Streamco", txns.Single(t => t.Date == new DateOnly(2026, 11, 3)).CategoryName);

        // The generator proposes the bill at its current price, not the old median.
        var g = (await c.GetFromJsonAsync<GeneratorDto>("/api/budget/generator", Json))!;
        var line = g.Categories.Single(x => x.Name == "Streamco");
        Assert.Equal(17_99, line.ProposedCents);
        Assert.StartsWith("Current price: Streamco $17.99 a month", line.Explanation);
    }

    [Fact]
    public async Task You_can_rename_set_a_due_day_dismiss_or_say_you_canceled()
    {
        var c = await HistoryAsync();
        var electric = (await Bills(c))!.Items.Single(i => i.Name == "City Electric");

        await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(electric.Key, Name: "Electricity", DueDay: 20, Kind: RecurringKind.Bill), Json);
        var e = (await Bills(c))!.Items.Single(i => i.Key == electric.Key);
        Assert.Equal(("Electricity", "City Electric", 20, new DateOnly(2026, 10, 20)), (e.Name, e.DetectedName, e.DueDay!.Value, e.NextExpected));

        var stream = (await Bills(c))!.Items.Single(i => i.Name == "Streamco");
        await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(stream.Key, Canceled: true), Json);
        var s = (await Bills(c))!;
        Assert.Equal("canceled", s.Items.Single(i => i.Key == stream.Key).Status);
        Assert.Equal(e.MonthlyCents, s.MonthlyCents); // canceled doesn't count

        await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(electric.Key, Dismissed: true), Json);
        s = (await Bills(c))!;
        Assert.DoesNotContain(s.Items, i => i.Key == electric.Key);
        Assert.Equal("Electricity", Assert.Single(s.Dismissed).Name);
        Assert.Equal(0, s.MonthlyCents);

        Assert.Equal(HttpStatusCode.NotFound, (await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest("NOPE"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(electric.Key, DueDay: 40), Json)).StatusCode);
    }

    [Fact]
    public async Task Home_shows_the_next_bills_due()
    {
        var c = await HistoryAsync();
        var home = (await c.GetFromJsonAsync<HomeSummaryDto>("/api/home/summary", Json))!;
        // Today is Nov 6: City Electric was due Nov 12 (monthly from Oct 12); Streamco Nov 3 has passed.
        Assert.Equal([("City Electric", new DateOnly(2026, 11, 12))], home.UpcomingBills!.Select(b => (b.Name, b.Date)));
    }

    [Fact]
    public async Task A_phone_hears_about_a_bill_due_tomorrow_once_and_never_at_night()
    {
        var c = await HistoryAsync();
        var household = (await c.GetFromJsonAsync<MeResponse>("/api/auth/me", Json))!.HouseholdId;
        var endpoint = $"https://fcm.googleapis.com/fcm/send/test-{Guid.NewGuid():N}";
        var status = await c.GetFromJsonAsync<SmoothBudget.Api.Notifications.PushStatusDto>("/api/push", Json);
        Assert.True(status!.Enabled);

        // Only a browser's own push service is accepted: the server posts to this address.
        foreach (var bad in new[] { "https://evil.example/push", "http://fcm.googleapis.com/x", "https://fcm.googleapis.com.evil.example/x" })
            Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/push/subscribe", new { endpoint = bad, keys = new { p256dh = "k", auth = "a" } }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/push/subscribe", new { endpoint, keys = new { p256dh = "k", auth = "a" } }, Json)).StatusCode);

        async Task<List<SmoothBudget.Api.Notifications.PushMessage>> CheckAt(DateTimeOffset utc)
        {
            app.Clock.SetUtcNow(utc);
            var before = app.Push.Sent.Count(s => s.Endpoint == endpoint);
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Notifications.NotificationService>().CheckAsync(household);
            return app.Push.Sent.Where(s => s.Endpoint == endpoint).Skip(before).Select(s => s.Message).ToList();
        }

        // City Electric is paid on the 12th. At 10 p.m. Denver time on the 11th: no reminders, though alerts about what just
        // happened may come (DECISIONS.md 291). The next morning would be too late, so the check at 10 a.m. on the 11th is the
        // one that tells you, and it says so only once.
        Assert.DoesNotContain(await CheckAt(new DateTimeOffset(2026, 11, 12, 5, 0, 0, TimeSpan.Zero)),
            m => SmoothBudget.Api.Notifications.NotificationService.Scheduled.Contains(m.Tag));
        var morning = await CheckAt(new DateTimeOffset(2026, 11, 11, 17, 0, 0, TimeSpan.Zero));
        var bill = Assert.Single(morning, m => m.Tag == "bills");
        Assert.Equal("Bill due tomorrow", bill.Title);
        Assert.StartsWith("City Electric $", bill.Body);
        Assert.DoesNotContain(await CheckAt(new DateTimeOffset(2026, 11, 11, 20, 0, 0, TimeSpan.Zero)), m => m.Tag == "bills");

        // A phone that was wiped stops being sent to.
        app.Push.Gone[endpoint] = true;
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync("/api/push/test", null)).StatusCode);
        using (var scope = app.Services.CreateScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().PushDevices.AnyAsync(d => d.Endpoint == endpoint));
    }

    [Fact]
    public async Task A_category_that_is_maxed_buzzes_once_even_at_night()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 11, 17, 0, 0, TimeSpan.Zero));
        var c = await NewUserAsync();
        var household = (await c.GetFromJsonAsync<MeResponse>("/api/auth/me", Json))!.HouseholdId;
        var card = await AccountAsync(c, "CreditCard", "4321");
        await ImportAsync(c, card, ChaseCard, ["11/11/2026,11/11/2026,CORNER TREATS,Food & Drink,Sale,-60.00,"]);
        var endpoint = $"https://fcm.googleapis.com/fcm/send/test-{Guid.NewGuid():N}";
        await c.PostAsJsonAsync("/api/push/subscribe", new { endpoint, keys = new { p256dh = "k", auth = "a" } }, Json);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var treats = new Category { Id = Guid.NewGuid(), HouseholdId = household, Name = "Treats", Type = SmoothBudget.Core.Budgeting.CategoryType.Variable, MonthlyLimitCents = 60_00, LimitSetByUser = true, SortOrder = 99 };
            db.Categories.Add(treats);
            var t = await db.Transactions.SingleAsync(x => x.HouseholdId == household && x.AmountCents == 60_00);
            (t.CategoryId, t.NeedsReview) = (treats.Id, false);
            await db.SaveChangesAsync();
        }
        async Task<List<SmoothBudget.Api.Notifications.PushMessage>> CheckAt(DateTimeOffset utc)
        {
            app.Clock.SetUtcNow(utc);
            var before = app.Push.Sent.Count(s => s.Endpoint == endpoint);
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Notifications.NotificationService>().CheckAsync(household);
            return app.Push.Sent.Where(s => s.Endpoint == endpoint).Skip(before).Select(s => s.Message).ToList();
        }

        // $60 of $60 spent: $0 left is Maxed (DECISIONS.md 280), and an alert like that comes at 11 p.m. too (291).
        var maxed = Assert.Single(await CheckAt(new DateTimeOffset(2026, 11, 12, 6, 0, 0, TimeSpan.Zero)), m => m.Tag == "over");
        Assert.Equal(("Category maxed", "Treats is maxed: its $60.00 is all spent this month."), (maxed.Title, maxed.Body));
        Assert.DoesNotContain(await CheckAt(new DateTimeOffset(2026, 11, 12, 17, 0, 0, TimeSpan.Zero)), m => m.Tag == "over");
    }

    [Fact]
    public async Task An_account_kept_up_from_files_asks_for_a_newer_one_after_two_weeks()
    {
        // DECISIONS.md 350.
        var c = await NewUserAsync();
        var household = (await c.GetFromJsonAsync<MeResponse>("/api/auth/me", Json))!.HouseholdId;
        var card = await AccountAsync(c, "CreditCard", "4321");
        await ImportAsync(c, card, ChaseCard, ["11/05/2026,11/05/2026,CORNER TREATS,Food & Drink,Sale,-6.00,"]);
        var endpoint = $"https://fcm.googleapis.com/fcm/send/test-{Guid.NewGuid():N}";
        await c.PostAsJsonAsync("/api/push/subscribe", new { endpoint, keys = new { p256dh = "k", auth = "a" } }, Json);
        async Task<List<SmoothBudget.Api.Notifications.PushMessage>> CheckAt(DateTimeOffset utc)
        {
            app.Clock.SetUtcNow(utc);
            var before = app.Push.Sent.Count(s => s.Endpoint == endpoint);
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Notifications.NotificationService>().CheckAsync(household);
            return app.Push.Sent.Where(s => s.Endpoint == endpoint).Skip(before).Select(s => s.Message).ToList();
        }
        async Task<string?> Attention() =>
            (await c.GetFromJsonAsync<List<SmoothBudget.Api.Accounts.ManagedAccountDto>>("/api/accounts/manage", Json))!.Single(a => a.Id == card).Attention;

        // Twelve days on (the file came in on the 6th), nothing yet.
        Assert.DoesNotContain(await CheckAt(new DateTimeOffset(2026, 11, 18, 17, 0, 0, TimeSpan.Zero)), m => m.Tag == "csv");
        Assert.DoesNotContain("last file", await Attention() ?? ""); // (a card with no balance yet says that instead)
        // Two weeks on: once that week, opening the account, which says it too.
        var ask = Assert.Single(await CheckAt(new DateTimeOffset(2026, 11, 25, 17, 0, 0, TimeSpan.Zero)), m => m.Tag == "csv");
        Assert.Equal(($"#/more/accounts/{card}", "Its last file was added Nov 6. Add a newer one so its balance and purchases stay current."), (ask.Url, ask.Body));
        Assert.Equal("Its last file was added Nov 6: add a newer one to keep it current.", await Attention());
        Assert.DoesNotContain(await CheckAt(new DateTimeOffset(2026, 11, 26, 17, 0, 0, TimeSpan.Zero)), m => m.Tag == "csv");
        // A newer file and it stops.
        await ImportAsync(c, card, ChaseCard, ["11/25/2026,11/25/2026,CORNER TREATS,Food & Drink,Sale,-7.00,"]);
        Assert.DoesNotContain(await CheckAt(new DateTimeOffset(2026, 12, 3, 17, 0, 0, TimeSpan.Zero)), m => m.Tag == "csv");
        Assert.DoesNotContain("last file", await Attention() ?? ""); // (a card with no balance yet says that instead)
    }

    [Fact]
    public async Task Each_kind_of_notification_has_its_own_switch_and_a_bank_that_needs_you_says_so()
    {
        var c = await HistoryAsync();
        var household = (await c.GetFromJsonAsync<MeResponse>("/api/auth/me", Json))!.HouseholdId;
        var endpoint = $"https://fcm.googleapis.com/fcm/send/test-{Guid.NewGuid():N}";
        await c.PostAsJsonAsync("/api/push/subscribe", new { endpoint, keys = new { p256dh = "k", auth = "a" } }, Json);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.PlaidItems.Add(new PlaidItem
            {
                Id = Guid.NewGuid(), HouseholdId = household, PlaidItemId = $"item-{Guid.NewGuid():N}", AccessTokenEncrypted = "not-a-real-token",
                InstitutionName = "Fake Bank", Status = PlaidItemStatus.LoginRequired, CreatedUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }
        async Task<List<SmoothBudget.Api.Notifications.PushMessage>> CheckAt(DateTimeOffset utc)
        {
            app.Clock.SetUtcNow(utc);
            var before = app.Push.Sent.Count(s => s.Endpoint == endpoint);
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Notifications.NotificationService>().CheckAsync(household);
            return app.Push.Sent.Where(s => s.Endpoint == endpoint).Skip(before).Select(s => s.Message).ToList();
        }

        // Every kind starts on.
        var types = (await c.GetFromJsonAsync<List<SmoothBudget.Api.Notifications.NotificationTypeDto>>("/api/push/types", Json))!;
        Assert.Equal(["payday", "bills", "over", "low", "cash", "price", "partner", "bank", "csv", "review", "pets", "events", "tail", "planelate", "ron", "van", "friendlanded", "commute", "todos"], types.Select(t => t.Id));
        Assert.All(types, t => Assert.True(t.On));

        // Bills turned off: the morning before City Electric is due says nothing about it, but the bank still gets through.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/push/types/bills", new SmoothBudget.Api.Notifications.NotificationTypeRequest(false), Json)).StatusCode);
        Assert.False((await c.GetFromJsonAsync<List<SmoothBudget.Api.Notifications.NotificationTypeDto>>("/api/push/types", Json))!.Single(t => t.Id == "bills").On);
        var morning = await CheckAt(new DateTimeOffset(2026, 11, 11, 17, 0, 0, TimeSpan.Zero));
        Assert.DoesNotContain(morning, m => m.Tag == "bills");
        var bank = Assert.Single(morning, m => m.Tag == "bank");
        Assert.Equal("Fake Bank needs you", bank.Title);
        // Once a week while it's broken, not every half hour.
        Assert.DoesNotContain(await CheckAt(new DateTimeOffset(2026, 11, 11, 18, 0, 0, TimeSpan.Zero)), m => m.Tag == "bank");

        // Back on: what's still true (the bill is still due tomorrow) arrives.
        await c.PutAsJsonAsync("/api/push/types/bills", new SmoothBudget.Api.Notifications.NotificationTypeRequest(true), Json);
        Assert.Contains(await CheckAt(new DateTimeOffset(2026, 11, 11, 19, 0, 0, TimeSpan.Zero)), m => m.Tag == "bills");
        Assert.Equal(HttpStatusCode.NotFound, (await c.PutAsJsonAsync("/api/push/types/nope", new SmoothBudget.Api.Notifications.NotificationTypeRequest(false), Json)).StatusCode);
    }
    [Fact]
    public async Task Each_bill_gets_its_own_line_always()
    {
        // DECISIONS.md 279, 348. A "Utilities" line holding two bills, water $40 and power $100, with a $150 limit you set.
        var c = await NewUserAsync();
        var household = (await c.GetFromJsonAsync<MeResponse>("/api/auth/me", Json))!.HouseholdId;
        var utilities = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var checking = new Account { Id = Guid.NewGuid(), HouseholdId = household, Name = "Test Checking", Mask = "1111", Type = AccountType.Checking, Source = DataSource.Csv, CreatedUtc = DateTime.UtcNow };
            db.AddRange(checking, new Category
            {
                Id = utilities, HouseholdId = household, Name = "Utilities", Type = SmoothBudget.Core.Budgeting.CategoryType.FixedBill, MonthlyLimitCents = 150_00, LimitSetByUser = true, SortOrder = 99,
            });
            foreach (var m in new[] { 7, 8, 9, 10 })
                foreach (var (day, merchant, cents) in new[] { (10, "TEST WATER CO", 40_00L), (20, "TEST POWER CO", 100_00L) })
                    db.Transactions.Add(new Transaction
                    {
                        Id = Guid.NewGuid(), HouseholdId = household, AccountId = checking.Id, Date = new DateOnly(2026, m, day), AmountCents = cents, Merchant = merchant,
                        Description = "TEST", Kind = TransactionKind.Purchase, CategoryId = utilities, CategorySource = CategorySource.User, Source = DataSource.Csv, CreatedUtc = DateTime.UtcNow,
                    });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/budget/summary")).StatusCode);
        var bills = (await Bills(c))!.Items;
        var power = bills.Single(b => b.Name.Contains("Power", StringComparison.OrdinalIgnoreCase));
        var water = bills.Single(b => b.Name.Contains("Water", StringComparison.OrdinalIgnoreCase));
        // The bigger bill keeps the line and its name; the other has a line of its own, with its charges.
        Assert.Equal((utilities, power.Name), (power.CategoryId, power.CategoryName));
        Assert.NotEqual(utilities, water.CategoryId);
        Assert.Equal((water.Name, true), (water.CategoryName, water.InBillCategory));
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // The $150 you set comes down by the $40 that moved out.
            Assert.Equal(110_00, (await db.Categories.SingleAsync(x => x.Id == utilities)).MonthlyLimitCents);
            Assert.Equal(4, await db.Transactions.CountAsync(t => t.HouseholdId == household && t.CategoryId == water.CategoryId));

            // Later, another bill's charges land in the water line (filed there by its merchant's history): the next
            // refresh gives it a line of its own too. One bill per line is a standing rule, not a one-time cleanup.
            var checking = await db.Accounts.SingleAsync(a => a.HouseholdId == household);
            foreach (var m in new[] { 7, 8, 9, 10 })
                db.Transactions.Add(new Transaction
                {
                    Id = Guid.NewGuid(), HouseholdId = household, AccountId = checking.Id, Date = new DateOnly(2026, m, 15), AmountCents = 25_00, Merchant = "TEST TRASH CO",
                    Description = "TEST", Kind = TransactionKind.Purchase, CategoryId = water.CategoryId, CategorySource = CategorySource.User, Source = DataSource.Csv, CreatedUtc = DateTime.UtcNow,
                });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Budget.AutoBudgetService>().RefreshAsync(household, default);
        }
        var trash = (await Bills(c))!.Items.Single(b => b.Name.Contains("Trash", StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(water.CategoryId, trash.CategoryId);
        Assert.Equal((trash.Name, true), (trash.CategoryName, trash.InBillCategory));

        // Renaming the bill renames its line, and the other way round.
        Assert.True((await c.PutAsJsonAsync("/api/recurring", new RecurringUpdateRequest(water.Key, Name: "Water"), Json)).IsSuccessStatusCode);
        Assert.Equal("Water", (await Bills(c))!.Items.Single(b => b.Key == water.Key).CategoryName);
    }

}

public class PushKeyTests
{
    [Theory]
    [InlineData("  {0}\n")]
    [InlineData("\"{0}\"")]
    [InlineData("VAPID_PUBLIC_KEY={0}")]
    [InlineData("{0}=")]
    public void A_pasted_key_is_cleaned_up(string pasted)
    {
        var o = new SmoothBudget.Api.Notifications.PushOptions { PublicKey = string.Format(pasted, TestPushKeys.Public), PrivateKey = TestPushKeys.Private };
        Assert.Equal(TestPushKeys.Public, o.PublicKey);
        Assert.True(o.IsConfigured);
    }

    [Fact]
    public void A_wrong_key_says_so_instead_of_failing_on_the_phone()
    {
        var o = new SmoothBudget.Api.Notifications.PushOptions { PublicKey = TestPushKeys.Private, PrivateKey = TestPushKeys.Private };
        Assert.False(o.IsConfigured);
        Assert.Contains("VAPID_PUBLIC_KEY", o.Problem);
        Assert.Equal("Notifications aren't set up on the server yet.", new SmoothBudget.Api.Notifications.PushOptions().Problem);
    }
}
