using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Flights;
using SmoothBudget.Api.Life;
using SmoothBudget.Core.Tests;
using SmoothBudget.Tests.Shared;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// The commute planner (plan 5.4, L10, DECISIONS.md 416), on a made-up agency's schedule and live feed, never RTD itself.
/// The trip is PayFixtures' T1001: report Thursday 2027-02-04 at 12:15 for 1101 out of DEN, back at DEN Sunday 02-07 with
/// release at 12:06. Trains leave Alpha every 15 minutes from 04:13 on weekdays, Bravo 10 minutes later, at the airport 30
/// minutes after Alpha; back from the airport every 30 minutes on weekends, at Bravo 20 minutes later.
/// </summary>
public class CommuteApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private async Task<(HttpClient C, Guid Household, string Endpoint)> UserAsync(DateTimeOffset now, bool load = true)
    {
        app.Clock.SetUtcNow(now);
        app.Transit.Live = MadeUpTransit.Feed();
        app.Services.GetRequiredService<TransitCache>().Live = null;
        if (load)
            using (var scope = app.Services.CreateScope())
                await scope.ServiceProvider.GetRequiredService<CommuteService>().RefreshAsync(true, default);
        var c = app.CreateClient();
        await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(PayFixtures.Text));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "schedule.txt");
        form.Add(new StringContent("true"), "confirm");
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/payday/schedule", form)).StatusCode);
        var endpoint = $"https://fcm.googleapis.com/fcm/send/test-{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/push/subscribe", new { endpoint, keys = new { p256dh = "k", auth = "a" } }, Json)).StatusCode);
        return (c, (await c.GetFromJsonAsync<MeResponse>("/api/auth/me", Json))!.HouseholdId, endpoint);
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient c, string? station, int toStation = 10, int beforeReport = 20, int afterRelease = 30) =>
        c.PutAsJsonAsync("/api/flights/commute", new CommuteSettingsRequest(station, toStation, beforeReport, afterRelease, true), Json);

    private static Task<CommutePlanDto?> PlanAsync(HttpClient c) =>
        c.GetFromJsonAsync<CommutePlanDto>($"/api/flights/commute/trip?year=2027&month=2&key={Uri.EscapeDataString("T1001 02/04")}", Json);

    private async Task<int> RemindAsync(Guid household, DateTimeOffset at)
    {
        app.Clock.SetUtcNow(at);
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CommuteService>().RemindAsync(household, default);
    }

    [Fact]
    public async Task Settings_pick_a_station_from_the_schedule_and_never_the_airport()
    {
        var (c, _, _) = await UserAsync(new DateTimeOffset(2027, 2, 1, 15, 0, 0, TimeSpan.Zero));
        var s = (await c.GetFromJsonAsync<CommuteSettingsDto>("/api/flights/commute", Json))!;
        Assert.Equal(["Alpha Station", "Bravo Station"], s.Stations.Select(x => x.Name));
        Assert.Equal(("RTD", "Airport Station", new DateOnly(2027, 12, 31)), (s.Agency, s.AirportName, s.ScheduleUntil!.Value));
        Assert.Null(s.StationId);
        var none = await c.GetAsync($"/api/flights/commute/trip?year=2027&month=2&key={Uri.EscapeDataString("T1001 02/04")}");
        Assert.Equal(HttpStatusCode.NoContent, none.StatusCode); // no station yet: nothing to plan

        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(c, "300")).StatusCode); // the airport itself
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(c, "999")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(c, "200", toStation: 200)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SaveAsync(c, "200")).StatusCode);
        s = (await c.GetFromJsonAsync<CommuteSettingsDto>("/api/flights/commute", Json))!;
        Assert.Equal(("200", "Bravo Station", 10, 20, 30, true), (s.StationId, s.StationName, s.MinutesToStation, s.MinutesBeforeReport, s.MinutesAfterRelease, s.ShowBackup));

        // Asked again within the day, the agency isn't; forced, it answers "not changed" and nothing is read again.
        using var scope = app.Services.CreateScope();
        var commute = scope.ServiceProvider.GetRequiredService<CommuteService>();
        Assert.False(await commute.RefreshAsync(false, default));
        Assert.False(await commute.RefreshAsync(true, default));
    }

    [Fact]
    public async Task A_late_train_keeps_your_leave_by_and_says_how_late_it_is()
    {
        // Thursday 10:45: your 11:23 from Bravo is running 20 minutes late. Late trains often catch up, so you still leave by
        // 11:13 for it (DECISIONS.md 465); only a cancelled train moves you to another.
        var (c, _, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 17, 45, 0, TimeSpan.Zero));
        Assert.Equal(HttpStatusCode.NoContent, (await SaveAsync(c, "200")).StatusCode);
        app.Transit.Live = MadeUpTransit.Feed(new MadeUpTransit.Update(MadeUpTransit.Out("11:13"), "20270204", Delay: 1200));
        app.Services.GetRequiredService<TransitCache>().Live = null;
        var o = (await PlanAsync(c))!.Out!;
        Assert.Equal(("11:13", "11:23", "20 min late", (string?)null), (o.LeaveBy, o.Train.ScheduledDeparts, o.Train.Status, o.Change));
    }

    [Fact]
    public async Task A_trip_shows_when_to_leave_which_train_a_backup_and_the_ride_home()
    {
        var (c, _, _) = await UserAsync(new DateTimeOffset(2027, 2, 1, 15, 0, 0, TimeSpan.Zero));
        Assert.Equal(HttpStatusCode.NoContent, (await SaveAsync(c, "200")).StatusCode);

        // Report 12:15: at the airport by 11:55, so the 11:23 from Bravo (there 11:43); leave home 10 minutes before it.
        var plan = (await PlanAsync(c))!;
        var o = plan.Out!;
        Assert.Equal((new DateOnly(2027, 2, 4), "11:13", "11:23", "11:43", "Bravo Station", "11:08", "11:55", "12:15"),
            (o.Date, o.LeaveBy, o.Train.Departs, o.Train.Arrives, o.Train.From, o.Backup!.Departs, o.ArriveBy, o.Report));
        Assert.Null(o.Change);
        Assert.Null(o.Train.Status); // days away: the schedule alone
        Assert.Equal("Leave by 11:13 · Catch the 11:23 A Line at Bravo Station · At DEN 11:43 · Report 12:15", CommuteService.Line(plan));
        // Sunday, released at 12:06 and 30 minutes to the train: the 13:00 weekend train, at Bravo 13:20, home about 13:30.
        Assert.Equal(("12:06", "13:00", "13:20", "13:30"), (plan.Home!.Release, plan.Home.Train.Departs, plan.Home.Train.Arrives, plan.Home.Home));

        // Flights home: "Leave by" comes from the train now.
        var home = (await c.GetFromJsonAsync<FlightsHomeDto>("/api/flights", Json))!;
        Assert.Equal("11:13", home.LeaveBy);
        Assert.Equal("11:23", home.Commute!.Out!.Train.Departs);

        // Days: a short Commute block before the trip, and one block home from release to the train getting you there.
        var items = (await c.GetFromJsonAsync<TimelinePage>("/api/timeline?from=2027-02-04&to=2027-02-07", Json))!.Items.Where(i => i.Kind == "commute").ToList();
        Assert.Equal([("Commute", "2027-02-04 11:13", "2027-02-04 12:15"), ("Commute home", "2027-02-07 12:06", "2027-02-07 13:30")],
            items.Select(i => (i.Title, i.Start.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), i.End!.Value.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture))));
        Assert.Equal("Catch the 11:23 A Line at Bravo Station", items[0].Detail);
        Assert.Equal("Released 12:06, the 13:00 A Line from Airport Station, home about 13:30", items[1].Detail);
        Assert.Contains("T1001", Uri.UnescapeDataString(items[0].Link));
    }

    [Fact]
    public async Task Reminders_come_the_evening_before_and_before_you_leave_with_the_next_train_when_yours_is_cancelled()
    {
        var (c, household, endpoint) = await UserAsync(new DateTimeOffset(2027, 2, 3, 20, 0, 0, TimeSpan.Zero));
        Assert.Equal(HttpStatusCode.NoContent, (await SaveAsync(c, "200")).StatusCode);
        List<SmoothBudget.Api.Notifications.PushMessage> Sent() => app.Push.Sent.Where(p => p.Endpoint == endpoint && p.Message.Tag == "commute").Select(p => p.Message).ToList();

        // Wednesday 18:30 in Denver: not yet. 19:05: once.
        Assert.Equal(0, await RemindAsync(household, new DateTimeOffset(2027, 2, 4, 1, 30, 0, TimeSpan.Zero)));
        Assert.Equal(1, await RemindAsync(household, new DateTimeOffset(2027, 2, 4, 2, 5, 0, TimeSpan.Zero)));
        Assert.Equal(0, await RemindAsync(household, new DateTimeOffset(2027, 2, 4, 2, 6, 0, TimeSpan.Zero)));
        Assert.Equal(("Tomorrow's commute", "Leave by 11:13 for the 11:23 A Line at Bravo Station. At DEN 11:43, report 12:15. Backup: the 11:08."),
            (Sent()[0].Title, Sent()[0].Body));

        // Thursday 10:45: your 11:23 (11:13 from Alpha) is cancelled in the live feed. The next option, then the time to leave.
        app.Transit.Live = MadeUpTransit.Feed(new MadeUpTransit.Update(MadeUpTransit.Out("11:13"), "20270204", Cancelled: true),
            new MadeUpTransit.Update(MadeUpTransit.Out("10:58"), "20270204", Stops: new MadeUpTransit.Stop(Seq: 1, DepartureDelay: 0)));
        app.Services.GetRequiredService<TransitCache>().Live = null;
        Assert.Equal(2, await RemindAsync(household, new DateTimeOffset(2027, 2, 4, 17, 45, 0, TimeSpan.Zero)));
        Assert.Equal(0, await RemindAsync(household, new DateTimeOffset(2027, 2, 4, 17, 46, 0, TimeSpan.Zero)));
        var sent = Sent();
        Assert.Equal(("Your train changed", "Your 11:23 A Line is cancelled. Catch the 11:08 instead: leave by 10:58."), (sent[1].Title, sent[1].Body));
        Assert.Equal(("Leave by 10:58", "For the 11:08 A Line at Bravo Station (on time). Report 12:15."), (sent[2].Title, sent[2].Body));

        var plan = (await PlanAsync(c))!;
        Assert.Equal(("10:58", "11:08", "On time", "Your 11:23 A Line is cancelled."), (plan.Out!.LeaveBy, plan.Out.Train.Departs, plan.Out.Train.Status, plan.Out.Change));

        // Commute reminders can be turned off like any other.
        Assert.Contains((await c.GetFromJsonAsync<List<SmoothBudget.Api.Notifications.NotificationTypeDto>>("/api/push/types", Json))!, t => t.Id == "commute");
    }

    [Fact]
    public async Task Without_the_schedule_the_trip_says_so_and_a_station_cant_be_saved()
    {
        await using var fresh = new TestApp();
        fresh.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 1, 15, 0, 0, TimeSpan.Zero));
        var c = fresh.CreateClient();
        await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        var s = (await c.GetFromJsonAsync<CommuteSettingsDto>("/api/flights/commute", Json))!;
        Assert.Empty(s.Stations);
        Assert.Null(s.ScheduleFetchedUtc);
        var res = await SaveAsync(c, "200");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("aren't loaded yet", await res.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await SaveAsync(c, null)).StatusCode); // minutes alone are fine
    }

    [Fact]
    public async Task The_demo_rides_the_train_from_the_last_stop_before_the_airport()
    {
        await UserAsync(new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero)); // loads the made-up schedule
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/auth/demo", null)).StatusCode);
        var s = (await c.GetFromJsonAsync<CommuteSettingsDto>("/api/flights/commute", Json))!;
        Assert.Equal(("200", "Bravo Station", 10), (s.StationId, s.StationName, s.MinutesToStation));
        var home = (await c.GetFromJsonAsync<FlightsHomeDto>("/api/flights", Json))!;
        Assert.NotNull(home.Next);
        Assert.NotNull(home.Commute?.Out);
        Assert.Equal(home.Commute!.Out!.LeaveBy, home.LeaveBy);
        var items = (await c.GetFromJsonAsync<TimelinePage>("/api/timeline?from=2027-01-10&to=2027-02-08", Json))!.Items;
        Assert.Contains(items, i => i.Kind == "commute" && i.Title == "Commute");
    }

    private sealed record TimelinePage(List<TimelineItem> Items);
}
