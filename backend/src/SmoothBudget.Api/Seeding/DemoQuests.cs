using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Quests;

namespace SmoothBudget.Api.Seeding;

/// <summary>
/// The demo's made-up to-dos (Smooth Life plan 4.6 and 5.3, DECISIONS.md 384): one late, one today, one later this week
/// that repeats, one weeks off, one with no day, and one done yesterday. Its quests (DECISIONS.md 387–389, 420): a 10K
/// with tasks under its milestones (one reached, one late) and a stretch that repeats, a trip to plan with tasks and no
/// milestones, and the rainy-day fund's savings quest, made from the goal. Its cards are left for "Start a Debt Payoff
/// Quest", and its pay period quest comes on its own from the payday plan. Dated from today, so the demo always looks
/// current. Nothing here is real.
/// </summary>
public static class DemoQuests
{
    public static async Task SeedAsync(AppDbContext db, Household visitor, Savings.SavingsService savings, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = HomeSummaryService.TodayIn(visitor.TimeZoneId, clock);
        Seed(db, visitor.Id, today, now);
        // The rainy-day fund, as the Savings page would start it: Quests makes its savings quest the first time it looks.
        await savings.EnsureStarterAsync(visitor.Id, ct);
    }

    private static void Seed(AppDbContext db, Guid household, DateOnly today, DateTime now)
    {
        SeedTodos(db, household, today, now);

        // A 10K: the first milestone reached, the second a little late with a task left, and a stretch every week.
        var run = Quest(household, "Run a 10K", "Feel strong for the spring race", today.AddDays(-40), today.AddDays(70), now);
        db.Quests.Add(run);
        var steps = new (string Title, int Day, bool Done, (string Task, int? Due, bool Done)[] Tasks)[]
        {
            ("Run 2 miles without stopping", -20, true, [("Buy running shoes", null, true), ("Run three times in a week", null, true)]),
            ("Run a 5K", -2, false, [("Sign up for the Turkey Trot", null, true), ("Run 3 miles twice", 1, false)]),
            ("Run 5 miles", 30, false, []),
            ("Race day", 70, false, [("Register for the spring race", 5, false)]),
        };
        var order = 0;
        for (var i = 0; i < steps.Length; i++)
        {
            var x = steps[i];
            var m = new Milestone
            {
                Id = Guid.NewGuid(), HouseholdId = household, QuestId = run.Id, Title = x.Title, Due = today.AddDays(x.Day), Order = i,
                DoneUtc = x.Done ? now.AddDays(x.Day - 1) : null,
            };
            db.Milestones.Add(m);
            if (x.Done) Points(db, household, $"milestone:{m.Id:N}", Xp.Milestone, $"Milestone: {m.Title}", m.DoneUtc!.Value);
            foreach (var (task, due, done) in x.Tasks)
                db.UserTasks.Add(Todo(household, task, due is { } d ? today.AddDays(d) : null, now, done: done ? now.AddDays(x.Day - 2) : null).InQuest(run.Id, m.Id, order++));
        }
        db.UserTasks.Add(Todo(household, "Stretch after a run", today.AddDays(2), now, repeat: "weekly").InQuest(run.Id, null, order++));

        // A trip to plan: tasks, no milestones.
        var trip = Quest(household, "Plan the summer trip", "A week somewhere with a beach", today.AddDays(-5), null, now);
        db.Quests.Add(trip);
        order = 0;
        foreach (var (task, done) in new[] { ("Pick the dates", true), ("Book the flights", false), ("Find a place to stay", false), ("Ask about time off", false) })
            db.UserTasks.Add(Todo(household, task, null, now, done: done ? now.AddDays(-3) : null).InQuest(trip.Id, null, order++));

        Points(db, household, "todo:demo:haircut", Xp.Todo, "To-do: Book a haircut", now.AddDays(-1));
        Points(db, household, "quest:demo:earlier", Xp.Quest, "Quest done: Clear out the garage", now.AddDays(-50));
    }

    private static Quest Quest(Guid household, string name, string? why, DateOnly started, DateOnly? target, DateTime now) =>
        new() { Id = Guid.NewGuid(), HouseholdId = household, Name = name, Why = why, Kind = "manual", StartedOn = started, TargetDate = target, CreatedUtc = now };

    private static void Points(AppDbContext db, Guid household, string key, int points, string label, DateTime utc) =>
        db.XpEntries.Add(new XpEntry { Id = Guid.NewGuid(), HouseholdId = household, Key = key, Points = points, Label = label, Utc = utc });

    private static void SeedTodos(AppDbContext db, Guid household, DateOnly today, DateTime now)
    {
        var visitor = new { Id = household };
        db.UserTasks.AddRange(
            Todo(visitor.Id, "Return the library books", today.AddDays(-1), now),
            Todo(visitor.Id, "Call about the car’s recall", today, now, notes: "Dealer opens at 8"),
            Todo(visitor.Id, "Change the furnace filter", today.AddDays(3), now, repeat: "monthly"),
            Todo(visitor.Id, "Water the plants", today.AddDays(2), now, repeat: "weekly"),
            Todo(visitor.Id, "Renew passport", today.AddDays(20), now, notes: "Photos first"),
            Todo(visitor.Id, "Pick a birthday gift for Jordan", null, now),
            Todo(visitor.Id, "Book a haircut", today.AddDays(-1), now, done: now.AddDays(-1)));
    }

    private static UserTask Todo(Guid household, string title, DateOnly? due, DateTime now, string? notes = null, string repeat = "none", DateTime? done = null) =>
        new()
        {
            Id = Guid.NewGuid(), HouseholdId = household, Title = title, Notes = notes, Due = due, Repeat = repeat, RepeatFrom = repeat == "none" ? null : due,
            DoneUtc = done, CreatedUtc = now,
        };

    private static UserTask InQuest(this UserTask t, Guid quest, Guid? milestone, int order)
    {
        (t.QuestId, t.MilestoneId, t.Order) = (quest, milestone, order);
        return t;
    }
}
