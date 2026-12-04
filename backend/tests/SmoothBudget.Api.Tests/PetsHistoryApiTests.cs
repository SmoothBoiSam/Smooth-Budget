using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Life;
using SmoothBudget.Api.Pets;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Smooth Pets L2b (plan 5.1, DECISIONS.md 363-366): history import, the no-handling window and the feeding guide. Every
/// pet and record here is invented.
/// </summary>
public class PetsHistoryApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private sealed record TimelineDto(DateOnly From, DateOnly To, DateOnly Today, List<TimelineItem> Items);

    private async Task<HttpClient> UserAsync()
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero)); // Fri Nov 20, noon in Denver
        var c = app.CreateClient();
        var res = await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        Assert.True(res.IsSuccessStatusCode);
        return c;
    }

    private static async Task<PetsOverview> OkAsync(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<PetsOverview>(Json))!;
    }

    private static async Task<Guid> AddSnakeAsync(HttpClient c, DateOnly birthday) =>
        (await OkAsync(await c.PostAsJsonAsync("/api/pets/pets", new PetRequest("Spud", "snake", birthday, null), Json))).Pets.Single(p => p.Name == "Spud").Id;

    private static readonly (string Name, string Text)[] Tables =
    [
        ("Sheet 1-Pinky.csv", "Fed,Don't handle until,Next feed\nOct 1,Oct 3,Oct 6\nOct 6,Oct 8,Oct 11\n"),
        ("Sheet 1-Fuzzy.csv", "Fuzzy (every 7 days)\nFed,Notes\nOct 13,\nOct 20,refused\n"),
        ("Sheet 1-Sheds.csv", "Shed,Length\n10/15,11 in\n11/30,12.5 in\n"),
    ];

    private static byte[] Zip()
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in Tables.Append(("__MACOSX/._Sheet 1-Pinky.csv", "junk")))
            {
                using var entry = zip.CreateEntry($"History/{name}").Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return memory.ToArray();
    }

    private static Task<HttpResponseMessage> PostFilesAsync(HttpClient c, Guid pet, bool confirm, params (string Name, byte[] Bytes)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, bytes) in files) form.Add(new ByteArrayContent(bytes), "files", name);
        form.Add(new StringContent(confirm ? "true" : "false"), "confirm");
        return c.PostAsync($"/api/pets/pets/{pet}/import", form);
    }

    private static async Task<ImportPreviewDto> ImportAsync(HttpClient c, Guid pet, bool confirm, params (string Name, byte[] Bytes)[] files)
    {
        var res = await PostFilesAsync(c, pet, confirm, files);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<ImportPreviewDto>(Json))!;
    }

    [Fact]
    public async Task History_from_a_zip_shows_a_preview_saves_on_confirm_and_a_second_import_adds_nothing()
    {
        var c = await UserAsync();
        var spud = await AddSnakeAsync(c, new DateOnly(2025, 9, 20));

        var preview = await ImportAsync(c, spud, false, ("history.zip", Zip()));
        Assert.False(preview.Saved);
        Assert.Equal(["Pinky", "Fuzzy", "Sheds"], preview.Tables.Select(t => t.Name));
        Assert.Equal((6, 0, 0), (preview.New, preview.Duplicates, preview.Problems));
        Assert.Contains("7 days after each feed", preview.NewRoutine);
        Assert.Empty((await c.GetFromJsonAsync<PetsOverview>("/api/pets", Json))!.Log);

        var saved = await ImportAsync(c, spud, true, ("history.zip", Zip()));
        Assert.True(saved.Saved);
        var o = saved.Overview!;
        var feed = Assert.Single(o.Routines);
        Assert.Equal(("Feed", RepeatKind.AfterDone, 7, new DateOnly(2025, 10, 13), new DateOnly(2025, 10, 20)),
            (feed.Name, feed.Repeat, feed.Every, feed.LastDone, feed.LastRefused));
        Assert.Equal(6, o.Log.Count);
        Assert.All(o.Log, l => Assert.False(l.ByYou));
        var pet = o.Pets.Single();
        Assert.Equal([11m, 12.5m], pet.Lengths!.Select(p => p.Value));
        Assert.Equal("Fuzzy", pet.LastPrey);

        // The same tables as separate CSVs: everything's already logged.
        var again = await ImportAsync(c, spud, false, [.. Tables.Select(t => (t.Name, Encoding.UTF8.GetBytes(t.Text)))]);
        Assert.Equal((0, 6, (string?)null), (again.New, again.Duplicates, again.NewRoutine));

        // Not someone else's pet, and not a file it can't read.
        var other = await UserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await PostFilesAsync(other, spud, false, ("history.zip", Zip()))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostFilesAsync(c, spud, false, ("notes.pdf", [1, 2, 3]))).StatusCode);
    }

    [Fact]
    public async Task After_a_feed_a_snake_isnt_handled_for_two_days_unless_you_change_it()
    {
        var c = await UserAsync();
        var spud = await AddSnakeAsync(c, new DateOnly(2024, 6, 1));
        var o = await OkAsync(await c.PostAsJsonAsync("/api/pets/routines",
            new RoutineRequest("Feed", "feed", RepeatKind.AfterDone, 7, null, null, 1, 1, 3, 3, [spud], new DateOnly(2026, 11, 12)), Json));
        var feed = o.Routines.Single().Id;
        o = await OkAsync(await c.PostAsJsonAsync("/api/pets/log", new LogRequest(feed, null, "care", new DateOnly(2026, 11, 19), "done", "small rat", null, null, null), Json));
        var pet = o.Pets.Single();
        Assert.Equal((new DateOnly(2026, 11, 19), new DateOnly(2026, 11, 21), 2), (pet.LastFed, pet.NoHandleUntil, pet.NoHandleDefault));

        // On the timeline: each day until then (today, from here), not the day he's fine again.
        var items = (await c.GetFromJsonAsync<TimelineDto>("/api/timeline?from=2026-11-20&to=2026-11-30", Json))!.Items.Where(i => i.Kind == "nohandle").ToList();
        var item = Assert.Single(items);
        Assert.Equal(("Don’t handle Spud", "Fed Thu Nov 19: fine to handle from Sat Nov 21", new DateTime(2026, 11, 20)), (item.Title, item.Detail, item.Start));

        pet = (await OkAsync(await c.PutAsJsonAsync($"/api/pets/pets/{spud}", new PetRequest("Spud", "snake", new DateOnly(2024, 6, 1), null, 3), Json))).Pets.Single();
        Assert.Equal((3, new DateOnly(2026, 11, 22)), (pet.NoHandleDays, pet.NoHandleUntil));
        pet = (await OkAsync(await c.PutAsJsonAsync($"/api/pets/pets/{spud}", new PetRequest("Spud", "snake", new DateOnly(2024, 6, 1), null, 0), Json))).Pets.Single();
        Assert.Null(pet.NoHandleUntil);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await c.PutAsJsonAsync($"/api/pets/pets/{spud}", new PetRequest("Spud", "snake", new DateOnly(2024, 6, 1), null, 30), Json)).StatusCode);
    }

    [Fact]
    public async Task The_feeding_guide_sets_the_window_says_when_to_move_up_and_a_row_picked_by_hand_wins()
    {
        var c = await UserAsync();
        var spud = await AddSnakeAsync(c, new DateOnly(2025, 5, 20)); // 18 months old
        var o = await OkAsync(await c.PostAsJsonAsync("/api/pets/routines",
            new RoutineRequest("Feed", "feed", RepeatKind.AfterDone, 7, null, null, 1, 1, 3, 3, [spud], null), Json));
        var feed = o.Routines.Single().Id;
        await OkAsync(await c.PostAsJsonAsync("/api/pets/log", new LogRequest(feed, null, "care", new DateOnly(2026, 11, 19), "done", "small rat", null, null, null), Json));

        await OkAsync(await c.PostAsJsonAsync($"/api/pets/pets/{spud}/guide", new GuideRequest(3, 12, null, null, null, null, "Small rat", "25-45 g", 7, 10), Json));
        o = await OkAsync(await c.PostAsJsonAsync($"/api/pets/pets/{spud}/guide", new GuideRequest(12, 30, null, null, null, null, "Medium rat", null, 10, 14), Json));
        var pet = o.Pets.Single();
        Assert.Equal(("Medium rat", false, "Medium rat"), (pet.Feeding!.Prey, pet.Feeding.ByHand, pet.Feeding.MoveUp));
        // Fed on the 19th, every 10-14 days: no early flex, four days late is fine.
        var routine = o.Routines.Single();
        Assert.Equal((new DateOnly(2026, 11, 29), new DateOnly(2026, 11, 29), new DateOnly(2026, 12, 3)), (routine.Next.Planned, routine.Next.WindowStart, routine.Next.WindowEnd));
        Assert.Contains("Every 10–14 days after a feed", routine.FromGuide);

        // Picked by hand: the small rat row, until it's deleted.
        var small = pet.Guide!.First(g => g.Prey == "Small rat").Id;
        o = await OkAsync(await c.PutAsJsonAsync($"/api/pets/pets/{spud}/guide/pick", new GuidePickRequest(small), Json));
        Assert.Equal(("Small rat", true, (string?)null), (o.Pets.Single().Feeding!.Prey, o.Pets.Single().Feeding!.ByHand, o.Pets.Single().Feeding!.MoveUp));
        Assert.Equal((new DateOnly(2026, 11, 26), new DateOnly(2026, 11, 29)), (o.Routines.Single().Next.WindowStart, o.Routines.Single().Next.WindowEnd));
        var other = await UserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/pets/guide/{small}")).StatusCode);
        o = await OkAsync(await c.DeleteAsync($"/api/pets/guide/{small}"));
        Assert.Equal(("Medium rat", false), (o.Pets.Single().Feeding!.Prey, o.Pets.Single().Feeding!.ByHand));

        // A typed row is checked; a CSV replaces the guide, or says which row it can't use.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await c.PostAsJsonAsync($"/api/pets/pets/{spud}/guide", new GuideRequest(null, null, null, null, null, null, "Hopper", null, 14, 10), Json)).StatusCode);
        var bad = await PostGuideAsync(c, spud, "Age,Prey,Feed every\n0-12 mo,Small rat,7-10\n12+ mo,Large rat,often\n");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("Row 3", await bad.Content.ReadAsStringAsync());
        o = await OkAsync(await PostGuideAsync(c, spud, "Age,Prey,Feed every\n0-12 mo,Small rat,7-10\n12+ mo,Large rat,14-21\n,,\n"));
        pet = o.Pets.Single();
        Assert.Equal(["Small rat", "Large rat"], pet.Guide!.Select(g => g.Prey));
        Assert.Equal(("Large rat", "Large rat"), (pet.Feeding!.Prey, pet.Feeding.MoveUp));
    }

    private static Task<HttpResponseMessage> PostGuideAsync(HttpClient c, Guid pet, string csv)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "guide.csv" } };
        return c.PostAsync($"/api/pets/pets/{pet}/guide/import", form);
    }
}
