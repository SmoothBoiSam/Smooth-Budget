using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Life;
using SmoothBudget.Api.Seeding;
using SmoothBudget.Api.Shared;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Smooth Life L1b (plan 4.4, DECISIONS.md 335): sharing between linked accounts across the account boundary. Nothing
/// unshared is ever returned, only trips cross, a share waits for a yes, and unlinking stops everything. All data invented.
/// </summary>
public class SharingApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private const string Range = "/api/timeline?from=2026-11-20&to=2027-01-31";

    private sealed record TimelineDto(DateOnly From, DateOnly To, DateOnly Today, List<TimelineItem> Items);

    private async Task<(HttpClient C, Guid HouseholdId)> UserAsync(string name, bool seed = false)
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
        var c = app.CreateClient();
        var me = await (await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json))
            .Content.ReadFromJsonAsync<MeResponse>(Json);
        await c.PutAsJsonAsync("/api/shared/name", new SetNameRequest(name), Json);
        if (seed)
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<DemoSeeder>().SeedHouseholdAsync(me!.HouseholdId);
        }
        return (c, me!.HouseholdId);
    }

    /// <summary>Links <paramref name="inviter"/> with a new account named <paramref name="name"/>; returns it and each side's friend id for the other.</summary>
    private async Task<(HttpClient C, Guid HouseholdId, Guid TheirFriendId, Guid MyFriendId)> LinkNewAsync(HttpClient inviter, string inviterName, string name)
    {
        var friend = (await (await inviter.PostAsJsonAsync("/api/shared/friends", new SetNameRequest(name), Json)).Content.ReadFromJsonAsync<FriendDto>(Json))!;
        return await LinkAsync(inviter, friend.Id, inviterName, name);
    }

    private async Task<(HttpClient C, Guid HouseholdId, Guid TheirFriendId, Guid MyFriendId)> LinkAsync(HttpClient inviter, Guid friendId, string inviterName, string name)
    {
        var invite = (await (await inviter.PostAsJsonAsync($"/api/shared/friends/{friendId}/invite", new { }, Json)).Content.ReadFromJsonAsync<InviteCreatedDto>(Json))!;
        var c = app.CreateClient();
        var reg = await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1", invite.Token, name), Json);
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);
        var me = (await reg.Content.ReadFromJsonAsync<MeResponse>(Json))!;
        var mine = (await c.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends.Single(f => f.Name == inviterName);
        return (c, me.HouseholdId, friendId, mine.Id);
    }

    private static async Task<List<TimelineItem>> TimelineAsync(HttpClient c) => (await c.GetFromJsonAsync<TimelineDto>(Range, Json))!.Items;
    private static Task<HttpResponseMessage> ShareAsync(HttpClient c, Guid friendId, bool on, string app = "flights") =>
        c.PutAsJsonAsync($"/api/shared/friends/{friendId}/sharing/{app}", new ShareOnRequest(on), Json);
    private static Task<HttpResponseMessage> AnswerAsync(HttpClient c, Guid friendId, bool accept, string app = "flights") =>
        c.PostAsJsonAsync($"/api/shared/friends/{friendId}/sharing/{app}/answer", new ShareAnswerRequest(accept), Json);
    private static async Task<SharingRowDto> RowAsync(HttpClient c, Guid friendId) =>
        (await c.GetFromJsonAsync<PersonSharingDto>($"/api/shared/friends/{friendId}/sharing", Json))!.Apps.Single(a => a.App == "flights");

    [Fact]
    public async Task Nothing_crosses_until_its_shared_and_accepted_and_then_only_the_trips()
    {
        var (alex, _) = await UserAsync("Alex", seed: true); // made-up trips, paydays, bills and cards
        var (blair, _, blairForAlex, alexForBlair) = await LinkNewAsync(alex, "Alex", "Blair");
        var alexOwn = await TimelineAsync(alex);
        var alexTrips = alexOwn.Count(i => i.Kind == "trip");
        Assert.True(alexTrips > 0);

        // Linked, but nothing shared: Blair sees nothing of Alex's.
        Assert.Empty(await TimelineAsync(blair));
        Assert.Equal((null, (string?)null), ((await RowAsync(blair, alexForBlair)).Mine, (await RowAsync(blair, alexForBlair)).Theirs));

        // Alex turns trips on: a request, still nothing on Blair's timeline until Blair says yes.
        Assert.Equal(HttpStatusCode.NoContent, (await ShareAsync(alex, blairForAlex, true)).StatusCode);
        Assert.Equal("requested", (await RowAsync(alex, blairForAlex)).Mine);
        Assert.Equal("requested", (await RowAsync(blair, alexForBlair)).Theirs);
        Assert.Empty(await TimelineAsync(blair));
        Assert.Equal(1, (await blair.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends.Single(f => f.Id == alexForBlair).Requests);
        var request = Assert.Single((await blair.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Source == "people");
        Assert.Equal(("Alex wants to share their trips", $"#/friends/{alexForBlair}"), (request.Title, request.Link));

        // Accepted: Alex's trips show, named, with nothing but the days and times. No paydays, bills or cards ever cross.
        Assert.Equal(HttpStatusCode.NoContent, (await AnswerAsync(blair, alexForBlair, true)).StatusCode);
        var shared = await TimelineAsync(blair);
        Assert.Equal(alexTrips, shared.Count);
        Assert.All(shared, i =>
        {
            Assert.Equal(("people", "trip", "Alex", "Alex’s trip"), (i.Source, i.Kind, i.SharedBy, i.Title));
            Assert.StartsWith("Away ", i.Detail);
            Assert.DoesNotContain("–", i.Detail); // no route
            Assert.Null(i.Parts); // and no flights (DECISIONS.md 374)
        });
        // The same days, report to release; Alex's own bar ends at the last arrival instead (DECISIONS.md 374), before release.
        var own = alexOwn.Where(i => i.Kind == "trip").ToList();
        Assert.Equal(own.Select(i => i.Start), shared.Select(i => i.Start));
        Assert.All(own.Zip(shared), x => Assert.True(x.First.End <= x.Second.End && DateOnly.FromDateTime(x.First.End!.Value) == DateOnly.FromDateTime(x.Second.End!.Value)));
        Assert.DoesNotContain(await blair.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json) ?? [], t => t.Source == "people");

        // It only goes one way: Blair shares nothing, so Alex's timeline is unchanged.
        Assert.Equal(alexOwn.Count, (await TimelineAsync(alex)).Count);
        Assert.DoesNotContain(await TimelineAsync(alex), i => i.SharedBy is not null);
    }

    [Fact]
    public async Task Declining_hides_it_turning_off_stops_it_and_asking_again_asks_again()
    {
        var (alex, _) = await UserAsync("Alex", seed: true);
        var (blair, _, blairForAlex, alexForBlair) = await LinkNewAsync(alex, "Alex", "Blair");
        await ShareAsync(alex, blairForAlex, true);
        await AnswerAsync(blair, alexForBlair, true);
        Assert.NotEmpty(await TimelineAsync(blair));

        // Blair can hide it again; Alex sees the no.
        await AnswerAsync(blair, alexForBlair, false);
        Assert.Empty(await TimelineAsync(blair));
        Assert.Equal("declined", (await RowAsync(alex, blairForAlex)).Mine);

        // Asking again makes it a request again, not a share.
        await ShareAsync(alex, blairForAlex, true);
        Assert.Equal("requested", (await RowAsync(blair, alexForBlair)).Theirs);
        Assert.Empty(await TimelineAsync(blair));
        await AnswerAsync(blair, alexForBlair, true);
        Assert.NotEmpty(await TimelineAsync(blair));

        // Alex turning it off stops it at once, from both sides.
        Assert.Equal(HttpStatusCode.NoContent, (await ShareAsync(alex, blairForAlex, false)).StatusCode);
        Assert.Empty(await TimelineAsync(blair));
        Assert.Null((await RowAsync(blair, alexForBlair)).Theirs);
    }

    [Fact]
    public async Task Unlinking_stops_everything_both_ways_and_linking_again_starts_from_nothing()
    {
        var (alex, alexId) = await UserAsync("Alex", seed: true);
        var (blair, blairId, blairForAlex, alexForBlair) = await LinkNewAsync(alex, "Alex", "Blair");
        using (var scope = app.Services.CreateScope()) // Blair has trips too, so both directions can be checked
            await scope.ServiceProvider.GetRequiredService<DemoSeeder>().SeedHouseholdAsync(blairId);
        await ShareAsync(alex, blairForAlex, true);
        await ShareAsync(blair, alexForBlair, true);
        await AnswerAsync(blair, alexForBlair, true);
        await AnswerAsync(alex, blairForAlex, true);
        Assert.Contains(await TimelineAsync(alex), i => i.SharedBy == "Blair");
        Assert.Contains(await TimelineAsync(blair), i => i.SharedBy == "Alex");

        Assert.Equal(HttpStatusCode.NoContent, (await blair.DeleteAsync($"/api/shared/friends/{alexForBlair}/link")).StatusCode);
        Assert.DoesNotContain(await TimelineAsync(alex), i => i.SharedBy is not null);
        Assert.DoesNotContain(await TimelineAsync(blair), i => i.SharedBy is not null);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False(await db.ConnectionShares.AnyAsync(s => s.HouseholdId == alexId || s.HouseholdId == blairId));
        }
        // Unlinked, there's nothing to share with them.
        Assert.Equal(HttpStatusCode.Conflict, (await ShareAsync(alex, blairForAlex, true)).StatusCode);

        // Linking again doesn't bring the old sharing back.
        var invite = (await (await alex.PostAsJsonAsync($"/api/shared/friends/{blairForAlex}/invite", new { }, Json)).Content.ReadFromJsonAsync<InviteCreatedDto>(Json))!;
        Assert.Equal(HttpStatusCode.NoContent, (await blair.PostAsJsonAsync("/api/shared/join", new JoinRequest(invite.Token), Json)).StatusCode);
        var row = await RowAsync(alex, blairForAlex);
        Assert.Equal((null, (string?)null), (row.Mine, row.Theirs));
        Assert.DoesNotContain(await TimelineAsync(blair), i => i.SharedBy is not null);
    }

    [Fact]
    public async Task A_share_reaches_only_the_person_its_for()
    {
        var (alex, _) = await UserAsync("Alex", seed: true);
        var (blair, _, blairForAlex, alexForBlair) = await LinkNewAsync(alex, "Alex", "Blair");
        var (casey, _, caseyForAlex, alexForCasey) = await LinkNewAsync(alex, "Alex", "Casey");
        await ShareAsync(alex, blairForAlex, true);
        await AnswerAsync(blair, alexForBlair, true);

        // Casey is linked to Alex too, but Alex shares with Blair only.
        Assert.Empty(await TimelineAsync(casey));
        Assert.Null((await RowAsync(casey, alexForCasey)).Theirs);
        // Casey can't accept a share that isn't theirs.
        Assert.Equal(HttpStatusCode.Conflict, (await AnswerAsync(casey, alexForCasey, true)).StatusCode);
        Assert.Empty(await TimelineAsync(casey));
        // Nor reach someone else's people by id.
        Assert.Equal(HttpStatusCode.NotFound, (await ShareAsync(casey, blairForAlex, true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AnswerAsync(casey, alexForBlair, true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await casey.GetAsync($"/api/shared/friends/{alexForBlair}/sharing")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ShareAsync(alex, caseyForAlex, true, app: "bank")).StatusCode);
    }

    [Fact]
    public async Task Each_demo_copy_has_its_own_made_up_people_and_its_own_answers()
    {
        async Task<HttpClient> DemoAsync()
        {
            var c = app.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/auth/demo", null)).StatusCode);
            return c;
        }
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
        var a = await DemoAsync();
        var b = await DemoAsync();

        // Jordan already shares trips; Riley has asked to.
        foreach (var c in new[] { a, b })
        {
            var people = (await c.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends;
            Assert.True(people.Single(p => p.Name == "Jordan").Linked);
            Assert.Equal(1, people.Single(p => p.Name == "Riley").Requests);
            var shared = (await TimelineAsync(c)).Where(i => i.SharedBy is not null).ToList();
            Assert.NotEmpty(shared);
            Assert.All(shared, i => Assert.Equal("Jordan", i.SharedBy));
            Assert.Contains((await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Title == "Riley wants to share their trips");
        }

        // Accepting Riley in one copy doesn't touch the other.
        var riley = (await a.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends.Single(p => p.Name == "Riley");
        Assert.Equal(HttpStatusCode.NoContent, (await AnswerAsync(a, riley.Id, true)).StatusCode);
        Assert.Contains(await TimelineAsync(a), i => i.SharedBy == "Riley");
        Assert.DoesNotContain(await TimelineAsync(b), i => i.SharedBy == "Riley");
        Assert.Equal(1, (await b.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends.Single(p => p.Name == "Riley").Requests);
    }

    [Fact]
    public async Task A_person_without_an_account_has_nothing_to_share_with()
    {
        var (alex, _) = await UserAsync("Alex");
        var jo = (await (await alex.PostAsJsonAsync("/api/shared/friends", new SetNameRequest("Jo"), Json)).Content.ReadFromJsonAsync<FriendDto>(Json))!;
        var page = (await alex.GetFromJsonAsync<PersonSharingDto>($"/api/shared/friends/{jo.Id}/sharing", Json))!;
        Assert.False(page.Linked);
        Assert.Equal(HttpStatusCode.Conflict, (await ShareAsync(alex, jo.Id, true)).StatusCode);
    }
}
