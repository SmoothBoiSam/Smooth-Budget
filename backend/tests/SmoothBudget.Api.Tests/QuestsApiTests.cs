using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Life;
using SmoothBudget.Api.Quests;
using SmoothBudget.Api.Shared;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Smooth Quests L4a (plan 4.3 and 5.3, DECISIONS.md 384-386): your own to-dos, with repeats, on the task list and on
/// Days; ticking and undoing them; and snoozing any task, for you alone. Everything is invented.
/// </summary>
public class QuestsApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private sealed record TimelineDto(DateOnly From, DateOnly To, DateOnly Today, List<TimelineItem> Items);

    private async Task<HttpClient> UserAsync(string name)
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero)); // Fri Nov 20, noon in Denver
        var c = app.CreateClient();
        await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        await c.PutAsJsonAsync("/api/shared/name", new SetNameRequest(name), Json);
        return c;
    }

    private static async Task<TodoDto> AddAsync(HttpClient c, string title, DateOnly? due = null, string repeat = "none", string? notes = null)
    {
        var res = await c.PostAsJsonAsync("/api/quests/todos", new TodoRequest(title, notes, due, repeat), Json);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<TodoDto>(Json))!;
    }

    private static async Task<TodoDto> PostAsync(HttpClient c, string url)
    {
        var res = await c.PostAsync(url, null);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<TodoDto>(Json))!;
    }

    private static async Task<List<TaskItem>> TasksAsync(HttpClient c) => (await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!;

    [Fact]
    public async Task To_dos_show_on_the_task_list_and_tick_off_by_hand()
    {
        var c = await UserAsync("Alex");
        var passport = await AddAsync(c, "Renew passport", new DateOnly(2026, 12, 10), notes: "Photos first\nForm DS-82");
        await AddAsync(c, "Pick a gift");

        var tasks = await TasksAsync(c);
        var t = Assert.Single(tasks, x => x.Source == "quests" && x.Title == "Renew passport");
        Assert.Equal(($"todo:{passport.Id:N}", "Photos first", (DateOnly?)new DateOnly(2026, 12, 10), "todo", $"#/quests/todo/{passport.Id}", true),
            (t.Key, t.Detail, t.Due, t.Status, t.Link, t.CanTickByHand));
        Assert.Null(Assert.Single(tasks, x => x.Title == "Pick a gift").Due);

        // Done: it stays a week as done, so it can be taken back; then it's gone.
        Assert.True((await PostAsync(c, $"/api/quests/todos/{passport.Id}/done")).Done);
        Assert.Equal("done", Assert.Single(await TasksAsync(c), x => x.Title == "Renew passport").Status);
        Assert.False((await PostAsync(c, $"/api/quests/todos/{passport.Id}/undo")).Done);
        Assert.Equal("todo", Assert.Single(await TasksAsync(c), x => x.Title == "Renew passport").Status);
        await PostAsync(c, $"/api/quests/todos/{passport.Id}/done");
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 28, 19, 0, 0, TimeSpan.Zero));
        Assert.DoesNotContain(await TasksAsync(c), x => x.Title == "Renew passport");

        // Edited and deleted.
        var gift = Assert.Single(await TasksAsync(c), x => x.Title == "Pick a gift");
        var id = Guid.ParseExact(gift.Key["todo:".Length..], "N");
        var res = await c.PutAsJsonAsync($"/api/quests/todos/{id}", new TodoRequest("Pick a gift for Jordan", null, new DateOnly(2026, 12, 1), "none"), Json);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(new DateOnly(2026, 12, 1), (await c.GetFromJsonAsync<TodoDto>($"/api/quests/todos/{id}", Json))!.Due);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/quests/todos/{id}")).StatusCode);
        Assert.DoesNotContain(await TasksAsync(c), x => x.Source == "quests");
    }

    [Fact]
    public async Task A_repeating_to_do_moves_to_its_next_day_when_ticked_and_shows_on_Days()
    {
        var c = await UserAsync("Alex");
        // Every week from Monday Nov 16: it's late today, Friday Nov 20.
        var trash = await AddAsync(c, "Take out the bins", new DateOnly(2026, 11, 16), "weekly");
        // Ticked late: the next is the Monday after today, not the one already gone.
        var next = await PostAsync(c, $"/api/quests/todos/{trash.Id}/done");
        Assert.Equal((new DateOnly(2026, 11, 23), false), (next.Due, next.Done));
        Assert.Equal("todo", Assert.Single(await TasksAsync(c), x => x.Title == "Take out the bins").Status);
        // Ticked early, on Friday for Monday: the next is the Monday after.
        Assert.Equal(new DateOnly(2026, 11, 30), (await PostAsync(c, $"/api/quests/todos/{trash.Id}/done")).Due);
        // Undo goes back one tick.
        Assert.Equal(new DateOnly(2026, 11, 23), (await PostAsync(c, $"/api/quests/todos/{trash.Id}/undo")).Due);

        // A monthly one on the 31st keeps the 31st, or the month's last day.
        var rent = await AddAsync(c, "Pay the rent", new DateOnly(2026, 10, 31), "monthly");
        Assert.Equal(new DateOnly(2026, 11, 30), (await PostAsync(c, $"/api/quests/todos/{rent.Id}/done")).Due);
        Assert.Equal(new DateOnly(2026, 12, 31), (await PostAsync(c, $"/api/quests/todos/{rent.Id}/done")).Due);

        var once = await AddAsync(c, "Renew passport", new DateOnly(2026, 12, 2));
        await AddAsync(c, "Whenever");
        var items = (await c.GetFromJsonAsync<TimelineDto>("/api/timeline?from=2026-11-20&to=2026-12-14", Json))!.Items.Where(i => i.Source == "quests").ToList();
        Assert.Equal([new DateTime(2026, 11, 23), new(2026, 11, 30), new(2026, 12, 7), new(2026, 12, 14)], items.Where(i => i.Title == "Take out the bins").Select(i => i.Start));
        var p = Assert.Single(items, i => i.Title == "Renew passport");
        Assert.Equal(("todo", true, $"#/quests/todo/{once.Id}", "quests"), (p.Kind, p.AllDay, p.Link, p.Color));
        Assert.DoesNotContain(items, i => i.Title == "Whenever");
        Assert.DoesNotContain(items, i => i.Title == "Pay the rent"); // Dec 31: past the range
        // Done, it leaves Days.
        await PostAsync(c, $"/api/quests/todos/{once.Id}/done");
        Assert.DoesNotContain((await c.GetFromJsonAsync<TimelineDto>("/api/timeline?from=2026-11-20&to=2026-12-14", Json))!.Items, i => i.Title == "Renew passport");
    }

    [Fact]
    public async Task To_dos_are_checked()
    {
        var c = await UserAsync("Alex");
        async Task<string> Problem(TodoRequest r) => (await (await c.PostAsJsonAsync("/api/quests/todos", r, Json)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!;
        Assert.Equal("Give it a name.", await Problem(new TodoRequest(" ", null, null, null)));
        Assert.Equal("Keep the name to 80 characters.", await Problem(new TodoRequest(new string('a', 81), null, null, null)));
        Assert.Equal("Pick how it repeats.", await Problem(new TodoRequest("Bins", null, null, "hourly")));
        Assert.Equal("Pick the day it’s first due, so it can repeat from there.", await Problem(new TodoRequest("Bins", null, null, "weekly")));

        // Another person's to-do isn't there for you.
        var mine = await AddAsync(c, "Mine");
        var other = await UserAsync("Blair");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/quests/todos/{mine.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/quests/todos/{mine.Id}/done", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/quests/todos/{mine.Id}")).StatusCode);
        Assert.DoesNotContain(await TasksAsync(other), x => x.Source == "quests");
    }

    [Fact]
    public async Task The_demo_has_to_dos_late_today_later_undated_and_done()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/auth/demo", null)).StatusCode);
        var todos = (await TasksAsync(c)).Where(t => t.Key.StartsWith("todo:")).ToList();
        Assert.Equal(7, todos.Count);
        Assert.Contains(todos, t => t.Due == new DateOnly(2026, 11, 19) && t.Status == "todo");
        Assert.Contains(todos, t => t.Due == new DateOnly(2026, 11, 20));
        Assert.Contains(todos, t => t.Due is null);
        Assert.Single(todos, t => t.Status == "done");
        Assert.Contains(todos, t => t.Detail == "Every month");
    }

    [Fact]
    public async Task Snoozing_puts_any_task_off_until_its_day_for_you_alone()
    {
        var c = await UserAsync("Alex");
        var bins = await AddAsync(c, "Take out the bins", new DateOnly(2026, 11, 20));
        var key = QuestsService.SnoozeKey(bins.Id);

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/quests/snooze", new SnoozeRequest(key, new DateOnly(2026, 11, 20)), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/quests/snooze", new SnoozeRequest(key, new DateOnly(2027, 3, 1)), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/quests/snooze", new SnoozeRequest("nokey", new DateOnly(2026, 11, 21)), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/quests/snooze", new SnoozeRequest(key, new DateOnly(2026, 11, 22)), Json)).StatusCode);
        // Any app's task: Budget's review too.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/quests/snooze", new SnoozeRequest("budget:review", new DateOnly(2026, 11, 21)), Json)).StatusCode);

        var t = Assert.Single(await TasksAsync(c), x => x.Title == "Take out the bins");
        Assert.Equal(("snoozed", (DateOnly?)new DateOnly(2026, 11, 22)), (t.Status, t.SnoozedUntil));

        // Back on its day, on its own.
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 22, 19, 0, 0, TimeSpan.Zero));
        t = Assert.Single(await TasksAsync(c), x => x.Title == "Take out the bins");
        Assert.Equal(("todo", (DateOnly?)null), (t.Status, t.SnoozedUntil));

        // Or brought back early, with no day.
        await c.PostAsJsonAsync("/api/quests/snooze", new SnoozeRequest(key, new DateOnly(2026, 11, 25)), Json);
        Assert.Equal("snoozed", Assert.Single(await TasksAsync(c), x => x.Title == "Take out the bins").Status);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/quests/snooze", new SnoozeRequest(key, null), Json)).StatusCode);
        Assert.Equal("todo", Assert.Single(await TasksAsync(c), x => x.Title == "Take out the bins").Status);
    }
}
