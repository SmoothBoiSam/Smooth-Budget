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
/// Smooth Quests (plan 5.3, DECISIONS.md 387-389, 420): quests you make, with tasks and milestones and on track or
/// behind; savings, debt and pay period quests that track themselves; and points. Everything is invented.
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
        var q = await OkAsync(await c.PostAsJsonAsync("/api/quests", new QuestRequest("Run a 10K", "Spring race", new DateOnly(2027, 2, 1),
            [new("Run 2 miles", new DateOnly(2026, 11, 18)), new("Run a 5K", new DateOnly(2026, 11, 25)), new("Race day", new DateOnly(2027, 2, 1))]), Json));
        Assert.Equal(("manual", 0, 3), (q.Kind, q.Percent, q.Milestones.Count));
        // With no tasks, its milestones are its steps: a line at each third.
        Assert.Equal([33, 66, 100], q.Milestones.Select(m => m.At));
        // Behind: the first step's day has gone by.
        Assert.Equal(("behind", "Behind"), (q.Pace, q.PaceText));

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
        Assert.DoesNotContain((await ListAsync(other)).Quests, x => x.Id == q.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/quests/{q.Id}")).StatusCode);
    }

    [Fact]
    public async Task Tasks_under_milestones_fill_the_bar_and_tick_the_milestone_off()
    {
        var c = await UserAsync();
        var q = await OkAsync(await c.PostAsJsonAsync("/api/quests", new QuestRequest("Move house", null, null, [new("Packed", null), new("Moved in", null)]), Json));
        var (packed, moved) = (q.Milestones[0].Id, q.Milestones[1].Id);
        async Task<TodoDto> Add(string title, Guid? milestone, DateOnly? due = null, string repeat = "none")
        {
            var res = await c.PostAsJsonAsync("/api/quests/todos", new TodoRequest(title, null, due, repeat, q.Id, milestone), Json);
            Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
            return (await res.Content.ReadFromJsonAsync<TodoDto>(Json))!;
        }
        var boxes = await Add("Buy boxes", packed);
        var pack = await Add("Pack the kitchen", packed, new DateOnly(2026, 11, 22));
        await Add("Water the plants", null, new DateOnly(2026, 11, 21), "weekly"); // repeats: not a step
        await Add("Change the address", null);

        // Four steps: two tasks to Packed (its line at half), "Moved in" with none (counted itself), one under none.
        q = await OkAsync(await c.GetAsync($"/api/quests/{q.Id}"));
        Assert.Equal([50, 75], q.Milestones.Select(m => m.At));
        Assert.Equal((0, 4), (q.Percent, q.Tasks.Count));
        Assert.Equal((true, 2), (q.Milestones[0].Auto, q.Milestones[0].Tasks));
        Assert.Equal("0 of 3 tasks done", q.Progress);

        // On the task list: the dated ones this week, with the quest's name; not the one with no day.
        var tasks = (await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!.Where(t => t.Source == "quests").ToList();
        Assert.Equal(["Pack the kitchen", "Water the plants"], tasks.Select(t => t.Title).Order());
        Assert.All(tasks, t => Assert.StartsWith("Move house", t.Detail));

        // A milestone with tasks isn't ticked by hand: its tasks tick it.
        q = await OkAsync(await c.PostAsync($"/api/quests/milestones/{packed}/done", null));
        Assert.False(q.Milestones[0].Done);
        await c.PostAsync($"/api/quests/todos/{boxes.Id}/done", null);
        await c.PostAsync($"/api/quests/todos/{pack.Id}/done", null);
        q = await OkAsync(await c.GetAsync($"/api/quests/{q.Id}"));
        Assert.Equal((true, 50), (q.Milestones[0].Done, q.Percent));
        await c.PostAsync($"/api/quests/todos/{pack.Id}/undo", null);
        q = await OkAsync(await c.GetAsync($"/api/quests/{q.Id}"));
        Assert.Equal((false, 25), (q.Milestones[0].Done, q.Percent));

        // Everything done finishes it; taking a task back opens it again.
        await c.PostAsync($"/api/quests/todos/{pack.Id}/done", null);
        await c.PostAsync($"/api/quests/milestones/{moved}/done", null);
        var last = q.Tasks.Single(t => t.Title == "Change the address");
        await c.PostAsync($"/api/quests/todos/{last.Id}/done", null);
        q = await OkAsync(await c.GetAsync($"/api/quests/{q.Id}"));
        Assert.Equal((true, 100), (q.Done, q.Percent));
        await c.PostAsync($"/api/quests/todos/{last.Id}/undo", null);
        Assert.False((await OkAsync(await c.GetAsync($"/api/quests/{q.Id}"))).Done);

        // Moved to another milestone, and a deleted milestone's tasks stay in the quest.
        var res = await c.PutAsJsonAsync($"/api/quests/todos/{last.Id}", new TodoRequest("Change the address", null, null, "none", null, moved), Json);
        Assert.Equal(moved, (await res.Content.ReadFromJsonAsync<TodoDto>(Json))!.MilestoneId);
        q = await OkAsync(await c.DeleteAsync($"/api/quests/milestones/{packed}"));
        Assert.Equal((4, 1), (q.Tasks.Count, q.Milestones.Count));
        Assert.All(q.Tasks.Where(t => t.Title != "Change the address"), t => Assert.Null(t.MilestoneId));

        // Deleting the quest takes its tasks with it.
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/quests/{q.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/quests/todos/{boxes.Id}")).StatusCode);
    }

    [Fact]
    public async Task A_savings_goal_is_a_savings_quest()
    {
        var c = await UserAsync();
        Assert.Empty((await c.GetFromJsonAsync<Savings.SavingsSummaryDto>("/api/savings", Json))!.Goals); // no goal is made for you
        var res = await c.PostAsJsonAsync("/api/savings/goals", new Savings.GoalRequest("New car", 400000, null, 100000), Json);
        var goalId = (await res.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetGuid();

        // A goal has its quest, with a line every 20%: the first already ticked.
        var list = await ListAsync(c);
        var car = Assert.Single(list.Quests, q => q.SavingsGoalId == goalId);
        Assert.Equal(("savings", "New car", 25, "$1,000 of $4,000 saved"), (car.Kind, car.Name, car.Percent, car.Progress));
        Assert.Equal([20, 40, 60, 80, 100], car.Milestones.Select(m => m.At));
        Assert.Equal(["$800 saved", "$1,600 saved"], car.Milestones.Take(2).Select(m => m.Title));
        Assert.Equal([true, false], car.Milestones.Take(2).Select(m => m.Done));
        Assert.Equal(car.Id, (await OkAsync(await c.PostAsJsonAsync("/api/quests/auto", new AutoQuestRequest("savings", goalId), Json))).Id);
        Assert.True(car.CanDelete);
        Assert.Single(list.Quests, q => q.Kind == "savings"); // no rainy-day fund's quest

        // Tasks are for quests you make.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/quests/todos", new TodoRequest("Look at cars", null, null, "none", car.Id), Json)).StatusCode);

        // Deleting the quest deletes the goal.
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/quests/{car.Id}")).StatusCode);
        var goals = (await c.GetFromJsonAsync<Savings.SavingsSummaryDto>("/api/savings", Json))!.Goals;
        Assert.DoesNotContain(goals, g => g.Id == goalId);
        Assert.DoesNotContain((await ListAsync(c)).Quests, q => q.SavingsGoalId == goalId);
    }

    [Theory]
    [InlineData("2026-12-07", "2026-12-22", "Dec 7 – 22 Pay Period")]
    [InlineData("2026-12-22", "2027-01-07", "Dec 22 – Jan 7 Pay Period")]
    [InlineData("2026-12-07", null, "Dec 7 Pay Period")]
    public void A_pay_period_quest_is_named_for_its_days(string pay, string? next, string name) =>
        Assert.Equal(name, PayPeriodQuests.Name(DateOnly.Parse(pay), next is null ? null : DateOnly.Parse(next)));

    [Fact]
    public async Task Quests_opened_twice_at_once_both_load_and_earn_the_points_once()
    {
        // Home and Quests ask at the same moment, the first time the demo's milestones tick themselves off.
        At(app, 2026, 11, 20);
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/auth/demo", null)).StatusCode);
        var both = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => c.GetAsync("/api/quests")));
        Assert.All(both, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var xp = (await ListAsync(c)).Level.Xp;
        Assert.True(xp > 0);
        foreach (var r in both) Assert.Equal(xp, (await r.Content.ReadFromJsonAsync<QuestsDto>(Json))!.Level.Xp);
    }

    [Fact]
    public async Task Quests_from_Budget_tick_themselves_off_from_real_balances()
    {
        At(app, 2026, 11, 20);
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/auth/demo", null)).StatusCode);
        var list = await ListAsync(c);

        // The demo's: a 10K behind, a trip to plan, and its rainy-day fund, which ticks off what it's saved.
        Assert.Equal(2, list.Quests.Count(q => q.Kind == "manual"));
        var run = list.Quests.Single(q => q.Name == "Run a 10K");
        Assert.Equal("behind", run.Pace);
        Assert.Contains(run.Tasks, t => t.Repeat == "weekly");
        var save = Assert.Single(list.Quests, q => q.Kind == "savings");
        Assert.EndsWith("saved", save.Progress);
        Assert.All(save.Milestones, m => Assert.True(m.Auto));
        Assert.True(list.Level.Xp > 0);

        // Its pay period quest: the payday plan's steps, which tick themselves off.
        var pay = Assert.Single(list.Quests, q => q.Kind == "payperiod");
        Assert.EndsWith("Pay Period", pay.Name);
        Assert.True(pay.Current);
        Assert.False(pay.CanDelete);
        Assert.NotEmpty(pay.Tasks);
        Assert.All(pay.Tasks, t => Assert.True(t.Auto));
        var step = pay.Tasks.First(t => !t.Done);
        var ticked = (await (await c.PostAsync($"/api/quests/todos/{step.Id}/done", null)).Content.ReadFromJsonAsync<TodoDto>(Json))!;
        Assert.False(ticked.Done); // the plan decides
        var payTask = Assert.Single((await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Key.StartsWith("paytasks:"));
        Assert.Equal((pay.Name, $"#/quests/quest/{pay.Id}"), (payTask.Title, payTask.Link));
        Assert.Equal(pay.Id, (await OkAsync(await c.GetAsync("/api/quests/payperiod"))).Id);
        Assert.DoesNotContain((await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Key == $"todo:{step.Id:N}");

        // Its cards are suggestions; one tap makes a debt quest with a step every 20%, dated from the payoff plan.
        var card = list.Suggestions.First(s => s.Kind == "debt");
        var payoff = await OkAsync(await c.PostAsJsonAsync("/api/quests/auto", new AutoQuestRequest("debt", card.Id), Json));
        Assert.Equal("debt", payoff.Kind);
        Assert.Equal([20, 40, 60, 80, 100], payoff.Milestones.Select(m => m.At));
        Assert.Equal("Paid off", payoff.Milestones[^1].Title);
        Assert.All(payoff.Milestones, m => Assert.NotNull(m.Due));
        Assert.Equal(payoff.Milestones.Select(m => m.Due).Order(), payoff.Milestones.Select(m => m.Due));
        Assert.StartsWith("$", payoff.Progress);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/quests/auto", new AutoQuestRequest("debt", card.Id), Json)).StatusCode);
        Assert.DoesNotContain((await ListAsync(c)).Suggestions, s => s.Id == card.Id);
        // Its steps aren't ticked by hand.
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync($"/api/quests/milestones/{payoff.Milestones[0].Id}/done", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/quests/auto", new AutoQuestRequest("debt", Guid.NewGuid()), Json)).StatusCode);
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
