using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Days;
using SmoothBudget.Api.Life;
using SmoothBudget.Api.Pets;
using SmoothBudget.Api.Shared;
using SmoothBudget.Core.Pay;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Smooth Days L3a (plan 5.2, DECISIONS.md 370-372): your own events, with repeats, on the timeline; Away events that
/// pet care plans around; and a calendar shared with a linked person, never its private events. Everything is invented.
/// </summary>
public class DaysApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private sealed record TimelineDto(DateOnly From, DateOnly To, DateOnly Today, List<TimelineItem> Items);

    private async Task<(HttpClient C, Guid HouseholdId)> UserAsync(string name)
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero)); // Fri Nov 20, noon in Denver
        var c = app.CreateClient();
        var me = await (await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json))
            .Content.ReadFromJsonAsync<MeResponse>(Json);
        await c.PutAsJsonAsync("/api/shared/name", new SetNameRequest(name), Json);
        return (c, me!.HouseholdId);
    }

    private static EventRequest At(string title, DateTime start, DateTime end, string repeat = "none", DateOnly? until = null, bool isPrivate = false, string? place = null) =>
        new(title, start, end, false, place, null, repeat, until, false, isPrivate);

    private static EventRequest AllDay(string title, DateOnly first, DateOnly last, bool away = false) =>
        new(title, first.ToDateTime(TimeOnly.MinValue), last.ToDateTime(TimeOnly.MinValue), true, null, null, "none", null, away, false);

    private static async Task<EventDto> AddAsync(HttpClient c, EventRequest req)
    {
        var res = await c.PostAsJsonAsync("/api/days/events", req, Json);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<EventDto>(Json))!;
    }

    private static async Task<List<TimelineItem>> TimelineAsync(HttpClient c, string from = "2026-11-20", string to = "2026-12-31") =>
        (await c.GetFromJsonAsync<TimelineDto>($"/api/timeline?from={from}&to={to}", Json))!.Items;

    [Fact]
    public async Task Events_repeat_on_the_timeline_and_a_change_changes_every_one()
    {
        var (c, _) = await UserAsync("Alex");
        var weekly = await AddAsync(c, At("Pottery class", new(2026, 11, 24, 18, 30, 0), new(2026, 11, 24, 20, 0, 0), "weekly", new DateOnly(2026, 12, 15), place: "Arts center"));
        var monthly = await AddAsync(c, At("Rent check", new(2026, 10, 31, 9, 0, 0), new(2026, 10, 31, 9, 30, 0), "monthly"));
        await AddAsync(c, AllDay("Long weekend", new(2026, 11, 27), new(2026, 11, 29)));

        var items = await TimelineAsync(c);
        // Weekly from its first day, through the last day it may start.
        Assert.Equal(
            [new DateTime(2026, 11, 24, 18, 30, 0), new(2026, 12, 1, 18, 30, 0), new(2026, 12, 8, 18, 30, 0), new(2026, 12, 15, 18, 30, 0)],
            items.Where(i => i.Title == "Pottery class").Select(i => i.Start));
        Assert.All(items.Where(i => i.Title == "Pottery class"), i =>
        {
            Assert.Equal(("days", "event", "Arts center", $"#/days/event/{weekly.Id}"), (i.Source, i.Kind, i.Detail, i.Link));
            Assert.Equal(i.Start.AddMinutes(90), i.End);
        });
        // The 31st falls on each month's last day when the month is shorter.
        Assert.Equal([new DateTime(2026, 11, 30, 9, 0, 0), new(2026, 12, 31, 9, 0, 0)], items.Where(i => i.Title == "Rent check").Select(i => i.Start));
        // Several whole days: one item, to its last day.
        var weekend = Assert.Single(items, i => i.Title == "Long weekend");
        Assert.Equal((true, new DateTime(2026, 11, 27), (DateTime?)new DateTime(2026, 11, 29)), (weekend.AllDay, weekend.Start, weekend.End));

        // A change is to every repeat of it.
        var res = await c.PutAsJsonAsync($"/api/days/events/{monthly.Id}", At("Rent", new(2026, 10, 31, 9, 0, 0), new(2026, 10, 31, 9, 30, 0), "monthly"), Json);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        items = await TimelineAsync(c);
        Assert.Equal(2, items.Count(i => i.Title == "Rent"));
        Assert.DoesNotContain(items, i => i.Title == "Rent check");
        Assert.Equal("Rent", (await c.GetFromJsonAsync<EventDto>($"/api/days/events/{monthly.Id}", Json))!.Title);

        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/days/events/{weekly.Id}")).StatusCode);
        Assert.DoesNotContain(await TimelineAsync(c), i => i.Title == "Pottery class");

        // Someone else's event isn't there for you.
        var (other, _) = await UserAsync("Blair");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/days/events/{monthly.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/api/days/events/{monthly.Id}", At("Mine now", new(2026, 12, 1, 9, 0, 0), new(2026, 12, 1, 10, 0, 0)), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/days/events/{monthly.Id}")).StatusCode);
    }

    [Theory]
    [InlineData("", 9, 10, "none", "Give it a name.")]
    [InlineData("Late", 10, 9, "none", "It can’t end before it starts.")]
    [InlineData("Twice a day", 9, 10, "hourly", "Pick how it repeats.")]
    public async Task A_bad_event_is_refused_with_what_to_fix(string title, int fromHour, int toHour, string repeat, string problem)
    {
        var (c, _) = await UserAsync("Alex");
        var res = await c.PostAsJsonAsync("/api/days/events", At(title, new(2026, 12, 1, fromHour, 0, 0), new(2026, 12, 1, toHour, 0, 0), repeat), Json);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains(problem, await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_repeat_cant_outlast_the_time_between_its_repeats()
    {
        var (c, _) = await UserAsync("Alex");
        var res = await c.PostAsJsonAsync("/api/days/events", new EventRequest("Camp", new(2026, 12, 1, 0, 0, 0), new(2026, 12, 2, 0, 0, 0), true, null, null, "daily", null, false, false), Json);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("longer than the time between its repeats", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_away_event_moves_pet_care_like_a_trip()
    {
        var (c, _) = await UserAsync("Alex");
        var cat = (await (await c.PostAsJsonAsync("/api/pets/pets", new PetRequest("Mochi", "cat", null, null), Json)).Content.ReadFromJsonAsync<PetsOverview>(Json))!
            .Pets.Single().Id;
        // Every 7 days from Nov 1, with no flex: the next one is Sunday Nov 22.
        await c.PostAsJsonAsync("/api/pets/routines",
            new RoutineRequest("Change the litter", "litter", RepeatKind.EveryDays, 7, new DateOnly(2026, 11, 1), null, 1, 1, 0, 0, [cat], new DateOnly(2026, 11, 15)), Json);
        async Task<CarePlan> NextAsync() => (await c.GetFromJsonAsync<PetsOverview>("/api/pets", Json))!.Routines.Single().Next;
        Assert.Equal((PlanFit.Home, (DateOnly?)new DateOnly(2026, 11, 22)), ((await NextAsync()).Fit, (await NextAsync()).Planned));

        var away = await AddAsync(c, AllDay("Weekend away", new(2026, 11, 21), new(2026, 11, 23), away: true));
        var next = await NextAsync();
        Assert.Equal(PlanFit.Outside, next.Fit);
        Assert.NotEqual(new DateOnly(2026, 11, 22), next.Planned);
        // And it's on the before-a-trip list, to hand to someone (DECISIONS.md 369).
        Assert.Contains((await c.GetFromJsonAsync<PetsOverview>("/api/pets", Json))!.Away!, a => a.Name == "Change the litter" && a.Days.Contains(new DateOnly(2026, 11, 22)));
        // On the timeline it's an away day.
        Assert.Equal("away", Assert.Single(await TimelineAsync(c), i => i.Title == "Weekend away").Kind);

        // Not away after all: back to the usual day.
        await c.PutAsJsonAsync($"/api/days/events/{away.Id}", AllDay("Weekend away", new(2026, 11, 21), new(2026, 11, 23)), Json);
        Assert.Equal((PlanFit.Home, (DateOnly?)new DateOnly(2026, 11, 22)), ((await NextAsync()).Fit, (await NextAsync()).Planned));
    }

    [Fact]
    public async Task A_shared_calendar_shows_once_accepted_and_never_its_private_events()
    {
        var (alex, _) = await UserAsync("Alex");
        await AddAsync(alex, At("Book club", new(2026, 11, 25, 19, 0, 0), new(2026, 11, 25, 20, 30, 0), place: "Library"));
        await AddAsync(alex, At("Doctor", new(2026, 11, 26, 9, 0, 0), new(2026, 11, 26, 9, 30, 0), isPrivate: true));

        // Link Blair.
        var friend = (await (await alex.PostAsJsonAsync("/api/shared/friends", new SetNameRequest("Blair"), Json)).Content.ReadFromJsonAsync<FriendDto>(Json))!;
        var invite = (await (await alex.PostAsJsonAsync($"/api/shared/friends/{friend.Id}/invite", new { }, Json)).Content.ReadFromJsonAsync<InviteCreatedDto>(Json))!;
        var blair = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await blair.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1", invite.Token, "Blair"), Json)).StatusCode);
        var alexForBlair = (await blair.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends.Single(f => f.Name == "Alex").Id;

        Assert.DoesNotContain(await TimelineAsync(blair), i => i.Title is "Book club" or "Doctor");
        Assert.True((await alex.PutAsJsonAsync($"/api/shared/friends/{friend.Id}/sharing/days", new ShareOnRequest(true), Json)).IsSuccessStatusCode);
        // Asked, not yet accepted: still nothing.
        Assert.DoesNotContain(await TimelineAsync(blair), i => i.Title is "Book club" or "Doctor");
        Assert.True((await blair.PostAsJsonAsync($"/api/shared/friends/{alexForBlair}/sharing/days/answer", new ShareAnswerRequest(true), Json)).IsSuccessStatusCode);

        var items = await TimelineAsync(blair);
        var club = Assert.Single(items, i => i.Title == "Book club");
        Assert.Equal(("people", "Alex", "Library", $"#/friends/{alexForBlair}"), (club.Source, club.SharedBy, club.Detail, club.Link));
        Assert.DoesNotContain(items, i => i.Title == "Doctor");
        Assert.Contains(await TimelineAsync(alex), i => i.Title == "Doctor"); // still yours
        // And Blair can't open or change Alex's event.
        Assert.Equal(HttpStatusCode.NotFound, (await blair.GetAsync($"/api/days/events/{club.SourceId.Split(':')[2]}")).StatusCode);

        // Stopped sharing: gone at once.
        await alex.PutAsJsonAsync($"/api/shared/friends/{friend.Id}/sharing/days", new ShareOnRequest(false), Json);
        Assert.DoesNotContain(await TimelineAsync(blair), i => i.Title == "Book club");
    }

    [Fact]
    public async Task The_demo_has_events_and_jordans_calendar_without_their_private_one()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/auth/demo", null)).StatusCode);
        var items = await TimelineAsync(c, "2026-11-20", "2026-12-20");
        Assert.True(items.Count(i => i.Title == "Pottery class") >= 4);
        Assert.Contains(items, i => i.Title == "Weekend at the lake" && i.Kind == "away");
        Assert.Contains(items, i => i.Title == "Housewarming" && i.SharedBy == "Jordan");
        Assert.DoesNotContain(items, i => i.Title == "Checkup");
    }

    [Fact]
    public async Task A_trip_carries_its_flights_in_order_and_ends_at_the_last_arrival()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/auth/demo", null)).StatusCode);
        var items = await TimelineAsync(c, "2026-11-20", "2026-12-20");
        var trips = items.Where(i => i.Kind == "trip" && i.Source == "budget").ToList();
        Assert.NotEmpty(trips);
        Assert.All(trips, t =>
        {
            Assert.NotEmpty(t.Parts!);
            Assert.Equal(t.Parts!.OrderBy(p => p.Start).Select(p => p.Start), t.Parts!.Select(p => p.Start));
            Assert.All(t.Parts!, p => Assert.True(p.End > p.Start && p.Start >= t.Start));
            // The bar ends at the last flight's arrival, not release (plan 5.2).
            Assert.Equal(t.Parts![^1].End, t.End);
        });
        // A trip someone shares with you has its days, never its flights.
        Assert.All(items.Where(i => i.Kind == "trip" && i.Source == "people"), t => Assert.Null(t.Parts));
    }

    [Fact]
    public async Task A_trip_into_the_next_month_is_on_the_calendar_once()
    {
        var (c, household) = await UserAsync("Casey");
        // Nov 29 – Dec 1: November's schedule has it, and so does December's (DECISIONS.md 460).
        DutyDay Day(DateOnly d) => new(d, new(8, 0), new(16, 0), 120, 150, 252, 480, [new ScheduleLeg(1, "1234", "AAA", "BBB", new(9, 0), new(11, 0), 120, 150, false)]);
        var trip = new Pairing("T100 11/29", "T100", new DateTime(2026, 11, 29, 8, 0, 0), 360, 756, 3_360, [Day(new(2026, 11, 29)), Day(new(2026, 11, 30)), Day(new(2026, 12, 1))]);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var month in new[] { 11, 12 })
                db.ScheduleMonths.Add(new ScheduleMonth
                {
                    Id = Guid.NewGuid(), HouseholdId = household, Year = 2026, Month = month, Source = "text", ImportedUtc = DateTime.UtcNow,
                    Json = JsonSerializer.Serialize(new ParsedSchedule(2026, month, "text", [], [trip], [], []), Payday.PaydayService.Json),
                });
            await db.SaveChangesAsync();
        }
        var trips = (await TimelineAsync(c)).Where(i => i.Kind == "trip" && i.Source == "budget").ToList();
        Assert.Equal(new DateTime(2026, 11, 29, 8, 0, 0), Assert.Single(trips).Start);
    }

    [Fact]
    public async Task The_calendar_feed_is_a_private_link_that_a_new_one_replaces()
    {
        var (alex, _) = await UserAsync("Alex");
        await AddAsync(alex, At("Pottery class", new(2026, 11, 24, 18, 30, 0), new(2026, 11, 24, 20, 0, 0), "weekly", new DateOnly(2026, 12, 8), place: "Arts center, room 2"));
        await AddAsync(alex, At("Doctor", new(2026, 11, 26, 9, 0, 0), new(2026, 11, 26, 9, 30, 0), isPrivate: true));
        await AddAsync(alex, AllDay("Long weekend", new(2026, 11, 27), new(2026, 11, 29)));
        Assert.False((await alex.GetFromJsonAsync<FeedStatusDto>("/api/days/feed", Json))!.On);

        var link = (await (await alex.PostAsync("/api/days/feed", null)).Content.ReadFromJsonAsync<FeedLinkDto>(Json))!;
        var path = new Uri(link.Url).AbsolutePath;
        Assert.EndsWith(".ics", path);

        // A calendar app reads it with no sign-in.
        var reader = app.CreateClient();
        var res = await reader.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/calendar", res.Content.Headers.ContentType!.MediaType);
        var ics = await res.Content.ReadAsStringAsync();
        Assert.StartsWith("BEGIN:VCALENDAR\r\n", ics);
        Assert.EndsWith("END:VCALENDAR\r\n", ics);
        // Every line ends in CRLF and fits in 75 bytes.
        Assert.All(ics.Split("\r\n"), l => Assert.True(System.Text.Encoding.UTF8.GetByteCount(l) <= 75, l));
        var unfolded = ics.Replace("\r\n ", "");
        // Times in UTC: 6:30 PM in Denver on Nov 24 is 01:30 on Nov 25; each repeat is its own event.
        Assert.Contains("DTSTART:20261125T013000Z", unfolded);
        Assert.Contains("DTSTART:20261209T013000Z", unfolded);
        Assert.Equal(3, unfolded.Split("SUMMARY:Pottery class").Length - 1);
        Assert.Contains(@"LOCATION:Arts center\, room 2", unfolded);
        // Whole days as dates, ending the day after the last.
        Assert.Contains("DTSTART;VALUE=DATE:20261127\r\nDTEND;VALUE=DATE:20261130", unfolded);
        Assert.Contains("SUMMARY:Doctor", unfolded); // your own calendar has your private events
        var status = (await alex.GetFromJsonAsync<FeedStatusDto>("/api/days/feed", Json))!;
        Assert.True(status.On && status.LastReadUtc is not null);

        // A new link stops the old one at once; turning it off stops both.
        var next = (await (await alex.PostAsync("/api/days/feed", null)).Content.ReadFromJsonAsync<FeedLinkDto>(Json))!;
        Assert.NotEqual(link.Url, next.Url);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(new Uri(next.Url).AbsolutePath)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alex.DeleteAsync("/api/days/feed")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(new Uri(next.Url).AbsolutePath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync("/api/days/feed/not-a-real-link.ics")).StatusCode);
    }

    [Fact]
    public async Task The_feed_leaves_out_what_others_share_and_is_off_in_the_demo()
    {
        var (alex, _) = await UserAsync("Alex");
        await AddAsync(alex, At("Book club", new(2026, 11, 25, 19, 0, 0), new(2026, 11, 25, 20, 30, 0)));
        var friend = (await (await alex.PostAsJsonAsync("/api/shared/friends", new SetNameRequest("Blair"), Json)).Content.ReadFromJsonAsync<FriendDto>(Json))!;
        var invite = (await (await alex.PostAsJsonAsync($"/api/shared/friends/{friend.Id}/invite", new { }, Json)).Content.ReadFromJsonAsync<InviteCreatedDto>(Json))!;
        var blair = app.CreateClient();
        await blair.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1", invite.Token, "Blair"), Json);
        var alexForBlair = (await blair.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends.Single(f => f.Name == "Alex").Id;
        await alex.PutAsJsonAsync($"/api/shared/friends/{friend.Id}/sharing/days", new ShareOnRequest(true), Json);
        await blair.PostAsJsonAsync($"/api/shared/friends/{alexForBlair}/sharing/days/answer", new ShareAnswerRequest(true), Json);
        Assert.Contains(await TimelineAsync(blair), i => i.Title == "Book club"); // in Smooth Life, yes

        var link = (await (await blair.PostAsync("/api/days/feed", null)).Content.ReadFromJsonAsync<FeedLinkDto>(Json))!;
        Assert.DoesNotContain("Book club", await app.CreateClient().GetStringAsync(new Uri(link.Url).AbsolutePath)); // in Blair's phone calendar, no

        var demo = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await demo.PostAsync("/api/auth/demo", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.PostAsync("/api/days/feed", null)).StatusCode);
    }
}
