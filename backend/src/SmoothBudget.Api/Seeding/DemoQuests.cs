using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;

namespace SmoothBudget.Api.Seeding;

/// <summary>
/// The demo's made-up to-dos (Smooth Life plan 4.6 and 5.3, DECISIONS.md 384): one late, one today, one later this week
/// that repeats, one weeks off, one with no day, and one done yesterday. Dated from today, so the demo always looks
/// current. Nothing here is real.
/// </summary>
public static class DemoQuests
{
    public static void Seed(AppDbContext db, Household visitor, TimeProvider clock)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = HomeSummaryService.TodayIn(visitor.TimeZoneId, clock);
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
