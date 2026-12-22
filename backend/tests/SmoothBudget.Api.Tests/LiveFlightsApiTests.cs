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
using SmoothBudget.Core.Tests;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Live flight data (plan 5.4, L7, DECISIONS.md 412), against made-up recorded answers, never the real service. The
/// schedule is PayFixtures' February 2027: on Thursday 02-04 you report 12:15 in Denver (19:15Z) and fly 1101 DEN-COS
/// 13:00 (20:00Z) on N100AA, 1102 back, and 1103 DEN-YQR 18:00-21:30 (01:00Z-03:30Z) to the night's hotel.
/// </summary>
public class LiveFlightsApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private async Task<(HttpClient C, Guid Household, string Endpoint)> UserAsync(DateTimeOffset now, string? code = "tst")
    {
        app.Clock.SetUtcNow(now);
        app.FlightData.Rules.Clear();
        app.LiveFeed.Rules.Clear();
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
        if (code is not null)
            Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/live-settings", new LiveSettingsRequest(code, null, null), Json)).StatusCode);
        var household = (await c.GetFromJsonAsync<MeResponse>("/api/auth/me", Json))!.HouseholdId;
        return (c, household, endpoint);
    }

    private async Task<int> RunAsync(Guid household)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FlightWatchService>().RunAsync(household, CancellationToken.None);
    }

    private List<SmoothBudget.Api.Notifications.PushMessage> Pushes(string endpoint, string tag) =>
        app.Push.Sent.Where(p => p.Endpoint == endpoint && p.Message.Tag == tag).Select(p => p.Message).ToList();

    private static Task<NextFlightDto?> NextAsync(HttpClient c) => c.GetFromJsonAsync<NextFlightDto>("/api/flights/next", Json);

    private static Dictionary<string, object?> Airport(string code, string zone) =>
        new() { ["code"] = "K" + code, ["code_iata"] = code, ["code_lid"] = code, ["timezone"] = zone };

    private static Dictionary<string, object?> Flight(
        string ident, string id, (string Code, string Zone) from, (string Code, string Zone) to, string scheduledOut, string scheduledIn, string? tail,
        string? inbound = null, string? estimatedIn = null, string? actualOut = null, string? actualOff = null) => new()
    {
        ["ident"] = ident, ["ident_iata"] = ident, ["fa_flight_id"] = id, ["registration"] = tail, ["aircraft_type"] = "CRJ7",
        ["inbound_fa_flight_id"] = inbound, ["status"] = "Scheduled", ["cancelled"] = false,
        ["origin"] = Airport(from.Code, from.Zone), ["destination"] = Airport(to.Code, to.Zone),
        ["scheduled_out"] = scheduledOut, ["estimated_out"] = scheduledOut, ["actual_out"] = actualOut, ["actual_off"] = actualOff,
        ["scheduled_in"] = scheduledIn, ["estimated_in"] = estimatedIn ?? scheduledIn,
    };

    private static string Flights(params Dictionary<string, object?>[] flights) => JsonSerializer.Serialize(new { flights, links = (object?)null, num_pages = 1 });

    private static readonly (string, string) Den = ("DEN", "America/Denver"), Cos = ("COS", "America/Denver"), Yqr = ("YQR", "America/Regina"), Slc = ("SLC", "America/Denver");

    [Fact]
    public async Task A_tail_change_pushes_once_a_late_plane_pushes_and_your_tail_wins()
    {
        var (c, household, endpoint) = await UserAsync(new DateTimeOffset(2027, 2, 4, 15, 0, 0, TimeSpan.Zero));
        app.FlightData.Rules["flights/TST1101?"] = Flights(Flight("TST1101", "TST1101-1", Den, Cos, "2027-02-04T20:00:00Z", "2027-02-04T20:50:00Z", "N200BB", inbound: "TST1099-1"));

        // Before anything is checked, the leg shows the schedule's tail.
        var before = (await NextAsync(c))!;
        Assert.Equal("1101", before.Leg!.Flight);
        Assert.Equal(("N100AA", "schedule"), (before.Leg.Tail, before.Leg.TailSource));

        Assert.True(await RunAsync(household) > 0);
        Assert.All(app.FlightData.Requests, r => Assert.Equal("test-key", r.Headers.GetValues("x-apikey").Single()));
        var tail = Assert.Single(Pushes(endpoint, "tail"));
        Assert.Equal("Today's 13:00 to COS is now N200BB (was N100AA).", tail.Body);

        var next = (await NextAsync(c))!;
        // Flight data's CRJ7 could be a CRJ550 or a CRJ700: no type until the plane's registry entry is known (L13).
        Assert.Equal(("N200BB", "live", "N100AA", (string?)null), (next.Leg!.Tail, next.Leg.TailSource, next.Leg.TailFrom, next.Leg.Aircraft));
        Assert.Equal("on", next.Data.State);
        // The trip's leg row shows the plane too.
        var trip = (await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?year=2027&month=2&key={Uri.EscapeDataString("T1001 02/04")}", Json))!;
        Assert.Equal("N200BB", trip.Days[0].Legs[0].Flown!.Tail);

        // An hour on: checked again, and no second push for the same change.
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 4, 16, 0, 0, TimeSpan.Zero));
        await RunAsync(household);
        Assert.Single(Pushes(endpoint, "tail"));

        // 90 minutes before departure, the plane coming in is watched: 5 minutes late is quiet, 20 minutes pushes.
        app.FlightData.Rules["flights/TST1099-1?"] = Flights(Flight("TST1099", "TST1099-1", Slc, Den, "2027-02-04T18:00:00Z", "2027-02-04T19:20:00Z", "N200BB",
            estimatedIn: "2027-02-04T19:25:00Z", actualOut: "2027-02-04T18:02:00Z", actualOff: "2027-02-04T18:10:00Z"));
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 4, 18, 30, 0, TimeSpan.Zero));
        await RunAsync(household);
        Assert.Empty(Pushes(endpoint, "planelate"));
        app.FlightData.Rules["flights/TST1099-1?"] = Flights(Flight("TST1099", "TST1099-1", Slc, Den, "2027-02-04T18:00:00Z", "2027-02-04T19:20:00Z", "N200BB",
            estimatedIn: "2027-02-04T19:40:00Z", actualOut: "2027-02-04T18:02:00Z", actualOff: "2027-02-04T18:10:00Z"));
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 4, 18, 45, 0, TimeSpan.Zero));
        await RunAsync(household);
        var late = Assert.Single(Pushes(endpoint, "planelate"));
        Assert.Equal("Today's 13:00 to COS: its plane (N200BB from SLC) now lands at 12:40, 20 minutes later than before.", late.Body);
        var inbound = (await NextAsync(c))!.Leg!.Inbound!;
        Assert.Equal(("TST1099", "SLC", "12:40", true, 20, 20), (inbound.Flight, inbound.From, inbound.Lands, inbound.Left, inbound.LateMinutes, inbound.SpareMinutes));

        // Your tail wins until departure; a tail that isn't letters and numbers is refused.
        var id = next.Leg.Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/flights/legs/{id}/tail", new TailRequest("!"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync($"/api/flights/legs/{id}/tail", new TailRequest("n300cc"), Json)).StatusCode);
        Assert.Equal(("N300CC", "yours"), ((await NextAsync(c))!.Leg!.Tail, (await NextAsync(c))!.Leg!.TailSource));
    }

    [Fact]
    public async Task The_plane_staying_overnight_comes_from_its_next_flight_and_you_can_say_otherwise()
    {
        // 15:00 in Denver: the day's last leg (1103 to YQR, landing 21:30 there) is "RON likely" before any data.
        var (c, household, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 22, 0, 0, TimeSpan.Zero));
        var guess = (await NextAsync(c))!.Later.Single(l => l.Flight == "1103");
        Assert.Equal(("likely", "guess"), (guess.Ron!.State, guess.Ron.Source));
        Assert.Equal(["Dump the ice", "Lock the liquor", "Lock the BOB"], guess.Ron.Checklist);

        app.FlightData.Rules["flights/TST1103?"] = Flights(Flight("TST1103", "TST1103-1", Den, Yqr, "2027-02-05T01:00:00Z", "2027-02-05T03:30:00Z", "N100AA"));
        app.FlightData.Rules["flights/N100AA?ident_type=registration"] = Flights(
            Flight("TST1103", "TST1103-1", Den, Yqr, "2027-02-05T01:00:00Z", "2027-02-05T03:30:00Z", "N100AA"),
            Flight("TST1188", "TST1188-1", Yqr, Den, "2027-02-05T13:00:00Z", "2027-02-05T14:40:00Z", "N100AA"));
        await RunAsync(household);
        var leg = (await NextAsync(c))!.Later.Single(l => l.Flight == "1103");
        Assert.Equal(("yes", "data", "TST1188", "Fri 07:00"), (leg.Ron!.State, leg.Ron.Source, leg.Ron.NextFlight, leg.Ron.NextOut));

        // Checking items off keeps only the list's own; your "no" wins over the data.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync($"/api/flights/legs/{leg.Id}/checklist", new ChecklistRequest(["Dump the ice", "Something else"]), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync($"/api/flights/legs/{leg.Id}/ron", new RonMarkRequest("no"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/flights/legs/{leg.Id}/ron", new RonMarkRequest("maybe"), Json)).StatusCode);
        var mine = (await c.GetFromJsonAsync<NextFlightDto>($"/api/flights/legs/{leg.Id}", Json))!.Leg!.Ron!;
        Assert.Equal(("no", "yours"), (mine.State, mine.Source));
        Assert.Equal(["Dump the ice"], mine.Checked);

        // Your own checklist replaces the default one.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/live-settings", new LiveSettingsRequest("TST", ["Ice out", "Carts locked"], 21), Json)).StatusCode);
        var settings = (await c.GetFromJsonAsync<LiveSettingsDto>("/api/flights/live-settings", Json))!;
        Assert.Equal(("TST", 21), (settings.OperatorCode, settings.RonAfterHour));
        Assert.Equal(["Ice out", "Carts locked"], settings.RonChecklist);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/flights/live-settings", new LiveSettingsRequest("TOOLONG", null, null), Json)).StatusCode);
    }

    [Fact]
    public async Task Without_an_airline_code_or_past_the_monthly_cap_nothing_is_asked_and_the_schedule_shows()
    {
        var (c, household, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 15, 0, 0, TimeSpan.Zero), code: null);
        var asked = app.FlightData.Requests.Count;
        Assert.Equal(0, await RunAsync(household));
        var next = (await NextAsync(c))!;
        Assert.Equal("nocode", next.Data.State);
        Assert.Equal(("N100AA", "schedule"), (next.Leg!.Tail, next.Leg.TailSource));

        // This month's cap is used up: no calls, and it says so.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlRawAsync("""INSERT INTO "FlightDataUsage" ("Month", "Mils", "Calls") VALUES ('2027-02', 30000, 3000) ON CONFLICT ("Month") DO UPDATE SET "Mils" = 30000""");
        }
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/live-settings", new LiveSettingsRequest("TST", null, null), Json)).StatusCode);
            await RunAsync(household);
            Assert.Equal(asked, app.FlightData.Requests.Count);
            next = (await NextAsync(c))!;
            Assert.Equal("capped", next.Data.State);
            Assert.Equal(3000, next.Data.UsedCents);
            Assert.Contains("paused until Mar 1", next.Data.Note);
            Assert.Equal(("N100AA", "schedule"), (next.Leg!.Tail, next.Leg.TailSource));
        }
        finally
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().FlightDataUsage.Where(u => u.Month == "2027-02").ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task The_plane_s_position_comes_from_the_free_feed_then_the_service_while_flying()
    {
        var (c, household, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 20, 20, 0, TimeSpan.Zero));
        app.FlightData.Rules["flights/TST1101?"] = Flights(Flight("TST1101", "TST1101-1", Den, Cos, "2027-02-04T20:00:00Z", "2027-02-04T20:50:00Z", "N100AA",
            actualOut: "2027-02-04T20:01:00Z", actualOff: "2027-02-04T20:12:00Z"));
        await RunAsync(household);
        var leg = (await NextAsync(c))!.Leg!;
        Assert.Equal(("1101", "air", "13:01", "13:12"), (leg.Flight, leg.Phase, leg.ActualOut, leg.ActualOff));

        app.LiveFeed.Rules["reg/N100AA"] = """{"ac":[{"r":"N100AA","lat":39.3,"lon":-104.7,"alt_baro":17000,"gs":310.4,"track":176.2,"seen_pos":2.0}],"now":0,"total":1}""";
        var feed = (await c.GetFromJsonAsync<PlanePosition>($"/api/flights/legs/{leg.Id}/position", Json))!;
        Assert.Equal(("feed", 39.3, 17000, 310, false), (feed.Source, feed.Lat, feed.AltitudeFeet, feed.SpeedKnots, feed.OnGround));
        Assert.Equal(0, app.FlightData.Count("TST1101-1/position"));

        // The feed can't see it (and asks again only after 20 seconds): the service's position, in hundreds of feet.
        app.LiveFeed.Rules["reg/N100AA"] = """{"ac":[],"now":0,"total":0}""";
        app.FlightData.Rules["flights/TST1101-1/position"] = """{"fa_flight_id":"TST1101-1","last_position":{"latitude":39.1,"longitude":-104.72,"altitude":150,"groundspeed":290,"heading":180,"timestamp":"2027-02-04T20:21:00Z"}}""";
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 4, 20, 21, 0, TimeSpan.Zero));
        var paid = (await c.GetFromJsonAsync<PlanePosition>($"/api/flights/legs/{leg.Id}/position", Json))!;
        Assert.Equal(("service", 39.1, 15000), (paid.Source, paid.Lat, paid.AltitudeFeet));
        // Kept 5 minutes: asking again doesn't pay again.
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 4, 20, 22, 0, TimeSpan.Zero));
        await c.GetFromJsonAsync<PlanePosition>($"/api/flights/legs/{leg.Id}/position", Json);
        Assert.Equal(1, app.FlightData.Count("TST1101-1/position"));
    }

    [Fact]
    public async Task The_feed_seeing_the_plane_take_off_and_land_moves_the_phase_and_keeps_a_trail()
    {
        // Left the gate at 20:01Z, and the service doesn't have the takeoff yet.
        var (c, household, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 20, 5, 0, TimeSpan.Zero));
        app.FlightData.Rules["flights/TST1101?"] = Flights(Flight("TST1101", "TST1101-7", Den, Cos, "2027-02-04T20:00:00Z", "2027-02-04T20:50:00Z", "N300CC",
            actualOut: "2027-02-04T20:01:00Z"));
        await RunAsync(household);
        var leg = (await NextAsync(c))!.Leg!;
        Assert.Equal("out", leg.Phase);

        // The feed sees it climbing: in the air now, with the first point of its trail, and the service is due at once.
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 4, 20, 16, 0, TimeSpan.Zero));
        app.LiveFeed.Rules["reg/N300CC"] = """{"ac":[{"r":"N300CC","lat":39.5,"lon":-104.8,"alt_baro":9000,"gs":250.0,"track":170.0,"baro_rate":2100,"seen_pos":1.0}]}""";
        var up = (await c.GetFromJsonAsync<PositionDto>($"/api/flights/legs/{leg.Id}/position", Json))!;
        Assert.Equal(("air", 2100, 1), (up.Phase, up.ClimbFpm, up.Trail.Count));
        Assert.Equal("air", (await NextAsync(c))!.Leg!.Phase);
        using (var scope = app.Services.CreateScope())
        {
            var w = await scope.ServiceProvider.GetRequiredService<AppDbContext>().LegWatches.AsNoTracking().SingleAsync(x => x.Id == leg.Id);
            Assert.True(w.NextCheckUtc <= new DateTime(2027, 2, 4, 20, 16, 0, DateTimeKind.Utc));
        }
        // The service still has no takeoff on its next check: the one the feed saw stands.
        await RunAsync(household);
        Assert.Equal("air", (await NextAsync(c))!.Leg!.Phase);

        // Higher up 30 seconds later: a second point. Then nothing sees it: where the trail last had it.
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 4, 20, 16, 40, TimeSpan.Zero));
        app.LiveFeed.Rules["reg/N300CC"] = """{"ac":[{"r":"N300CC","lat":39.3,"lon":-104.75,"alt_baro":15000,"gs":300.0,"track":170.0,"seen_pos":1.0}]}""";
        Assert.Equal(2, (await c.GetFromJsonAsync<PositionDto>($"/api/flights/legs/{leg.Id}/position", Json))!.Trail.Count);
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 4, 20, 17, 20, TimeSpan.Zero));
        app.LiveFeed.Rules["reg/N300CC"] = """{"ac":[]}""";
        app.FlightData.Rules["flights/TST1101-7/position"] = """{"fa_flight_id":"TST1101-7"}""";
        var gone = (await c.GetFromJsonAsync<PositionDto>($"/api/flights/legs/{leg.Id}/position", Json))!;
        Assert.Equal(("trail", 39.3, 15000), (gone.Source, gone.Lat, gone.AltitudeFeet));

        // On the ground at the other end: landed.
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 4, 20, 45, 0, TimeSpan.Zero));
        app.LiveFeed.Rules["reg/N300CC"] = """{"ac":[{"r":"N300CC","lat":38.8,"lon":-104.7,"alt_baro":"ground","gs":12.0,"track":90.0,"seen_pos":1.0}]}""";
        Assert.Equal("landed", (await c.GetFromJsonAsync<PositionDto>($"/api/flights/legs/{leg.Id}/position", Json))!.Phase);
    }

    [Fact]
    public void Checks_tighten_toward_departure_and_stop_once_it_s_in()
    {
        var dep = new DateTime(2027, 2, 4, 20, 0, 0, DateTimeKind.Utc);
        var w = new LegWatch { Flight = "1", Origin = "DEN", Destination = "COS", ReportUtc = dep.AddMinutes(-45) };
        DateTime? At(DateTime now, bool bring = false) => FlightWatchService.NextCheck(w, now, dep, bring);
        // A day ahead, before the 12 hours before report: once a day, but not past the start of those 12 hours.
        Assert.Equal(dep.AddMinutes(-45).AddHours(-12), At(dep.AddHours(-30)));
        Assert.Equal(dep.AddHours(-4), At(dep.AddHours(-5)));
        Assert.Equal(dep.AddHours(-2).AddMinutes(15), At(dep.AddHours(-2)));
        Assert.Equal(dep.AddHours(-2).AddMinutes(30), At(dep.AddHours(-2), bring: true));
        Assert.Equal(dep.AddMinutes(-25), At(dep.AddMinutes(-30)));
        // Too far out for the service to list it: wait until it can.
        Assert.Equal(dep - FlightWatchService.Visible, At(dep.AddDays(-3)));
        w.ActualOutUtc = dep;
        w.ScheduledInUtc = dep.AddMinutes(50);
        // Left the gate (L13): every 15 minutes until it takes off, then every 20 in the air (DECISIONS.md 455), so the
        // arrival estimate follows the flight, never past 10 minutes after it's due in.
        Assert.Equal(dep.AddMinutes(35), At(dep.AddMinutes(20)));
        w.ActualOffUtc = dep.AddMinutes(12);
        Assert.Equal(dep.AddMinutes(40), At(dep.AddMinutes(20)));
        Assert.Equal(dep.AddMinutes(60), At(dep.AddMinutes(45)));
        w.ActualInUtc = dep.AddMinutes(48);
        Assert.Null(At(dep.AddMinutes(60)));
    }
}
