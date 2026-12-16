using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Days;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Notifications;
using SmoothBudget.Api.Quests;
using SmoothBudget.Core.Pay;
using SmoothBudget.Core.Tests;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// L9 (DECISIONS.md 423): notifications grouped by app with a switch for each, to-dos and events, quiet while on duty, and
/// Home's app order. The trip is PayFixtures' T1001: report Thursday 2027-02-04 at 12:15, back Sunday 02-07 at 12:06;
/// the 3rd and the 8th are days off. Denver is UTC-7 in February.
/// </summary>
public class NotificationAppsApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static DateTimeOffset Denver(int day, int hour, int minute = 0) => new(2027, 2, day, hour, minute, 0, TimeSpan.FromHours(-7));

    private async Task<(HttpClient C, Guid Household, string Endpoint)> UserAsync(bool schedule = true)
    {
        app.Clock.SetUtcNow(Denver(1, 9));
        var c = app.CreateClient();
        await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        if (schedule)
        {
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(Encoding.UTF8.GetBytes(PayFixtures.Text));
            file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            form.Add(file, "file", "schedule.txt");
            form.Add(new StringContent("true"), "confirm");
            Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/payday/schedule", form)).StatusCode);
        }
        var endpoint = $"https://fcm.googleapis.com/fcm/send/test-{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/push/subscribe", new { endpoint, keys = new { p256dh = "k", auth = "a" } }, Json)).StatusCode);
        return (c, (await c.GetFromJsonAsync<MeResponse>("/api/auth/me", Json))!.HouseholdId, endpoint);
    }

    private async Task<List<PushMessage>> CheckAt(Guid household, string endpoint, DateTimeOffset at)
    {
        app.Clock.SetUtcNow(at);
        var before = app.Push.Sent.Count(s => s.Endpoint == endpoint);
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<NotificationService>().CheckAsync(household);
        return app.Push.Sent.Where(s => s.Endpoint == endpoint).Skip(before).Select(s => s.Message).ToList();
    }

    private static async Task TodoAsync(HttpClient c, string title, DateOnly due) =>
        Assert.True((await c.PostAsJsonAsync("/api/quests/todos", new TodoRequest(title, null, due, "none"), Json)).IsSuccessStatusCode);

    [Fact]
    public async Task To_dos_due_today_come_once_a_day_and_wait_while_you_are_on_duty()
    {
        var (c, household, endpoint) = await UserAsync();
        await TodoAsync(c, "Return the library books", new DateOnly(2027, 2, 3));
        await TodoAsync(c, "Call the vet", new DateOnly(2027, 2, 4));

        // A day off: today's to-do, once.
        var off = Assert.Single(await CheckAt(household, endpoint, Denver(3, 15)), m => m.Tag == "todos");
        Assert.Equal(("A to-do for today", "Return the library books."), (off.Title, off.Body));
        Assert.DoesNotContain(await CheckAt(household, endpoint, Denver(3, 17)), m => m.Tag == "todos");

        // Reported at 12:15 on the 4th: nothing but Flights' until release, so the 4th's push waits.
        Assert.DoesNotContain(await CheckAt(household, endpoint, Denver(4, 13)), m => m.Tag == "todos");
        using (var scope = app.Services.CreateScope())
        {
            var notes = scope.ServiceProvider.GetRequiredService<NotificationService>();
            Assert.True(await notes.OnDutyAsync(household, default));
            Assert.False(await notes.SendEventAsync(household, "events", $"duty-test:{Guid.NewGuid():N}", new PushMessage("Lunch", "At 13:30.", "#/days", "e"), default));
            Assert.True(await notes.SendEventAsync(household, "tail", $"duty-test:{Guid.NewGuid():N}", new PushMessage("Tail changed", "Now N123AB.", "#/flights", "tail"), default));
        }

        // Home again on the 8th: what's still to do comes then, the one from the trip included.
        var after = Assert.Single(await CheckAt(household, endpoint, Denver(8, 9)), m => m.Tag == "todos");
        Assert.Equal("2 to-dos for today", after.Title);
        Assert.Contains("Call the vet", after.Body);
        using (var scope = app.Services.CreateScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<NotificationService>().OnDutyAsync(household, default));
    }

    [Fact]
    public async Task An_app_switch_turns_off_all_its_kinds_and_keeps_their_own_switches()
    {
        var (c, household, endpoint) = await UserAsync(schedule: false);
        await TodoAsync(c, "Water the plants", new DateOnly(2027, 2, 3));

        var types = (await c.GetFromJsonAsync<List<NotificationTypeDto>>("/api/push/types", Json))!;
        Assert.Equal(["budget", "pets", "days", "flights", "quests"], types.Select(t => t.App).Distinct());
        Assert.Equal("quests", types.Single(t => t.Id == "todos").App);
        Assert.All((await c.GetFromJsonAsync<List<NotificationAppDto>>("/api/push/apps", Json))!, a => Assert.True(a.On));

        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/push/apps/quests", new NotificationTypeRequest(false), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PutAsJsonAsync("/api/push/apps/nope", new NotificationTypeRequest(false), Json)).StatusCode);
        Assert.False((await c.GetFromJsonAsync<List<NotificationAppDto>>("/api/push/apps", Json))!.Single(a => a.Id == "quests").On);
        Assert.True((await c.GetFromJsonAsync<List<NotificationTypeDto>>("/api/push/types", Json))!.Single(t => t.Id == "todos").On);
        Assert.DoesNotContain(await CheckAt(household, endpoint, Denver(3, 10)), m => m.Tag == "todos");

        // Back on: what's still true comes, since nothing was logged while it was off.
        await c.PutAsJsonAsync("/api/push/apps/quests", new NotificationTypeRequest(true), Json);
        Assert.Single(await CheckAt(household, endpoint, Denver(3, 11)), m => m.Tag == "todos");
    }

    [Fact]
    public async Task An_event_with_a_time_buzzes_about_half_an_hour_before_once()
    {
        var (c, household, endpoint) = await UserAsync(schedule: false);
        var res = await c.PostAsJsonAsync("/api/days/events",
            new EventRequest("Dentist", new(2027, 2, 3, 14, 0, 0), new(2027, 2, 3, 15, 0, 0), false, "Main St clinic", null, "none", null, false, false), Json);
        Assert.True(res.IsSuccessStatusCode);

        Assert.DoesNotContain(await CheckAt(household, endpoint, Denver(3, 13)), m => m.Title == "Dentist"); // an hour out
        var soon = Assert.Single(await CheckAt(household, endpoint, Denver(3, 13, 30)), m => m.Title == "Dentist");
        Assert.Equal("At 14:00, Main St clinic.", soon.Body);
        Assert.DoesNotContain(await CheckAt(household, endpoint, Denver(3, 13, 50)), m => m.Title == "Dentist");
    }

    [Fact]
    public async Task Home_keeps_your_order_of_apps_and_the_ones_you_hid()
    {
        var (c, _, _) = await UserAsync(schedule: false);
        var start = (await c.GetFromJsonAsync<HomeAppsDto>("/api/home/apps", Json))!;
        Assert.Equal(["budget", "pets", "days", "flights"], start.Order);
        Assert.Empty(start.Hidden);

        // An order that leaves an app out puts it after the rest.
        var saved = await (await c.PutAsJsonAsync("/api/home/apps", new HomeAppsDto(["flights", "days"], ["pets"]), Json)).Content.ReadFromJsonAsync<HomeAppsDto>(Json);
        Assert.Equal(["flights", "days", "budget", "pets"], saved!.Order);
        Assert.Equal(["pets"], (await c.GetFromJsonAsync<HomeAppsDto>("/api/home/apps", Json))!.Hidden);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/home/apps", new HomeAppsDto(["quests"], []), Json)).StatusCode);
    }

    [Theory]
    [InlineData("2027-02-04 11:30", true)]  // an hour's slack before report
    [InlineData("2027-02-04 11:00", false)]
    [InlineData("2027-02-04 21:30", true)]  // released 20:45, an hour's slack after
    [InlineData("2027-02-04 22:00", false)] // the hotel night isn't duty
    public void Duty_is_report_to_release_with_an_hour_each_side(string now, bool onDuty)
    {
        var day = new DutyDay(new DateOnly(2027, 2, 4), new TimeOnly(12, 15), new TimeOnly(20, 45), 300, 300, 300, 510, []);
        Assert.Equal(onDuty, NotificationService.InDuty(day, DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
    }
}
