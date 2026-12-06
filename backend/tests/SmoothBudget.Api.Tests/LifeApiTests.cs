using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Life;
using SmoothBudget.Api.Seeding;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Smooth Life L1 (DECISIONS.md 332, 333): the shared timeline and task list, in a demo copy of the made-up data, and a
/// check that the demo cleanup covers every table that holds a household's rows.
/// </summary>
public partial class LifeApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private sealed record TimelineDto(DateOnly From, DateOnly To, DateOnly Today, List<TimelineItem> Items);

    private async Task<(HttpClient C, MeResponse Me)> StartDemoAsync()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero)); // noon in Denver
        var c = app.CreateClient();
        var res = await c.PostAsync("/api/auth/demo", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (c, (await res.Content.ReadFromJsonAsync<MeResponse>(Json))!);
    }

    [Fact]
    public async Task Both_need_you_signed_in()
    {
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/timeline")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/tasks")).StatusCode);
    }

    [Fact]
    public async Task The_timeline_merges_trips_paydays_bills_and_card_due_dates_in_order()
    {
        var (c, _) = await StartDemoAsync();
        var t = (await c.GetFromJsonAsync<TimelineDto>("/api/timeline?from=2026-11-20&to=2026-12-31", Json))!;
        Assert.Equal((new DateOnly(2026, 11, 20), new DateOnly(2026, 12, 31), new DateOnly(2026, 11, 20)), (t.From, t.To, t.Today));
        // birthday, care and nohandle: the demo pets; away and event: its Days events (DECISIONS.md 370); todo and milestone: its to-dos and quests
        // (DECISIONS.md 384).
        Assert.All(t.Items.Where(i => i.Kind == "bill"), i => Assert.StartsWith("Bill - ", i.Title));
        Assert.Equal(["away", "bill", "birthday", "card", "care", "event", "milestone", "nohandle", "payday", "todo", "trip"], t.Items.Select(i => i.Kind).Distinct().Order());
        Assert.Equal(t.Items.OrderBy(i => i.Start).Select(i => i.Start), t.Items.Select(i => i.Start));

        // Paydays fall on the pay calendar's dates: Nov 22 is a Sunday, so it moves to Monday; Dec 7 stays.
        Assert.Equal([new DateTime(2026, 11, 23), new DateTime(2026, 12, 7), new DateTime(2026, 12, 22)],
            t.Items.Where(i => i.Kind == "payday").Select(i => i.Start));
        Assert.All(t.Items.Where(i => i.Kind is not ("trip" or "event")), i => Assert.True(i.AllDay));
        var trip = t.Items.First(i => i.Kind == "trip");
        Assert.True(trip.End > trip.Start);
        Assert.StartsWith("Trip ", trip.Title);
        // Each id is unique, so the screens can key on it.
        Assert.Equal(t.Items.Count, t.Items.Select(i => i.SourceId).Distinct().Count());
    }

    [Fact]
    public async Task The_timeline_defaults_to_two_weeks_and_refuses_bad_ranges()
    {
        var (c, _) = await StartDemoAsync();
        var t = (await c.GetFromJsonAsync<TimelineDto>("/api/timeline", Json))!;
        Assert.Equal((new DateOnly(2026, 11, 20), new DateOnly(2026, 12, 3)), (t.From, t.To));
        Assert.All(t.Items, i => Assert.True(DateOnly.FromDateTime(i.End ?? i.Start) >= t.From && DateOnly.FromDateTime(i.Start) <= t.To));

        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/timeline?from=2026-12-01&to=2026-11-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/timeline?from=2026-01-01&to=2026-12-31")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/timeline?from=Nov-20")).StatusCode);
    }

    [Fact]
    public async Task Tasks_bring_review_and_the_pay_side_together()
    {
        var (c, _) = await StartDemoAsync();
        var tasks = (await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!;
        var review = Assert.Single(tasks, t => t.Key == "review");
        Assert.Equal(review.Count > 0 ? "todo" : "done", review.Status);
        Assert.Equal("#/tasks/transactions", review.Link);

        // The same count as the Tasks tab's badge for review.
        var inbox = (await c.GetFromJsonAsync<JsonElement>("/api/transactions/inbox/count", Json))!;
        Assert.Equal(inbox.GetProperty("count").GetInt32() + inbox.GetProperty("review").GetInt32(), review.Count);

        var pay = Assert.Single(tasks, t => t.Key.StartsWith("paytasks:"));
        Assert.NotNull(pay.Progress);
        Assert.Equal(pay.Progress!.Total - pay.Progress.Done, pay.Count);
        // To-dos come first.
        Assert.Equal(tasks.OrderBy(t => t.Status == "todo" ? 0 : 1).Select(t => t.Key), tasks.Select(t => t.Key));
    }

    /// <summary>
    /// DECISIONS.md 337: Budget's notices you can act on are tasks too, so Home's Tasks has everything. Each matches what
    /// Budget's home page would show from the same summary.
    /// </summary>
    [Fact]
    public async Task Budgets_notices_show_as_tasks()
    {
        var (c, _) = await StartDemoAsync();
        var home = (await c.GetFromJsonAsync<JsonElement>("/api/home/summary", Json))!;
        var tasks = (await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!;

        var sync = home.GetProperty("sync").GetProperty("state").GetString();
        Assert.Equal(sync is "stale" or "error", tasks.Any(t => t.Key == "sync"));
        Assert.Equal(home.GetProperty("incomeUnknown").GetBoolean(), tasks.Any(t => t.Key == "income"));
        var lateOrShort = home.TryGetProperty("contributions", out var cs) && cs.ValueKind == JsonValueKind.Array
            ? cs.EnumerateArray().Count(x => x.GetProperty("state").GetString() == "late" || (x.GetProperty("state").GetString() == "differentAmount" && x.GetProperty("shortfallCents").GetInt64() > 0))
            : 0;
        Assert.Equal(lateOrShort, tasks.Count(t => t.Key.StartsWith("money:")));
        Assert.All(tasks.Where(t => t.Key is "sync" or "income" || t.Key.StartsWith("money:")), t => Assert.Equal(("budget", "todo"), (t.Source, t.Status)));
    }

    [Fact]
    public async Task A_new_account_with_nothing_set_up_has_no_paydays_or_trips()
    {
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"))).StatusCode);
        var t = (await c.GetFromJsonAsync<TimelineDto>("/api/timeline", Json))!;
        Assert.Empty(t.Items);
        var tasks = (await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!;
        Assert.Equal(["review"], tasks.Select(x => x.Key));
    }

    /// <summary>
    /// Plan 4.6: the demo cleanup can't miss a table. Every table with a household id must be cleared by
    /// <see cref="DemoMode.DeleteHouseholdAsync"/>, so a table added later without its line here fails CI instead of
    /// leaving a demo visitor's rows behind.
    /// </summary>
    [Fact]
    public async Task The_demo_cleanup_clears_every_table_that_holds_a_households_rows()
    {
        var (_, me) = await StartDemoAsync();
        var recorder = new DeleteRecorder();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(app.ConnectionString).AddInterceptors(recorder).Options;
        await using var db = new AppDbContext(options);

        var tables = db.Model.GetEntityTypes()
            .Where(e => e.FindProperty("HouseholdId") is not null || e.FindProperty("HouseholdAId") is not null)
            .Select(e => e.GetTableName()!).Distinct().Order().ToList();
        Assert.Contains("Transactions", tables); // the walk found the tables

        // The copy's made-up connections (DECISIONS.md 336) go with it.
        var people = await DemoPeople.OfAsync(db, me.HouseholdId, CancellationToken.None);
        Assert.Equal(2, people.Count);

        await DemoMode.DeleteHouseholdAsync(db, me.HouseholdId, CancellationToken.None);

        Assert.Empty(tables.Except(recorder.Tables));
        Assert.False(await db.Households.AnyAsync(h => people.Contains(h.Id) || h.Id == me.HouseholdId));
        Assert.False(await db.ConnectionShares.AnyAsync(s => people.Contains(s.HouseholdId) || s.ToHouseholdId == me.HouseholdId));
        foreach (var table in tables)
        {
            var column = db.Model.GetEntityTypes().First(e => e.GetTableName() == table).FindProperty("HouseholdId") is not null ? "HouseholdId" : "HouseholdAId";
            // The table and column names come from the EF model, never from input; the household id is a parameter.
            var sql = "SELECT count(*)::int AS \"Value\" FROM \"" + table + "\" WHERE \"" + column + "\" = {0}";
            var left = await db.Database.SqlQueryRaw<int>(sql, me.HouseholdId).SingleAsync();
            Assert.True(left == 0, $"{table} still has {left} rows for the deleted copy");
        }
    }

    private sealed partial class DeleteRecorder : DbCommandInterceptor
    {
        public HashSet<string> Tables { get; } = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            foreach (Match m in DeleteFrom().Matches(command.CommandText)) Tables.Add(m.Groups[1].Value);
            return base.NonQueryExecutingAsync(command, eventData, result, ct);
        }

        [GeneratedRegex("DELETE FROM \"([^\"]+)\"")]
        private static partial Regex DeleteFrom();
    }
}
