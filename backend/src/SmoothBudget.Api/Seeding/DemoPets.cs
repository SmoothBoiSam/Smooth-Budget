using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Payday;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Seeding;

/// <summary>
/// The demo's made-up pets (Smooth Life plan 5.1, DECISIONS.md 340): two cats and a snake, with their routines and half a
/// year of care log, so Pets has something to show. One task is due today and one is overdue, and when a trip is coming up
/// in the next week, changing the litter falls in the middle of it, so its plan shows moving around the trip. The snake
/// was fed yesterday, so he's not to be handled until tomorrow, and his feeding guide says it's time to move up a prey
/// size (DECISIONS.md 364, 365). Nothing here is real.
/// </summary>
public static class DemoPets
{
    public static async Task SeedAsync(AppDbContext db, Household visitor, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = HomeSummaryService.TodayIn(visitor.TimeZoneId, clock);
        var id = visitor.Id;
        var created = now.AddDays(-200);

        Pet P(string name, string species, DateOnly? birthday, string? notes, int order) =>
            new() { Id = Guid.NewGuid(), HouseholdId = id, Name = name, Species = species, Birthday = birthday, Notes = notes, CreatedUtc = created.AddMinutes(order) };
        // Biscuit's birthday is a week and a half away, so it shows on the timeline.
        var biscuit = P("Biscuit", "cat", today.AddDays(10).AddYears(-4), "Hides when the carrier comes out.", 0);
        var pepper = P("Pepper", "cat", today.AddMonths(5).AddYears(-2), null, 1);
        var noodle = P("Noodle", "snake", today.AddMonths(-3).AddYears(-3), "Ball python. Eats frozen-thawed.", 2);
        db.Pets.AddRange(biscuit, pepper, noodle);

        CareRoutine R(string name, string template, RepeatKind repeat, int every, int early, int late, Guid[] pets, int order, DateOnly? anchor = null,
            int day = 1, int month = 1) =>
            new()
            {
                Id = Guid.NewGuid(), HouseholdId = id, Name = name, Template = template, Repeat = repeat, Every = every, Anchor = anchor, Day = day, Month = month,
                FlexEarly = early, FlexLate = late, PetIds = [.. pets], CreatedUtc = created.AddMinutes(10 + order),
            };
        var cats = new[] { biscuit.Id, pepper.Id };
        var scoop = R("Scoop the litter", "scoop", RepeatKind.EveryDays, 1, 0, 0, cats, 0, today.AddDays(-180));
        // The litter's next change: the middle of a trip in the next week (already seeded), so it's planned around it.
        var months = await db.ScheduleMonths.AsNoTracking().Where(m => m.HouseholdId == id).ToListAsync(ct);
        var midTrip = months.Select(PaydayService.Input).SelectMany(i => i.Flown)
            .Where(p => DateOnly.FromDateTime(p.End) >= DateOnly.FromDateTime(p.Start).AddDays(2)) // a day fully away
            .Select(p => DateOnly.FromDateTime(p.Start).AddDays(1))
            .Where(d => d > today && d <= today.AddDays(6))
            .Order().Cast<DateOnly?>().FirstOrDefault();
        var litter = R("Change the litter", "litter", RepeatKind.EveryDays, 7, 2, 1, cats, 1, midTrip ?? today.AddDays(-180 + 3));
        // Last clipped 16 days ago on a 14-day schedule: 2 days overdue.
        var nails = R("Clip nails", "nails", RepeatKind.EveryDays, 14, 4, 4, cats, 2, today.AddDays(-16));
        var feed = R("Feed", "feed", RepeatKind.AfterDone, 7, 3, 3, [noodle.Id], 3);
        var vet = R("Vet checkup", "vet", RepeatKind.Yearly, 1, 14, 14, [biscuit.Id, pepper.Id, noodle.Id], 4, day: today.AddMonths(2).Day, month: today.AddMonths(2).Month);
        db.CareRoutines.AddRange(scoop, litter, nails, feed, vet);

        CareLog L(Guid? routine, Guid? pet, string kind, DateOnly on, string outcome = "done", string? prey = null, decimal? length = null,
            decimal? grams = null, string? notes = null) =>
            new()
            {
                Id = Guid.NewGuid(), HouseholdId = id, RoutineId = routine, PetId = pet, Kind = kind, On = on, Outcome = outcome, Prey = prey,
                LengthInches = length, WeightGrams = grams, Notes = notes, CreatedUtc = now,
            };
        var logs = new List<CareLog>
        {
            // Scooped yesterday: due again today.
            L(scoop.Id, null, "care", today.AddDays(-1)),
            L(scoop.Id, null, "care", today.AddDays(-2)),
            L(litter.Id, null, "care", Repeat.FixedOnOrAfter(RecurrenceRule.EveryDays(7, litter.Anchor!.Value), today.AddDays(-7))),
            L(nails.Id, null, "care", today.AddDays(-16)),
            L(vet.Id, null, "care", today.AddMonths(2).AddYears(-1), notes: "All three healthy."),
        };

        // Noodle: fed every week or so for half a year (most recently yesterday), one refusal (tried again three days later),
        // sheds every six weeks or so with a growing length, and a weight each month.
        var fed = today.AddDays(-1);
        for (var k = 0; k < 26; k++)
        {
            var prey = k < 10 ? "medium rat" : "small rat";
            if (k == 9)
            {
                logs.Add(L(feed.Id, noodle.Id, "care", fed, prey: prey));
                logs.Add(L(feed.Id, noodle.Id, "care", fed.AddDays(-3), "refused", prey, notes: "In blue, before a shed."));
                fed = fed.AddDays(-10);
                continue;
            }
            logs.Add(L(feed.Id, noodle.Id, "care", fed, prey: prey));
            fed = fed.AddDays(-7);
        }
        int[] shedDaysAgo = [62, 104, 150, 189, 236];
        for (var k = 0; k < shedDaysAgo.Length; k++)
            logs.Add(L(null, noodle.Id, "shed", today.AddDays(-shedDaysAgo[k]), length: 41.5m - 1.5m * k, notes: k == 0 ? "One piece." : null));
        for (var k = 0; k < 6; k++)
        {
            var on = today.AddMonths(-k).AddDays(-3);
            logs.Add(L(null, noodle.Id, "weight", on, grams: 1180m - 35m * k));
            logs.Add(L(null, biscuit.Id, "weight", on, grams: 4630m - 20m * (k % 3)));
            logs.Add(L(null, pepper.Id, "weight", on, grams: 3720m + 30m * (5 - k) / 5));
        }
        db.CareLogs.AddRange(logs);

        // His feeding guide: at three and a bit, and past 1,100 g, he fits the large rat row, a size up from his last feed.
        FeedingGuideRow G(int sort, decimal? ageFrom, decimal? ageTo, decimal? weightFrom, decimal? weightTo, string prey, string preyWeight, int from, int to) =>
            new()
            {
                Id = Guid.NewGuid(), HouseholdId = id, PetId = noodle.Id, Sort = sort, AgeFrom = ageFrom, AgeTo = ageTo, WeightFrom = weightFrom, WeightTo = weightTo,
                Prey = prey, PreyWeight = preyWeight, EveryFrom = from, EveryTo = to, CreatedUtc = now,
            };
        db.FeedingGuideRows.AddRange(
            G(0, 0, 3, null, 100, "Rat pup", "10–20 g", 5, 7),
            G(1, 3, 12, 100, 500, "Small rat", "25–45 g", 7, 10),
            G(2, 12, 30, 500, 1100, "Medium rat", "70–110 g", 10, 14),
            G(3, 30, null, 1100, null, "Large rat", "120–200 g", 14, 21));
    }
}
