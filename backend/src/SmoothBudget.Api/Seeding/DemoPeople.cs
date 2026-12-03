using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Api.Seeding;

/// <summary>
/// The demo's made-up connections (Smooth Life plan 4.6, DECISIONS.md 336), so People and sharing have something to show.
/// Each demo copy gets two made-up accounts of its own, linked only to it, with their own invented trips: Jordan already
/// shares trips (they show on Today), and Riley has asked to (a request to accept or decline). They have no login, expire
/// with the copy, and are deleted with it. Nothing about them is real.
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
        }
        await db.SaveChangesAsync(ct);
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
