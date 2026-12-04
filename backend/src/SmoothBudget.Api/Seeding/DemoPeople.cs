using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Core.Pay;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Seeding;

/// <summary>
/// The demo's made-up connections (Smooth Life plan 4.6, DECISIONS.md 336), so People and sharing have something to show.
/// Each demo copy gets two made-up accounts of its own, linked only to it, with their own invented trips: Jordan already
/// shares trips (they show on Today), and Riley has asked to (a request to accept or decline). They have no login, expire
/// with the copy, and are deleted with it. Nothing about them is real.
/// <para>
/// Pets (DECISIONS.md 367-369): the visitor's cats are shared with Jordan as Can care, so care that falls on a trip can be
/// assigned to Jordan; Jordan shares a dog as Can see; and Riley asks to share a cat as Can care.
/// </para>
/// <para>Days (DECISIONS.md 370): Jordan shares their calendar (<see cref="DemoDays.SeedPerson"/>).</para>
/// </summary>
public static class DemoPeople
{
    private static readonly (string Name, int[] StartDays, char Code, ShareStatus Status)[] People =
    [
        ("Jordan", [5, 13, 20, 27], 'J', ShareStatus.Accepted),
        ("Riley", [7, 15, 23], 'R', ShareStatus.Requested),
    ];

    public static async Task SeedAsync(AppDbContext db, Household visitor, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = HomeSummaryService.TodayIn(visitor.TimeZoneId, clock);
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        visitor.DisplayName ??= "You";
        foreach (var (name, startDays, code, status) in People)
        {
            var person = new Household { Id = Guid.NewGuid(), Name = "Demo connection", DisplayName = name, CreatedUtc = now, DemoUntilUtc = visitor.DemoUntilUtc };
            db.Households.Add(person);
            foreach (var first in new[] { thisMonth, thisMonth.AddMonths(1) })
                db.ScheduleMonths.Add(new ScheduleMonth
                {
                    Id = Guid.NewGuid(), HouseholdId = person.Id, Year = first.Year, Month = first.Month, Source = "text", ImportedUtc = now,
                    Json = System.Text.Json.JsonSerializer.Serialize(DemoPay.Schedule(first.Year, first.Month, PayRules.Default, startDays, code), Payday.PaydayService.Json),
                });
            var link = new HouseholdLink { Id = Guid.NewGuid(), HouseholdAId = visitor.Id, HouseholdBId = person.Id, CreatedUtc = now };
            db.HouseholdLinks.Add(link);
            db.Friends.Add(new Friend { Id = Guid.NewGuid(), HouseholdId = visitor.Id, Name = name, LinkId = link.Id, CreatedUtc = now });
            db.Friends.Add(new Friend { Id = Guid.NewGuid(), HouseholdId = person.Id, Name = "Demo visitor", LinkId = link.Id, CreatedUtc = now });
            db.ConnectionShares.Add(new ConnectionShare
            {
                Id = Guid.NewGuid(), LinkId = link.Id, HouseholdId = person.Id, ToHouseholdId = visitor.Id, App = "flights", Status = status,
                CreatedUtc = now, AnsweredUtc = status == ShareStatus.Accepted ? now : null,
            });
            SharePets(db, visitor, person, link, name, today, now);
            DemoDays.SeedPerson(db, visitor, person, link, name, today, now);
        }
        await db.SaveChangesAsync(ct);
    }

    private static void SharePets(AppDbContext db, Household visitor, Household person, HouseholdLink link, string name, DateOnly today, DateTime now)
    {
        void Share(Guid from, Guid to, Guid pet, string level, ShareStatus status) =>
            db.ConnectionShares.Add(new ConnectionShare
            {
                Id = Guid.NewGuid(), LinkId = link.Id, HouseholdId = from, ToHouseholdId = to, App = "pets", ItemId = pet.ToString(), Level = level, Status = status,
                CreatedUtc = now, AnsweredUtc = status == ShareStatus.Accepted ? now : null,
            });
        Pet P(string pet, string species, DateOnly birthday, string? notes) =>
            new() { Id = Guid.NewGuid(), HouseholdId = person.Id, Name = pet, Species = species, Birthday = birthday, Notes = notes, CreatedUtc = now };
        if (name == "Jordan")
        {
            // The visitor's cats (seeded just before, not saved yet), shared for care.
            foreach (var cat in db.Pets.Local.Where(p => p.HouseholdId == visitor.Id && p.Species == "cat").ToList())
                Share(visitor.Id, person.Id, cat.Id, "care", ShareStatus.Accepted);
            var dog = P("Waffles", "dog", today.AddYears(-2).AddDays(-40), "Loves the park. Afraid of the vacuum.");
            db.Pets.Add(dog);
            var meds = new CareRoutine
            {
                Id = Guid.NewGuid(), HouseholdId = person.Id, Name = "Heartworm pill", Template = "meds", Repeat = RepeatKind.Monthly, Every = 1,
                Day = today.AddDays(3).Day, FlexEarly = 0, FlexLate = 0, PetIds = [dog.Id], CreatedUtc = now,
            };
            db.CareRoutines.Add(meds);
            db.CareLogs.Add(new CareLog { Id = Guid.NewGuid(), HouseholdId = person.Id, RoutineId = meds.Id, PetId = dog.Id, Kind = "care", On = today.AddDays(3).AddMonths(-1), Outcome = "done", CreatedUtc = now });
            for (var k = 0; k < 4; k++)
                db.CareLogs.Add(new CareLog { Id = Guid.NewGuid(), HouseholdId = person.Id, PetId = dog.Id, Kind = "weight", On = today.AddMonths(-2 * k).AddDays(-4), Outcome = "done", WeightGrams = 13600m - 180m * k, CreatedUtc = now });
            Share(person.Id, visitor.Id, dog.Id, "see", ShareStatus.Accepted);
        }
        else
        {
            var cat = P("Pickles", "cat", today.AddYears(-6).AddDays(75), null);
            db.Pets.Add(cat);
            Share(person.Id, visitor.Id, cat.Id, "care", ShareStatus.Requested);
        }
    }

    /// <summary>A demo copy's made-up connections: demo accounts with no login, linked to it.</summary>
    public static Task<List<Guid>> OfAsync(AppDbContext db, Guid visitorId, CancellationToken ct) =>
        (from l in db.HouseholdLinks
         where l.HouseholdAId == visitorId || l.HouseholdBId == visitorId
         let other = l.HouseholdAId == visitorId ? l.HouseholdBId : l.HouseholdAId
         join h in db.Households on other equals h.Id
         where h.DemoUntilUtc != null && !h.Users.Any()
         select h.Id).Distinct().ToListAsync(ct);
}
