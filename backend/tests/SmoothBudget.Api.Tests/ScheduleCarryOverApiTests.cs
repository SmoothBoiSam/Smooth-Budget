using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Payday;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Api.Tests;

/// <summary>A trip across the end of a month is in both months' schedules (DECISIONS.md 460). Everything is invented.</summary>
public class ScheduleCarryOverApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static DutyDay Day(DateOnly d) => new(d, new(8, 0), new(16, 0), 120, 150, 252, 480, [new ScheduleLeg(1, "1234", "AAA", "BBB", new(9, 0), new(11, 0), 120, 150, false)]);

    [Fact]
    public async Task The_schedule_page_shows_each_months_part_and_marks_it_in_both()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
        var c = app.CreateClient();
        var me = await (await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json))
            .Content.ReadFromJsonAsync<MeResponse>(Json);
        // Nov 29 – Dec 1, in November's schedule and December's.
        var trip = new Pairing("T100 11/29", "T100", new DateTime(2026, 11, 29, 8, 0, 0), 360, 756, 3_360, [Day(new(2026, 11, 29)), Day(new(2026, 11, 30)), Day(new(2026, 12, 1))]);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var month in new[] { 11, 12 })
                db.ScheduleMonths.Add(new ScheduleMonth
                {
                    Id = Guid.NewGuid(), HouseholdId = me!.HouseholdId, Year = 2026, Month = month, Source = "text", ImportedUtc = DateTime.UtcNow,
                    Json = JsonSerializer.Serialize(new ParsedSchedule(2026, month, "text", [], [trip], [], []), PaydayService.Json),
                });
            await db.SaveChangesAsync();
        }

        async Task<(TripDto Nov, TripDto Dec, int NovCredit, int DecCredit)> PageAsync()
        {
            var months = (await c.GetFromJsonAsync<List<ScheduleMonthDto>>("/api/payday/schedule", Json))!;
            var nov = months.Single(m => m.Month == 11);
            var dec = months.Single(m => m.Month == 12);
            return (nov.Trips.Single(), dec.Trips.Single(), nov.CreditMinutes, dec.CreditMinutes);
        }

        var page = await PageAsync();
        Assert.Equal((504, 252), (page.Nov.CreditMinutes, page.Dec.CreditMinutes)); // two days in November, one in December
        Assert.Equal((504, 252), (page.NovCredit, page.DecCredit));
        Assert.Equal("Only this month's days are counted here. Dec 1 is paid with December.", page.Nov.Note);
        Assert.Equal("Only this month's days are counted here. Nov 29–Nov 30 are paid with November.", page.Dec.Note);

        // Dropped in November, it's dropped in December too; brought back in December, it's back in both.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/payday/schedule/2026/11", new ScheduleChoicesRequest(false, [], [], [trip.Key]), Json)).StatusCode);
        page = await PageAsync();
        Assert.Equal((true, true), (page.Nov.Dropped, page.Dec.Dropped));
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/payday/schedule/2026/12", new ScheduleChoicesRequest(false, [trip.Key], [], []), Json)).StatusCode);
        page = await PageAsync();
        Assert.Equal((false, false, true, true), (page.Nov.Dropped, page.Dec.Dropped, page.Nov.Overtime, page.Dec.Overtime));
    }
}
