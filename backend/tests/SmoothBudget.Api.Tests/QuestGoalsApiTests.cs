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
/// Smooth Quests L4b (plan 5.3, DECISIONS.md 387-389): quests with milestones and on track or behind, habits with a
/// streak, quests made from Budget that tick themselves off, and points and levels. Everything is invented.
/// </summary>
public class QuestGoalsApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private sealed record TimelineDto(DateOnly From, DateOnly To, DateOnly Today, List<TimelineItem> Items);

    private static void At(TestApp app, int year, int month, int day) =>
        app.Clock.SetUtcNow(new DateTimeOffset(year, month, day, 19, 0, 0, TimeSpan.Zero)); // noon in Denver

    private async Task<HttpClient> UserAsync()
    {
        At(app, 2026, 11, 20); // a Friday
        var c = app.CreateClient();
        await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        await c.PutAsJsonAsync("/api/shared/name", new SetNameRequest("Alex"), Json);
        return c;
    }

    private static async Task<QuestDto> OkAsync(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<QuestDto>(Json))!;
    }

    private static async Task<QuestsDto> ListAsync(HttpClient c) => (await c.GetFromJsonAsync<QuestsDto>("/api/quests", Json))!;

    [Fact]
    public void A_level_needs_100_more_points_than_the_one_before()
    {
        Assert.Equal([1, 1, 2, 2, 3, 4, 5], new[] { 0, 99, 100, 299, 300, 600, 1000 }.Select(Xp.LevelOf));
    }

    [Fact]
    public async Task A_quest_moves_milestone_by_milestone_and_earns_points()
    {
        var c = await UserAsync();
        var q = await OkAsync(await c.PostAsJsonAsync("/api/quests", new QuestRequest("Run a 10K", "Spring race", new DateOnly(2027, 2, 1), "custom", null, null,
            [new("Run 2 miles", new DateOnly(2026, 11, 18)), new("Run a 5K", new DateOnly(2026, 11, 25)), new("Race day", new DateOnly(2027, 2, 1))]), Json));
        Assert.Equal(("custom", 0, 3), (q.Kind, q.Percent, q.Milestones.Count));
        // Behind: the first step's day has gone by.
        Assert.Equal(("behind", "Behind: a milestone is past its day"), (q.Pace, q.PaceText));

        // On the task list: the late one and the one this week, not the one in February. On Days: each step, and the target.
        var tasks = (await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!.Where(t => t.Key.StartsWith("milestone:")).ToList();
        Assert.Equal(["Run 2 miles", "Run a 5K"], tasks.Select(t => t.Title).Order());
        Assert.All(tasks, t => Assert.Equal(("Run a 10K", $"#/quests/quest/{q.Id}"), (t.Detail, t.Link)));
        var days = (await c.GetFromJsonAsync<TimelineDto>("/api/timeline?from=2026-11-20&to=2027-02-15", Json))!.Items.Where(i => i.Source == "quests").ToList();
        Assert.Equal(["milestone:Race day", "milestone:Run a 5K", "quest:Target: Run a 10K"], days.Select(i => $"{i.Kind}:{i.Title}").Order());

        // Ticked: on track, a third done, 25 points.
        var first = q.Milestones[0].Id;
        q = await OkAsync(await c.PostAsync($"/api/quests/milestones/{first}/done", null));
        Assert.Equal(("onTrack", 33), (q.Pace, q.Percent));
        Assert.Equal(25, (await ListAsync(c)).Level.Xp);
        // The last one finishes it: 100 more, level 2.
        await OkAsync(await c.PostAsync($"/api/quests/milestones/{q.Milestones[1].Id}/done", null));
        q = await OkAsync(await c.PostAsync($"/api/quests/milestones/{q.Milestones[2].Id}/done", null));
        Assert.Equal((true, "done", 100), (q.Done, q.Pace, q.Percent));
        var level = (await ListAsync(c)).Level;
        Assert.Equal((175, 2, 100, 300), (level.Xp, level.Level, level.LevelStartXp, level.NextLevelXp));
        Assert.Contains(level.Recent, x => x.Label == "Quest done: Run a 10K" && x.Points == 100); // the clock stands still here, so not by order
        // Taken back: open again, and the points for it go.
        q = await OkAsync(await c.PostAsync($"/api/quests/milestones/{q.Milestones[2].Id}/undo", null));
        Assert.False(q.Done);
        Assert.Equal(50, (await ListAsync(c)).Level.Xp);

        // Milestones are added, renamed and deleted; and the quest can be finished by hand.
        q = await OkAsync(await c.PostAsJsonAsync($"/api/quests/{q.Id}/milestones", new MilestoneRequest("Buy shoes", null), Json));
        Assert.Equal(4, q.Milestones.Count);
        q = await OkAsync(await c.PutAsJsonAsync($"/api/quests/milestones/{q.Milestones[3].Id}", new MilestoneRequest("Buy new shoes", new DateOnly(2026, 12, 1)), Json));
        Assert.Equal("Buy new shoes", q.Milestones[3].Title);
        q = await OkAsync(await c.DeleteAsync($"/api/quests/milestones/{q.Milestones[3].Id}"));
        Assert.Equal(3, q.Milestones.Count);
        q = await OkAsync(await c.PostAsync($"/api/quests/{q.Id}/finish", null));
        Assert.True(q.Done);

        // Someone else can't see or touch it.
        var other = app.CreateClient();
        await other.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/quests/{q.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/quests/milestones/{first}/undo", null)).StatusCode);
        Assert.Empty((await ListAsync(other)).Quests);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/quests/{q.Id}")).StatusCode);
    }

    [Fact]
    public async Task A_habit_counts_weeks_met_and_keeps_a_streak()
    {
        var c = await UserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/quests", new QuestRequest("Stretch", null, null, "habit", 9, 2, null), Json)).StatusCode);
        // Twice a week for 3 weeks, from the week of Sun Nov 15: it ends Sat Dec 5.
        var q = await OkAsync(await c.PostAsJsonAsync("/api/quests", new QuestRequest("Stretch", null, null, "habit", 2, 3, null), Json));
        Assert.Equal(new DateOnly(2026, 12, 5), q.TargetDate);

        // On the task list while this week is short, with how far along it is.
        var task = Assert.Single((await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Key == $"habit:{q.Id:N}");
        Assert.Equal(("0 of 2 this week", 0, 2), (task.Detail, task.Progress!.Done, task.Progress.Total));

        q = await OkAsync(await c.PostAsync($"/api/quests/{q.Id}/checkin", null)); // Fri Nov 20
        Assert.Equal((1, true, 0), (q.Habit!.ThisWeek, q.Habit.CheckedInToday, q.Habit.Streak));
        // Done for today: off the list until tomorrow.
        Assert.DoesNotContain((await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Key == $"habit:{q.Id:N}");
        // Twice the same day is once; taken back is gone.
        q = await OkAsync(await c.PostAsync($"/api/quests/{q.Id}/checkin", null));
        Assert.Equal(1, q.Habit!.ThisWeek);
        Assert.Equal(5, (await ListAsync(c)).Level.Xp);
        q = await OkAsync(await c.DeleteAsync($"/api/quests/{q.Id}/checkin"));
        Assert.Equal((0, 0), (q.Habit!.ThisWeek, (await ListAsync(c)).Level.Xp));

        await OkAsync(await c.PostAsync($"/api/quests/{q.Id}/checkin", null));
        At(app, 2026, 11, 21);
        q = await OkAsync(await c.PostAsync($"/api/quests/{q.Id}/checkin", null));
        Assert.Equal((1, 1, "onTrack"), (q.Habit!.Streak, q.Habit.WeeksMet, q.Pace));

        // A week missed: short, and the streak starts again.
        At(app, 2026, 11, 30);
        q = await OkAsync(await c.GetAsync($"/api/quests/{q.Id}"));
        Assert.Equal(("behind", "A week short so far", 0), (q.Pace, q.PaceText, q.Habit!.Streak));
        await OkAsync(await c.PostAsync($"/api/quests/{q.Id}/checkin", null));
        At(app, 2026, 12, 1);
        q = await OkAsync(await c.PostAsync($"/api/quests/{q.Id}/checkin", null));
        Assert.Equal((1, 2, false), (q.Habit!.Streak, q.Habit.WeeksMet, q.Done));
        Assert.Equal([true, false, true], q.Habit.WeekList.Select(w => w.Met));

        // Three weeks met finishes it, whenever they come.
        var weeks = await OkAsync(await c.PostAsJsonAsync("/api/quests", new QuestRequest("Read", null, null, "habit", 1, 1, null), Json));
        weeks = await OkAsync(await c.PostAsync($"/api/quests/{weeks.Id}/checkin", null));
        Assert.Equal((true, 100), (weeks.Done, weeks.Percent));
    }

    [Fact]
    public async Task Quests_from_Budget_tick_themselves_off_from_real_balances()
    {
        At(app, 2026, 11, 20);
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/auth/demo", null)).StatusCode);
        var list = await ListAsync(c);

        // The demo's: a 10K behind, a habit three weeks in, and its rainy-day fund, which ticks off what it's saved.
        Assert.Equal(["custom", "habit", "savings"], list.Quests.Select(q => q.Kind).Order());
        var run = list.Quests.Single(q => q.Kind == "custom");
        Assert.Equal("behind", run.Pace);
        Assert.Equal(3, list.Quests.Single(q => q.Kind == "habit").Habit!.Streak);
        var save = list.Quests.Single(q => q.Kind == "savings");
        Assert.EndsWith("saved", save.Progress);
        Assert.All(save.Milestones, m => Assert.True(m.Auto));
        Assert.True(list.Level.Xp > 0);

        // Its cards are suggestions; one tap makes a payoff quest with a step at each quarter, dated from the payoff plan.
        var card = list.Suggestions.First(s => s.Kind == "payoff");
        var payoff = await OkAsync(await c.PostAsJsonAsync("/api/quests/auto", new AutoQuestRequest("payoff", card.Id), Json));
        Assert.Equal("payoff", payoff.Kind);
        Assert.Equal(4, payoff.Milestones.Count);
        Assert.Equal("Paid off", payoff.Milestones[^1].Title);
        Assert.All(payoff.Milestones, m => Assert.NotNull(m.Due));
        Assert.Equal(payoff.Milestones.Select(m => m.Due).Order(), payoff.Milestones.Select(m => m.Due));
        Assert.StartsWith("$", payoff.Progress);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/quests/auto", new AutoQuestRequest("payoff", card.Id), Json)).StatusCode);
        Assert.DoesNotContain((await ListAsync(c)).Suggestions, s => s.Id == card.Id);
        // Its steps aren't ticked by hand.
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync($"/api/quests/milestones/{payoff.Milestones[0].Id}/done", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/quests/auto", new AutoQuestRequest("payoff", Guid.NewGuid()), Json)).StatusCode);
    }

    [Fact]
    public async Task Ticking_a_to_do_earns_points_and_undo_takes_them_back()
    {
        var c = await UserAsync();
        var res = await c.PostAsJsonAsync("/api/quests/todos", new TodoRequest("Bins", null, new DateOnly(2026, 11, 20), "weekly"), Json);
        var todo = (await res.Content.ReadFromJsonAsync<TodoDto>(Json))!;
        await c.PostAsync($"/api/quests/todos/{todo.Id}/done", null);
        await c.PostAsync($"/api/quests/todos/{todo.Id}/done", null); // next week's too
        Assert.Equal(20, (await ListAsync(c)).Level.Xp);
        await c.PostAsync($"/api/quests/todos/{todo.Id}/undo", null);
        Assert.Equal(10, (await ListAsync(c)).Level.Xp);
    }
}
