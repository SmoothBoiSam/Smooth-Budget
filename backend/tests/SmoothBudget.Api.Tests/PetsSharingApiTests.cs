using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Life;
using SmoothBudget.Api.Payday;
using SmoothBudget.Api.Pets;
using SmoothBudget.Api.Shared;
using SmoothBudget.Core.Pay;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Smooth Pets L2c (plan 4.4 and 5.1, DECISIONS.md 367-369): sharing a pet across the account boundary, logging care on
/// a shared pet, and assigning care while you're away. Nothing unshared crosses. Every pet, person and trip is invented.
/// </summary>
public class PetsSharingApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly DateOnly Today = new(2026, 11, 20);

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

    /// <summary>Links a new account named <paramref name="name"/>; returns it and each side's friend id for the other.</summary>
    private async Task<(HttpClient C, Guid HouseholdId, Guid TheirFriendId, Guid MyFriendId)> LinkNewAsync(HttpClient inviter, string inviterName, string name)
    {
        var friend = (await (await inviter.PostAsJsonAsync("/api/shared/friends", new SetNameRequest(name), Json)).Content.ReadFromJsonAsync<FriendDto>(Json))!;
        var invite = (await (await inviter.PostAsJsonAsync($"/api/shared/friends/{friend.Id}/invite", new { }, Json)).Content.ReadFromJsonAsync<InviteCreatedDto>(Json))!;
        var c = app.CreateClient();
        var reg = await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1", invite.Token, name), Json);
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);
        var me = (await reg.Content.ReadFromJsonAsync<MeResponse>(Json))!;
        var mine = (await c.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends.Single(f => f.Name == inviterName);
        return (c, me.HouseholdId, friend.Id, mine.Id);
    }

    private static async Task<PetsOverview> OkAsync(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<PetsOverview>(Json))!;
    }

    private static async Task<PetsOverview> OverviewAsync(HttpClient c) => (await c.GetFromJsonAsync<PetsOverview>("/api/pets", Json))!;

    private static async Task<Guid> AddCatAsync(HttpClient c, string name) =>
        (await OkAsync(await c.PostAsJsonAsync("/api/pets/pets", new PetRequest(name, "cat", null, null), Json))).Pets.Single(p => p.Name == name).Id;

    private static async Task<Guid> AddRoutineAsync(HttpClient c, string name, string template, RepeatKind repeat, int every, Guid[] pets, DateOnly lastDone) =>
        (await OkAsync(await c.PostAsJsonAsync("/api/pets/routines",
            new RoutineRequest(name, template, repeat, every, new DateOnly(2026, 11, 1), null, 1, 1, 0, 0, [.. pets], lastDone), Json))).Routines.Single(r => r.Name == name).Id;

    private static Task<HttpResponseMessage> ShareAsync(HttpClient c, Guid pet, Guid friend, string? level) =>
        c.PutAsJsonAsync($"/api/pets/pets/{pet}/share", new PetShareRequest(friend, level), Json);

    private static async Task AcceptAllAsync(HttpClient c)
    {
        foreach (var r in (await OverviewAsync(c)).Requests!)
            await OkAsync(await c.PostAsJsonAsync($"/api/pets/shared/{r.ShareId}/answer", new PetShareAnswerRequest(true), Json));
    }

    private static Task<HttpResponseMessage> LogAsync(HttpClient c, Guid routine, DateOnly on) =>
        c.PostAsJsonAsync("/api/pets/log", new LogRequest(routine, null, "care", on, "done", null, null, null, null), Json);

    [Fact]
    public async Task A_pet_crosses_only_once_accepted_only_that_pet_and_only_care_can_log()
    {
        var (alex, _) = await UserAsync("Alex");
        var tofu = await AddCatAsync(alex, "Tofu");
        var miso = await AddCatAsync(alex, "Miso");
        var nails = await AddRoutineAsync(alex, "Clip nails", "nails", RepeatKind.EveryDays, 14, [tofu], new DateOnly(2026, 11, 10));
        var litter = await AddRoutineAsync(alex, "Change the litter", "litter", RepeatKind.EveryDays, 7, [tofu, miso], new DateOnly(2026, 11, 15));
        await LogAsync(alex, nails, new DateOnly(2026, 11, 12));
        var (blair, _, blairForAlex, _) = await LinkNewAsync(alex, "Alex", "Blair");
        Assert.Equal(["Blair"], (await OverviewAsync(alex)).Connections!.Select(c => c.Name));

        // Asked, not yet accepted: nothing crosses, and it waits on Blair's tasks.
        await OkAsync(await ShareAsync(alex, tofu, blairForAlex, "see"));
        var o = await OverviewAsync(blair);
        Assert.Empty(o.Pets);
        Assert.Empty(o.Routines);
        var request = Assert.Single(o.Requests!);
        Assert.Equal(("Alex", "Tofu", "see"), (request.From, request.PetName, request.Level));
        Assert.Contains((await blair.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Title == "Alex wants to share Tofu with you" && t.Link == "#/pets");
        Assert.Equal(("Blair", "see", "requested"), (await OverviewAsync(alex)).Pets.Single(p => p.Id == tofu).Shares!.Select(s => (s.Name, s.Level, s.Status)).Single());

        // Accepted: Tofu, the routines for him (naming only him) and his log. Miso stays out.
        await AcceptAllAsync(blair);
        o = await OverviewAsync(blair);
        var pet = Assert.Single(o.Pets);
        Assert.Equal((tofu, "Alex", "see"), (pet.Id, pet.Owner!.Name, pet.Owner.Level));
        Assert.Null(pet.Shares);
        Assert.Equal(new[] { litter, nails }.Order(), o.Routines.Select(r => r.Id).Order());
        Assert.All(o.Routines, r => Assert.Equal([tofu], r.PetIds));
        Assert.DoesNotContain(miso.ToString(), JsonSerializer.Serialize(o, Json));
        Assert.Equal("Alex", o.Log.Single(l => l.RoutineId == nails && l.On == new DateOnly(2026, 11, 12)).By);
        Assert.Equal(["Alex"], o.Connections!.Select(c => c.Name));

        // Can see: no logging, and nothing of Alex's to change.
        var seeOnly = await LogAsync(blair, nails, Today);
        Assert.Equal(HttpStatusCode.BadRequest, seeOnly.StatusCode);
        Assert.Contains("not log", await seeOnly.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await blair.PutAsJsonAsync($"/api/pets/pets/{tofu}", new PetRequest("Mine now", "cat", null, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await blair.DeleteAsync($"/api/pets/routines/{nails}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ShareAsync(blair, tofu, blairForAlex, "care")).StatusCode);

        // Can care is asked again, then Blair logs: it lands in Alex's log with Blair's name, and moves the plan for both.
        await OkAsync(await ShareAsync(alex, tofu, blairForAlex, "care"));
        Assert.Empty((await OverviewAsync(blair)).Pets);
        await AcceptAllAsync(blair);
        o = await OkAsync(await LogAsync(blair, nails, Today));
        Assert.True(o.Log.Single(l => l.RoutineId == nails && l.On == Today).ByYou);
        Assert.Equal(Today, o.Routines.Single(r => r.Id == nails).LastDone);
        var alexView = await OverviewAsync(alex);
        var entry = alexView.Log.Single(l => l.RoutineId == nails && l.On == Today);
        Assert.Equal((false, "Blair"), (entry.ByYou, entry.By));
        Assert.Equal(Today, alexView.Routines.Single(r => r.Id == nails).LastDone);
        // The litter is for Miso too, who isn't shared: not Blair's to log.
        Assert.Equal(HttpStatusCode.BadRequest, (await LogAsync(blair, litter, Today)).StatusCode);
        // Blair can take back their own entry, not Alex's.
        Assert.Equal(HttpStatusCode.NotFound, (await blair.DeleteAsync($"/api/pets/log/{alexView.Log.Single(l => l.On == new DateOnly(2026, 11, 12)).Id}")).StatusCode);
        await OkAsync(await blair.DeleteAsync($"/api/pets/log/{entry.Id}"));

        // Someone unlinked can't reach it at all; and when Alex stops sharing, it's gone.
        var (casey, _) = await UserAsync("Casey");
        Assert.Empty((await OverviewAsync(casey)).Pets);
        Assert.Equal(HttpStatusCode.BadRequest, (await LogAsync(casey, nails, Today)).StatusCode);
        await OkAsync(await ShareAsync(alex, tofu, blairForAlex, null));
        Assert.Empty((await OverviewAsync(blair)).Pets);
        Assert.Equal(HttpStatusCode.BadRequest, (await LogAsync(blair, nails, Today)).StatusCode);
    }

    /// <summary>Away Mon Nov 23 (report 06:00) to Thu Nov 26 (released 20:00): all four days are away.</summary>
    private async Task AddTripAsync(Guid householdId)
    {
        var report = new DateTime(2026, 11, 23, 6, 0, 0);
        var release = new DateTime(2026, 11, 26, 20, 0, 0);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var days = Enumerable.Range(23, 4).Select(d => new DutyDay(new DateOnly(2026, 11, d), new TimeOnly(6, 0), new TimeOnly(20, 0), 150, 225, 225, 600, [])).ToList();
        var schedule = new ParsedSchedule(2026, 11, "text", [], [new Pairing("T1 11/23", "T1", report, 600, 900, (int)(release - report).TotalMinutes, days)], [], []);
        db.ScheduleMonths.Add(new ScheduleMonth
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, Year = 2026, Month = 11, Source = "text", ImportedUtc = DateTime.UtcNow,
            Json = JsonSerializer.Serialize(schedule, PaydayService.Json),
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Care_that_cant_wait_for_a_trip_is_listed_and_goes_to_a_connection_who_can_care()
    {
        var (alex, alexId) = await UserAsync("Alex");
        await AddTripAsync(alexId);
        var tofu = await AddCatAsync(alex, "Tofu");
        var scoop = await AddRoutineAsync(alex, "Scoop the litter", "scoop", RepeatKind.EveryDays, 1, [tofu], new DateOnly(2026, 11, 19));

        // Daily, with no leeway: the four days away are listed, with nobody to cover them yet.
        var away = Assert.Single((await OverviewAsync(alex)).Away!);
        Assert.Equal((scoop, new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 26), 4, 0), (away.RoutineId, away.From, away.To, away.Days.Count, away.Carers.Count));
        var (blair, _, blairForAlex, _) = await LinkNewAsync(alex, "Alex", "Blair");
        var assign = new AssignRequest(scoop, away.From, away.To, blairForAlex);
        Assert.Equal(HttpStatusCode.BadRequest, (await alex.PostAsJsonAsync("/api/pets/assign", assign, Json)).StatusCode);
        await OkAsync(await ShareAsync(alex, tofu, blairForAlex, "see"));
        await AcceptAllAsync(blair);
        Assert.Empty((await OverviewAsync(alex)).Away!.Single().Carers); // Can see isn't enough
        await OkAsync(await ShareAsync(alex, tofu, blairForAlex, "care"));
        await AcceptAllAsync(blair);
        Assert.Equal(["Blair"], (await OverviewAsync(alex)).Away!.Single().Carers.Select(c => c.Name));

        var o = await OkAsync(await alex.PostAsJsonAsync("/api/pets/assign", assign, Json));
        Assert.Equal("Blair", o.Away!.Single().AssignedTo);
        Assert.Equal(HttpStatusCode.NotFound, (await blair.PostAsJsonAsync("/api/pets/assign", assign, Json)).StatusCode);

        // Alex scoops until leaving; from Monday it's Blair's: on Alex's tasks only as Blair's (DECISIONS.md 386), on Blair's
        // from Alex, with Alex's pet named.
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 22, 19, 0, 0, TimeSpan.Zero));
        foreach (var d in new[] { 20, 21, 22 }) await OkAsync(await LogAsync(alex, scoop, new DateOnly(2026, 11, d)));
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 23, 19, 0, 0, TimeSpan.Zero));
        var next = (await OverviewAsync(alex)).Routines.Single().Next;
        Assert.Equal(("Blair", new DateOnly(2026, 11, 23)), (next.AssignedTo, next.Planned));
        var theirs = Assert.Single((await alex.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Source == "pets");
        Assert.Equal(("Blair", (string?)null), (theirs.AssignedTo, theirs.From));
        var task = Assert.Single((await blair.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Source == "pets");
        Assert.Equal(("Scoop the litter", "Alex’s Tofu · Due today · assigned to you", (string?)null, "Alex"), (task.Title, task.Detail, task.AssignedTo, task.From));
        var shared = (await OverviewAsync(blair)).Routines.Single();
        Assert.True(shared.Next.AssignedToYou);
        var timeline = (await blair.GetFromJsonAsync<TimelineDto>("/api/timeline?from=2026-11-23&to=2026-11-30", Json))!.Items;
        Assert.Contains(timeline, i => i.Kind == "care" && i.Title == "Scoop the litter" && i.Start == new DateTime(2026, 11, 23));

        // Blair scoops Monday: Tuesday is still Blair's.
        await OkAsync(await LogAsync(blair, scoop, new DateOnly(2026, 11, 23)));
        Assert.True((await OverviewAsync(blair)).Routines.Single().Next.AssignedToYou);

        // Unlinking ends it: the task comes back to Alex, and the log still says Blair did Monday.
        Assert.Equal(HttpStatusCode.NoContent, (await blair.DeleteAsync($"/api/shared/friends/{(await blair.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends.Single().Id}/link")).StatusCode);
        Assert.DoesNotContain((await blair.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Source == "pets");
        var after = await OverviewAsync(alex);
        Assert.Null(after.Routines.Single().Next.AssignedTo);
        Assert.Equal("Blair", after.Log.Single(l => l.On == new DateOnly(2026, 11, 23)).By);
        Assert.Empty((await OverviewAsync(blair)).Pets);
    }
}
