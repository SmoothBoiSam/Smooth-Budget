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
using SmoothBudget.Core.Pay;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Smooth Pets L2a (plan 5.1, DECISIONS.md 340): pets, routines planned on home days, the care log, and care on Home's
/// tasks and the timeline. Every pet, routine and trip here is invented.
/// </summary>
public class PetsApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly DateOnly Today = new(2026, 11, 20);

    private sealed record TimelineDto(DateOnly From, DateOnly To, DateOnly Today, List<TimelineItem> Items);

    private async Task<(HttpClient C, Guid HouseholdId)> UserAsync()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero)); // noon in Denver
        var c = app.CreateClient();
        var me = await (await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json))
            .Content.ReadFromJsonAsync<MeResponse>(Json);
        return (c, me!.HouseholdId);
    }

    private static async Task<PetsOverview> OkAsync(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<PetsOverview>(Json))!;
    }

    private static async Task<Guid> AddPetAsync(HttpClient c, string name, string species = "cat", DateOnly? birthday = null) =>
        (await OkAsync(await c.PostAsJsonAsync("/api/pets/pets", new PetRequest(name, species, birthday, null), Json))).Pets.Single(p => p.Name == name).Id;

    private static RoutineRequest Nails(Guid[] pets, DateOnly? lastDone = null) =>
        new("Clip nails", "nails", RepeatKind.EveryDays, 14, new DateOnly(2026, 11, 10), null, 1, 1, 4, 4, [.. pets], lastDone);

    private static RoutineRequest Feed(Guid pet, DateOnly? lastDone) =>
        new("Feed", "feed", RepeatKind.AfterDone, 7, null, null, 1, 1, 3, 3, [pet], lastDone);

    private static async Task<RoutineDto> AddRoutineAsync(HttpClient c, RoutineRequest req) =>
        (await OkAsync(await c.PostAsJsonAsync("/api/pets/routines", req, Json))).Routines.Single(r => r.Name == req.Name);

    /// <summary>One invented trip: report and release in the household's local time.</summary>
    private async Task AddTripAsync(Guid householdId, DateTime report, DateTime release)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tafb = (int)(release - report).TotalMinutes;
        var schedule = new ParsedSchedule(report.Year, report.Month, "text", [], [new Pairing($"T1 {report:MM/dd}", "T1", report, 600, 900, tafb, [])], [], []);
        db.ScheduleMonths.Add(new ScheduleMonth
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, Year = report.Year, Month = report.Month, Source = "text", ImportedUtc = DateTime.UtcNow,
            Json = JsonSerializer.Serialize(schedule, PaydayService.Json),
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Pets_need_you_signed_in()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/api/pets")).StatusCode);
    }

    [Fact]
    public async Task Pets_and_routines_are_checked_and_stay_in_their_household()
    {
        var (c, _) = await UserAsync();
        var empty = (await c.GetFromJsonAsync<PetsOverview>("/api/pets", Json))!;
        Assert.Equal((Today, 0, "12:00", "18:00"), (empty.Today, empty.Pets.Count, empty.Settings.ReportAfter, empty.Settings.ReleaseBefore));
        Assert.Contains(empty.Templates, t => t is { Key: "feed", Repeat: RepeatKind.AfterDone, FlexEarly: 3, FlexLate: 3 });

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/pets/pets", new PetRequest("Tofu", "parrot", null, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/pets/pets", new PetRequest(" ", "cat", null, null), Json)).StatusCode);
        var tofu = await AddPetAsync(c, "Tofu");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/pets/routines", Nails([tofu]) with { Every = 0 }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/pets/routines", Nails([tofu]) with { Template = "groom" }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/pets/routines", Nails([tofu], Today.AddDays(1)), Json)).StatusCode);
        var nails = await AddRoutineAsync(c, Nails([tofu], new DateOnly(2026, 11, 10)));
        Assert.Equal(new DateOnly(2026, 11, 10), nails.LastDone);

        // Someone else can't see, change or log against any of it, or point a routine at the pet.
        var (other, _) = await UserAsync();
        Assert.Empty((await other.GetFromJsonAsync<PetsOverview>("/api/pets", Json))!.Pets);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/api/pets/pets/{tofu}", new PetRequest("Mine", "cat", null, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/pets/routines/{nails.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsJsonAsync("/api/pets/log", new LogRequest(nails.Id, null, "care", Today, "done", null, null, null, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsJsonAsync("/api/pets/routines", Nails([tofu]), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsJsonAsync("/api/pets/log", new LogRequest(null, tofu, "weight", Today, null, null, null, 4000, null), Json)).StatusCode);
        Assert.Single((await c.GetFromJsonAsync<PetsOverview>("/api/pets", Json))!.Log);

        // Can't log what hasn't happened yet; a weight needs a weight.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/pets/log", new LogRequest(nails.Id, null, "care", Today.AddDays(1), "done", null, null, null, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/pets/log", new LogRequest(null, tofu, "weight", Today, null, null, null, null, null), Json)).StatusCode);
        var weighed = await OkAsync(await c.PostAsJsonAsync("/api/pets/log", new LogRequest(null, tofu, "weight", Today, null, null, null, 4210, null), Json));
        Assert.Equal((4210m, Today), (weighed.Pets.Single().WeightGrams, weighed.Pets.Single().WeighedOn));
        Assert.True(weighed.Log.First().ByYou);
    }

    [Fact]
    public async Task Care_is_planned_on_a_home_day_and_the_cutoffs_move_it()
    {
        var (c, household) = await UserAsync();
        var tofu = await AddPetAsync(c, "Tofu");
        // Away from the 22nd (report 5 AM) to the 26th (released 8 PM): only the days either side are home.
        await AddTripAsync(household, new DateTime(2026, 11, 22, 5, 0, 0), new DateTime(2026, 11, 26, 20, 0, 0));

        // Every 14 days from Nov 10, 4 days either way: ideally the 24th, mid-trip, so the 21st, the closest home day.
        var nails = await AddRoutineAsync(c, Nails([tofu], new DateOnly(2026, 11, 10)));
        Assert.Equal((new DateOnly(2026, 11, 24), new DateOnly(2026, 11, 21), PlanFit.Home, 1, "Due tomorrow"),
            (nails.Next.Ideal, nails.Next.Planned, nails.Next.Fit, nails.Next.DaysUntil, nails.Next.Label));

        // Released by 9 PM, the 26th counts as home too (DECISIONS.md 340: the cutoffs are yours to set). It's 2 days from the
        // ideal, closer than the 21st.
        var later = await OkAsync(await c.PutAsJsonAsync("/api/pets/settings", new SettingsRequest("12:00", "21:00"), Json));
        Assert.Equal("21:00", later.Settings.ReleaseBefore);
        Assert.Equal(new DateOnly(2026, 11, 26), later.Routines.Single().Next.Planned);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/pets/settings", new SettingsRequest("noon", null), Json)).StatusCode);
        var back = await OkAsync(await c.PutAsJsonAsync("/api/pets/settings", new SettingsRequest(null, null), Json));
        Assert.Equal(("12:00", "18:00"), (back.Settings.ReportAfter, back.Settings.ReleaseBefore));

        // A feed whose whole window is the trip lands outside it, flagged.
        var feed = await AddRoutineAsync(c, Feed(tofu, new DateOnly(2026, 11, 17)) with { FlexEarly = 0, FlexLate = 1 });
        Assert.Equal((new DateOnly(2026, 11, 24), PlanFit.Outside, new DateOnly(2026, 11, 27), 2),
            (feed.Next.Ideal, feed.Next.Fit, feed.Next.Planned, feed.Next.DaysOutside));
        var items = (await c.GetFromJsonAsync<TimelineDto>("/api/timeline?from=2026-11-20&to=2026-12-31", Json))!.Items;
        Assert.Contains(items, i => i.Kind == "care" && i.Title == "Feed Tofu" && i.Detail!.Contains("can’t fit around your trips: 2 days late"));
    }

    [Fact]
    public async Task A_refusal_doesnt_reset_the_clock_and_care_shows_on_tasks_and_the_timeline()
    {
        var (c, _) = await UserAsync();
        var noodle = await AddPetAsync(c, "Spud", "snake", new DateOnly(2023, 12, 1));
        var feed = await AddRoutineAsync(c, Feed(noodle, new DateOnly(2026, 11, 10)));
        // Missed on the 17th, it moves to today, the next open day (DECISIONS.md 401).
        Assert.Equal((Today, 0, "Due today · missed Tue, Nov 17", (DateOnly?)new DateOnly(2026, 11, 17)), (feed.Next.Planned, feed.Next.DaysUntil, feed.Next.Label, feed.Next.Missed));
        var task = Assert.Single((await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Source == "pets");
        Assert.Equal(("Feed Spud", "Due today · missed Tue, Nov 17", $"#/pets/routine/{feed.Id}", "todo", (DateOnly?)Today), (task.Title, task.Detail, task.Link, task.Status, task.Due));

        // Refused today: try again in 3 days, no early flex. The last feed is still the 10th.
        var refused = (await OkAsync(await c.PostAsJsonAsync("/api/pets/log", new LogRequest(feed.Id, null, "care", Today, "refused", "small rat", null, null, null), Json)))
            .Routines.Single();
        Assert.Equal((new DateOnly(2026, 11, 10), Today, true, new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 23)),
            (refused.LastDone, refused.LastRefused, refused.Next.Retry, refused.Next.Planned, refused.Next.WindowStart));
        Assert.DoesNotContain((await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!, t => t.Source == "pets");
        var log = (await c.GetFromJsonAsync<PetsOverview>("/api/pets", Json))!.Log.First();
        Assert.Equal((noodle, "refused", "small rat"), (log.PetId!.Value, log.Outcome, log.Prey));

        // Eaten today: the next feed counts from today.
        var fed = (await OkAsync(await c.PostAsJsonAsync("/api/pets/log", new LogRequest(feed.Id, null, "care", Today, "done", "small rat", null, null, null), Json)))
            .Routines.Single();
        Assert.Equal((Today, (DateOnly?)null, new DateOnly(2026, 11, 27)), (fed.LastDone, fed.LastRefused, fed.Next.Planned));

        // Undo that: deleting the log entry puts the refusal back in charge.
        var entry = (await c.GetFromJsonAsync<PetsOverview>("/api/pets", Json))!.Log.First(l => l.Outcome == "done" && l.On == Today);
        var undone = await OkAsync(await c.DeleteAsync($"/api/pets/log/{entry.Id}"));
        Assert.Equal(new DateOnly(2026, 11, 23), undone.Routines.Single().Next.Planned);

        // The birthday is on the timeline, with the age.
        var items = (await c.GetFromJsonAsync<TimelineDto>("/api/timeline?from=2026-11-20&to=2026-12-31", Json))!.Items.Where(i => i.Source == "pets").ToList();
        Assert.Contains(items, i => (i.Kind, i.Title, i.Detail, i.Start) == ("birthday", "Spud’s birthday", "Turns 3", new DateTime(2026, 12, 1)));
        Assert.Contains(items, i => i.Kind == "care" && i.Start == new DateTime(2026, 11, 23));
    }

    [Fact]
    public async Task Deleting_a_pet_takes_its_own_routines_and_leaves_shared_ones()
    {
        var (c, _) = await UserAsync();
        var a = await AddPetAsync(c, "Tofu");
        var b = await AddPetAsync(c, "Miso");
        await AddRoutineAsync(c, Nails([a, b]));
        await AddRoutineAsync(c, Feed(a, null));
        var after = await OkAsync(await c.DeleteAsync($"/api/pets/pets/{a}"));
        var left = Assert.Single(after.Routines);
        Assert.Equal(("Clip nails", b), (left.Name, Assert.Single(left.PetIds)));
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync($"/api/pets/pets/{a}")).StatusCode);
    }

    [Fact]
    public async Task The_demo_has_two_cats_and_a_snake_with_care_due()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/auth/demo", null)).StatusCode);
        var o = (await c.GetFromJsonAsync<PetsOverview>("/api/pets", Json))!;
        Assert.Equal(["cat", "cat", "snake"], o.Pets.Where(p => p.Owner is null).Select(p => p.Species));
        // Sharing (DECISIONS.md 367): the cats are shared with Jordan for care, Jordan shares a dog, and Riley asks to share a cat.
        Assert.All(o.Pets.Where(p => p.Species == "cat" && p.Owner is null), p => Assert.Equal(("Jordan", "care", "accepted"), p.Shares!.Select(s => (s.Name, s.Level, s.Status)).Single()));
        Assert.Equal(("dog", "Jordan", "see"), o.Pets.Where(p => p.Owner is not null).Select(p => (p.Species, p.Owner!.Name, p.Owner.Level)).Single());
        Assert.Equal(("Riley", "care"), o.Requests!.Select(r => (r.From, r.Level)).Single());
        Assert.Equal(["Jordan", "Riley"], o.Connections!.Select(c => c.Name));
        Assert.Contains(o.Log, l => l.Outcome == "refused");
        Assert.Contains(o.Log, l => l.Kind == "shed" && l.LengthInches > 0);
        Assert.All(o.Pets, p => Assert.NotNull(p.WeightGrams));
        var care = (await c.GetFromJsonAsync<List<TaskItem>>("/api/tasks", Json))!.Where(t => t.Source == "pets").ToList();
        Assert.Contains(care, t => t.Detail!.Contains("Due today"));
        Assert.Contains(care, t => t.Detail!.Contains("missed"));
    }
}
