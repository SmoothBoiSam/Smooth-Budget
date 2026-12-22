using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Flights;
using SmoothBudget.Api.Life;
using SmoothBudget.Core.Tests;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Crew review (plan 5.4, L6; DECISIONS.md 394–395): a task after each trip, reviews sealed and owner-only, past notes on
/// a later trip with the same person, and merging two entries for one person. Every name is made up (PayFixtures).
/// </summary>
public class CrewReviewApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private const string FirstTrip = "T1001 02/04";
    private const string SecondTrip = "T1002 02/14";

    private async Task<HttpClient> UserAsync(string? text = null)
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 10, 18, 0, 0, TimeSpan.Zero)); // after T1001 (Feb 4–7), before T1002
        var c = app.CreateClient();
        await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        Assert.Equal(HttpStatusCode.OK, (await ImportAsync(c, text ?? PayFixtures.Text)).StatusCode);
        return c;
    }

    private static async Task<HttpResponseMessage> ImportAsync(HttpClient c, string text)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "schedule.txt");
        form.Add(new StringContent("true"), "confirm");
        return await c.PostAsync("/api/payday/schedule", form);
    }

    private static string Q(string key) => $"year=2027&month=2&key={Uri.EscapeDataString(key)}";

    private static Task<CrewReviewPageDto?> PageAsync(HttpClient c, string key) => c.GetFromJsonAsync<CrewReviewPageDto>($"/api/flights/review?{Q(key)}", Json);

    private static Task<HttpResponseMessage> ReviewAsync(HttpClient c, string key, Guid id, string[]? tags = null, string? notes = null, int? rating = null, bool skipped = false) =>
        c.PutAsJsonAsync("/api/flights/reviews", new CrewReviewRequest(2027, 2, key, id, tags, notes, rating, skipped), Json);

    private static async Task<TaskItem?> TaskAsync(HttpClient c) =>
        (await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!.SingleOrDefault(t => t.Source == "flights" && !t.Key.StartsWith("upload:"));

    [Fact]
    public async Task A_finished_trip_asks_for_a_review_until_everyone_is_reviewed_or_skipped()
    {
        var c = await UserAsync();
        var task = (await TaskAsync(c))!;
        Assert.Equal(("Review your crew from T1001", "#/flights/review/2027-02/T1001%2002%2F04", new DateOnly(2027, 2, 8)), (task.Title, task.Link, task.Due));
        Assert.Equal((new TaskProgress(0, 2), false), (task.Progress, task.CanTickByHand));
        Assert.DoesNotContain("Pretend", task.Title + task.Detail); // names stay off the task list

        var page = (await PageAsync(c, FirstTrip))!;
        Assert.Equal(["Pretend Captain", "Pretend Officer"], page.People.Select(p => p.Name));
        Assert.Contains("Great to fly with", page.QuickTags);
        var captain = page.People[0];

        // Checked: tags, notes and rating.
        Assert.Equal(HttpStatusCode.BadRequest, (await ReviewAsync(c, FirstTrip, captain.Id, rating: 6)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReviewAsync(c, FirstTrip, captain.Id, tags: Enumerable.Range(1, 9).Select(i => $"Tag {i}").ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReviewAsync(c, SecondTrip, captain.Id, notes: "Not on this trip")).StatusCode);

        var saved = await ReviewAsync(c, FirstTrip, captain.Id, [" Great to fly  with ", "great to fly with", "From Testville"], "  Knows the route.  ", 5);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var review = (await saved.Content.ReadFromJsonAsync<CrewReviewDto>(Json))!;
        Assert.Equal(["Great to fly with", "From Testville"], review.Tags);
        Assert.Equal(("Knows the route.", (int?)5, "T1001"), (review.Notes, review.Rating, review.Code));
        Assert.Equal((new TaskProgress(1, 2), "Thu, Feb 4 – Sun, Feb 7 · 1 left"), ((await TaskAsync(c))!.Progress, (await TaskAsync(c))!.Detail));

        // Sealed at rest.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.CrewReviews.AsNoTracking().SingleAsync(r => r.CrewMemberId == captain.Id);
            Assert.DoesNotContain("route", row.ContentEncrypted);
            Assert.DoesNotContain("Testville", row.ContentEncrypted);
        }

        // Shown on the trip, the crew list and the person's page.
        var trip = (await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?{Q(FirstTrip)}", Json))!;
        Assert.Equal("Knows the route.", trip.Crew.Single(x => x.Id == captain.Id).Review!.Notes);
        var listed = (await c.GetFromJsonAsync<List<CrewListItemDto>>("/api/flights/crew", Json))!.Single(x => x.Id == captain.Id);
        Assert.Equal(["Great to fly with", "From Testville"], listed.Tags);
        Assert.Equal(5, listed.Rating);
        var person = (await c.GetFromJsonAsync<CrewDetailDto>($"/api/flights/crew/{captain.Id}", Json))!;
        Assert.Equal(5, Assert.Single(person.Trips).Review!.Rating);

        // Nobody else can read or write them.
        var other = app.CreateClient();
        await other.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/flights/review?{Q(FirstTrip)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReviewAsync(other, FirstTrip, captain.Id, notes: "Mine now")).StatusCode);
        Assert.Null(await TaskAsync(other));

        // Skipping the rest finishes the task; an empty review clears one, which brings it back.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/flights/review/skip", new TripRefRequest(2027, 2, FirstTrip), Json)).StatusCode);
        Assert.Null(await TaskAsync(c));
        Assert.True((await PageAsync(c, FirstTrip))!.People[1].Review!.Skipped);
        Assert.Equal(HttpStatusCode.NoContent, (await ReviewAsync(c, FirstTrip, captain.Id)).StatusCode);
        Assert.Equal(new TaskProgress(1, 2), (await TaskAsync(c))!.Progress);

        // It asks for 30 days after the trip, then waits on the trip's page.
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 3, 10, 18, 0, 0, TimeSpan.Zero));
        Assert.Equal("Review your crew from T1002", (await TaskAsync(c))!.Title); // the second trip has ended by now
        Assert.NotNull(await PageAsync(c, FirstTrip));
    }

    [Fact]
    public async Task A_later_trip_with_someone_you_reviewed_shows_your_notes()
    {
        // The captain from the first trip flies the second one too.
        var c = await UserAsync(PayFixtures.Text.Replace("CA: 000003 Another Pretend", "CA: 000001 Pretend Captain"));
        var captain = (await PageAsync(c, FirstTrip))!.People[0];
        Assert.True((await ReviewAsync(c, FirstTrip, captain.Id, ["Great to fly with"], "Knows every diner.", 4)).IsSuccessStatusCode);

        var next = (await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?{Q(SecondTrip)}", Json))!;
        var again = next.Crew.Single(x => x.Id == captain.Id);
        Assert.Null(again.Review);
        Assert.Equal(("T1001", new DateOnly(2027, 2, 4), "Knows every diner."), (again.Past!.Code, again.Past.FirstDay, again.Past.Notes));
        Assert.Null(next.Crew.Single(x => x.Name == "Also Pretend").Past);
        Assert.Null((await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?{Q(FirstTrip)}", Json))!.Crew.Single(x => x.Id == captain.Id).Past); // not from itself

        // A skip never shows as a past note.
        var officer = (await PageAsync(c, FirstTrip))!.People[1];
        Assert.True((await ReviewAsync(c, FirstTrip, officer.Id, skipped: true)).IsSuccessStatusCode);
        Assert.Null((await PageAsync(c, FirstTrip))!.People[1].Review!.Notes);
    }

    [Fact]
    public async Task Merging_two_entries_moves_their_trips_and_reviews_and_matches_the_name_later()
    {
        // The same captain, spelled two ways on two trips.
        var text = PayFixtures.Text.Replace("CA: 000003 Another Pretend", "CA: 000001 Pretend Captian");
        var c = await UserAsync(text);
        var crew = (await c.GetFromJsonAsync<List<CrewListItemDto>>("/api/flights/crew", Json))!;
        var keep = crew.Single(x => x.Name == "Pretend Captain");
        var typo = crew.Single(x => x.Name == "Pretend Captian");
        Assert.True((await ReviewAsync(c, FirstTrip, keep.Id, notes: "Kept")).IsSuccessStatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"/api/flights/crew/{keep.Id}/merge", new CrewMergeRequest(keep.Id), Json)).StatusCode);
        var merged = await c.PostAsJsonAsync($"/api/flights/crew/{keep.Id}/merge", new CrewMergeRequest(typo.Id), Json);
        Assert.True(merged.IsSuccessStatusCode, await merged.Content.ReadAsStringAsync());
        var person = (await merged.Content.ReadFromJsonAsync<CrewDetailDto>(Json))!;
        Assert.Equal(["T1002", "T1001"], person.Trips.Select(t => t.Code));
        Assert.Equal("Kept", person.Trips[1].Review!.Notes);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/flights/crew/{typo.Id}")).StatusCode);

        // Uploading again matches the other spelling to the same person.
        await ImportAsync(c, text);
        var after = (await c.GetFromJsonAsync<List<CrewListItemDto>>("/api/flights/crew", Json))!;
        Assert.DoesNotContain(after, x => x.Name == "Pretend Captian");
        Assert.Equal(2, after.Single(x => x.Id == keep.Id).Trips);
    }
}
