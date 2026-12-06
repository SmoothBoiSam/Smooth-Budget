using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Quests;

namespace SmoothBudget.Api.Seeding;

/// <summary>
/// The demo's made-up to-dos (Smooth Life plan 4.6 and 5.3, DECISIONS.md 384): one late, one today, one later this week
/// that repeats, one weeks off, one with no day, and one done yesterday. Its quests (DECISIONS.md 387–389): a 10K with
/// milestones (one reached, one late), a stretching habit three weeks into its streak, and a quest from its rainy-day
/// fund, with the points they've earned. Its cards are left for "Start from your budget". Dated from today, so the demo
/// always looks current. Nothing here is real.
/// </summary>
public static class DemoQuests
{
    public static async Task SeedAsync(AppDbContext db, Household visitor, Savings.SavingsService savings, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = HomeSummaryService.TodayIn(visitor.TimeZoneId, clock);
        Seed(db, visitor.Id, today, now);

        // The rainy-day fund, as the Savings page would start it, and a quest from it.
        await savings.EnsureStarterAsync(visitor.Id, ct);
        var fund = await db.SavingsGoals.Where(g => g.HouseholdId == visitor.Id).OrderBy(g => g.SortOrder).FirstAsync(ct);
        var save = Quest(visitor.Id, $"Save {QuestService.Money(fund.TargetCents)} for {fund.Name}", null, today.AddDays(-30), today.AddDays(150), now);
        save.Kind = "savings";
        save.SavingsGoalId = fund.Id;
        db.Quests.Add(save);
        db.Milestones.AddRange(QuestService.AutoSteps.Select(p => new Milestone
        {
            Id = Guid.NewGuid(), HouseholdId = visitor.Id, QuestId = save.Id, Percent = p, Order = p, Due = today.AddDays(-30 + 180 * p / 100),
            Title = p == 100 ? $"Goal reached: {QuestService.Money(fund.TargetCents)}" : $"{QuestService.Money(fund.TargetCents * p / 100)} saved",
        }));
    }

    private static void Seed(AppDbContext db, Guid household, DateOnly today, DateTime now)
    {
        SeedTodos(db, household, today, now);

        // A 10K: the first milestone reached, the second a little late.
        var run = Quest(household, "Run a 10K", "Feel strong for the spring race", today.AddDays(-40), today.AddDays(70), now);
        db.Quests.Add(run);
        var steps = new (string Title, int Day, bool Done)[] { ("Run 2 miles without stopping", -20, true), ("Run a 5K", -2, false), ("Run 5 miles", 30, false), ("Race day", 70, false) };
        var milestones = steps.Select((x, i) => new Milestone
        {
            Id = Guid.NewGuid(), HouseholdId = household, QuestId = run.Id, Title = x.Title, Due = today.AddDays(x.Day), Order = i,
            DoneUtc = x.Done ? now.AddDays(x.Day - 1) : null,
        }).ToList();
        db.Milestones.AddRange(milestones);
        foreach (var m in milestones.Where(m => m.DoneUtc is not null))
            Points(db, household, $"milestone:{m.Id:N}", Xp.Milestone, $"Milestone: {m.Title}", m.DoneUtc!.Value);

        // Stretching three times a week for 8 weeks: three weeks met in a row, one check-in so far this week.
        var week = QuestService.WeekStart(today);
        var stretch = Quest(household, "Stretch 3 times a week", "Less stiff after long days", week.AddDays(-21), null, now);
        stretch.Kind = "habit";
        stretch.PerWeek = 3;
        stretch.Weeks = 8;
        stretch.TargetDate = week.AddDays(-21 + 8 * 7 - 1);
        db.Quests.Add(stretch);
        var days = new List<DateOnly>();
        for (var w = 3; w >= 1; w--) days.AddRange([week.AddDays(-7 * w + 1), week.AddDays(-7 * w + 3), week.AddDays(-7 * w + 5)]);
        if (today > week) days.Add(week);
        foreach (var d in days)
        {
            db.QuestCheckIns.Add(new QuestCheckIn { Id = Guid.NewGuid(), HouseholdId = household, QuestId = stretch.Id, Day = d });
            Points(db, household, $"checkin:{stretch.Id:N}:{d:yyyy-MM-dd}", Xp.CheckIn, "Checked in: Stretch 3 times a week", DateTime.SpecifyKind(d.ToDateTime(new TimeOnly(19, 0)), DateTimeKind.Utc));
        }
        Points(db, household, "todo:demo:haircut", Xp.Todo, "To-do: Book a haircut", now.AddDays(-1));
        Points(db, household, "quest:demo:earlier", Xp.Quest, "Quest done: Clear out the garage", now.AddDays(-50));
    }

    private static Quest Quest(Guid household, string name, string? why, DateOnly started, DateOnly? target, DateTime now) =>
        new() { Id = Guid.NewGuid(), HouseholdId = household, Name = name, Why = why, Kind = "custom", StartedOn = started, TargetDate = target, CreatedUtc = now };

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
}
