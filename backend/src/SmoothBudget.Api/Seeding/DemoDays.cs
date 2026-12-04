using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;

namespace SmoothBudget.Api.Seeding;

/// <summary>
/// The demo's made-up Days events (Smooth Life plan 4.6 and 5.2, DECISIONS.md 370–372): an appointment, a weekly class, a
/// private dinner, and a weekend away that pet care plans around. Jordan shares their calendar, with one event of theirs
/// kept private. Dated from today, so the demo always looks current. Nothing here is real.
/// </summary>
public static class DemoDays
{
    public static void Seed(AppDbContext db, Household visitor, TimeProvider clock)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = HomeSummaryService.TodayIn(visitor.TimeZoneId, clock);
        // The coming Tuesday (a week today if it's Tuesday), for the weekly class.
        var ahead = ((int)DayOfWeek.Tuesday - (int)today.DayOfWeek + 7) % 7;
        var tuesday = today.AddDays(ahead == 0 ? 7 : ahead);
        db.CalendarEvents.AddRange(
            At(visitor.Id, "Dentist", today.AddDays(6), new TimeOnly(10, 0), new TimeOnly(11, 0), now, place: "Maple Street Dental"),
            At(visitor.Id, "Pottery class", tuesday, new TimeOnly(18, 30), new TimeOnly(20, 0), now, place: "Community arts center", repeat: "weekly"),
            At(visitor.Id, "Dinner out", today.AddDays(9), new TimeOnly(19, 0), new TimeOnly(21, 0), now, isPrivate: true),
            Days(visitor.Id, "Weekend at the lake", today.AddDays(24), today.AddDays(26), now, away: true, place: "Pine Lake cabins"));
    }

    /// <summary>A demo connection's events: Jordan shares their calendar, with one event kept private.</summary>
    public static void SeedPerson(AppDbContext db, Household visitor, Household person, HouseholdLink link, string name, DateOnly today, DateTime now)
    {
        if (name != "Jordan") return;
        db.CalendarEvents.AddRange(
            At(person.Id, "Housewarming", today.AddDays(12), new TimeOnly(17, 0), new TimeOnly(21, 0), now, place: "Jordan’s new place"),
            At(person.Id, "Book club", today.AddDays(3), new TimeOnly(19, 0), new TimeOnly(20, 30), now, repeat: "biweekly"),
            At(person.Id, "Checkup", today.AddDays(4), new TimeOnly(9, 0), new TimeOnly(9, 30), now, isPrivate: true));
        db.ConnectionShares.Add(new ConnectionShare
        {
            Id = Guid.NewGuid(), LinkId = link.Id, HouseholdId = person.Id, ToHouseholdId = visitor.Id, App = "days", Status = ShareStatus.Accepted,
            CreatedUtc = now, AnsweredUtc = now,
        });
    }

    private static CalendarEvent At(Guid household, string title, DateOnly day, TimeOnly from, TimeOnly to, DateTime now, string? place = null,
        string repeat = "none", bool isPrivate = false) =>
        new()
        {
            Id = Guid.NewGuid(), HouseholdId = household, Title = title, Start = day.ToDateTime(from), End = day.ToDateTime(to), Place = place, Repeat = repeat,
            Private = isPrivate, CreatedUtc = now,
        };

    private static CalendarEvent Days(Guid household, string title, DateOnly first, DateOnly last, DateTime now, bool away, string? place) =>
        new()
        {
            Id = Guid.NewGuid(), HouseholdId = household, Title = title, Start = first.ToDateTime(TimeOnly.MinValue), End = last.ToDateTime(TimeOnly.MinValue),
            AllDay = true, Away = away, Place = place, CreatedUtc = now,
        };
}
