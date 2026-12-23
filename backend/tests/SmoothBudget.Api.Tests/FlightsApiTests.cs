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
using SmoothBudget.Core.Pay;
using SmoothBudget.Core.Tests;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Smooth Flights L5 (plan 5.4, DECISIONS.md 390–393): trips and their pages from an imported schedule, crew kept
/// encrypted and owner-only, overnight pages with places, the leave-by setting, and Stats. Everything is invented
/// (PayFixtures' February 2027).
/// </summary>
public class FlightsApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private async Task<HttpClient> UserAsync(bool withSchedule = true)
    {
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 10, 18, 0, 0, TimeSpan.Zero)); // 11:00 in Denver, between the two trips
        var c = app.CreateClient();
        await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        if (withSchedule) Assert.Equal(HttpStatusCode.OK, (await ImportAsync(c, PayFixtures.Text)).StatusCode);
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

    private static Task<TripDto?> TripAsync(HttpClient c, string key) =>
        c.GetFromJsonAsync<TripDto>($"/api/flights/trip?year=2027&month=2&key={Uri.EscapeDataString(key)}", Json);

    [Fact]
    public async Task Trips_come_from_the_schedule_with_their_legs_overnights_crew_and_pay()
    {
        var c = await UserAsync();

        var home = (await c.GetFromJsonAsync<FlightsHomeDto>("/api/flights", Json))!;
        Assert.True(home.HasSchedule);
        Assert.Null(home.Now);
        Assert.Equal(("T1002", 4 * 1440 + 135, (string?)null), (home.Next!.Code, home.MinutesToReport, home.LeaveBy)); // report Sun 13:15
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/flights/settings", new FlightSettingsRequest(-5), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/settings", new FlightSettingsRequest(90), Json)).StatusCode);
        Assert.Equal("11:45", (await c.GetFromJsonAsync<FlightsHomeDto>("/api/flights", Json))!.LeaveBy);

        var months = (await c.GetFromJsonAsync<List<TripMonthDto>>("/api/flights/trips", Json))!;
        var feb = Assert.Single(months);
        Assert.Equal([("T1001", "done"), ("T1002", "upcoming")], feb.Trips.Select(t => (t.Code, t.Status)));
        Assert.Equal(["YQR", "PIR", "RAP"], feb.Trips[0].Overnights);
        Assert.Equal((4, 10), (feb.Trips[0].Days, feb.Trips[0].Legs));

        var t = (await TripAsync(c, "T1001 02/04"))!;
        var day1 = t.Days[0];
        Assert.Equal(("12:15", "21:45", 510), (day1.Report, day1.Release, day1.DutyMinutes));
        Assert.Equal(("1101", "N100AA", 40, (string?)null), (day1.Legs[0].Flight, day1.Legs[0].Tail, day1.Legs[0].TurnMinutes, day1.Legs[0].Aircraft)); // no type from the text (L13)
        Assert.InRange(day1.Legs[0].Miles!.Value, 70, 76);
        Assert.Equal(("YQR", "Test Hotel One", 615), (day1.Overnight!.Airport, day1.Overnight.Hotel, day1.Overnight.LayoverMinutes));
        Assert.Equal(("PIR", (string?)null), (t.Days[1].Overnight!.Airport, t.Days[1].Overnight!.Hotel));
        Assert.Null(t.Days[3].Overnight); // home after the last day
        Assert.Equal([("Pretend Captain", "CA", "1"), ("Pretend Officer", "FO", "1")], t.Crew.Select(x => (x.Name, x.Position, x.Legs)));
        Assert.Equal(Hm.Pay(4311, 2_25), t.Pay!.PerDiemCents); // per diem for the time away from base
        Assert.Equal(t.Pay.CreditCents + t.Pay.BoardingCents + t.Pay.PerDiemCents, t.Pay.TotalCents);
        Assert.Equal((80, (long)Math.Round(t.Pay.TotalCents * 0.8m, MidpointRounding.AwayFromZero)), (t.Pay.FlatNetPercent, t.Pay.AfterTaxCents)); // no stubs yet
        Assert.Contains(t.Airports, a => a.Code == "DEN" && a.Lat is > 39 and < 40);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/flights/trip?year=2027&month=2&key=NOPE")).StatusCode);

        // Days links each trip to its page.
        var timeline = await c.GetFromJsonAsync<JsonElement>("/api/timeline?from=2027-02-01&to=2027-02-28", Json);
        Assert.Contains(timeline.GetProperty("items").EnumerateArray(), i => i.GetProperty("link").GetString() == "#/flights/trip/2027-02/T1001%2002%2F04");
    }

    [Fact]
    public async Task Crew_is_encrypted_owner_only_and_matched_across_imports()
    {
        var c = await UserAsync();
        var crew = (await c.GetFromJsonAsync<List<CrewListItemDto>>("/api/flights/crew", Json))!;
        Assert.Equal(["Also Pretend", "Another Pretend", "Pretend Captain", "Pretend Officer"], crew.Select(x => x.Name).Order());
        var captain = crew.Single(x => x.Name == "Pretend Captain");
        Assert.Equal(("CA", 1, new DateOnly(2027, 2, 7), (DateOnly?)null), (captain.Positions, captain.Trips, captain.Last, captain.Next));
        var detail = (await c.GetFromJsonAsync<CrewDetailDto>($"/api/flights/crew/{captain.Id}", Json))!;
        Assert.Equal("T1001", Assert.Single(detail.Trips).Code);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await db.CrewMembers.AsNoTracking().Where(m => crew.Select(x => x.Id).Contains(m.Id)).ToListAsync();
            Assert.Equal(4, stored.Count);
            Assert.All(stored, m => Assert.DoesNotContain("Pretend", m.NameEncrypted + m.NameKey));
            var months = await db.ScheduleMonths.AsNoTracking().Where(m => m.Year == 2027 && m.Month == 2).Select(m => m.Json).ToListAsync();
            Assert.All(months, j => Assert.DoesNotContain("Pretend", j));
        }

        // Re-importing the month matches the same people instead of adding them again.
        await ImportAsync(c, PayFixtures.Text);
        Assert.Equal(crew.Select(x => x.Id).Order(), (await c.GetFromJsonAsync<List<CrewListItemDto>>("/api/flights/crew", Json))!.Select(x => x.Id).Order());

        // Nobody else sees them, or the trip.
        var other = await UserAsync(withSchedule: false);
        Assert.Empty((await other.GetFromJsonAsync<List<CrewListItemDto>>("/api/flights/crew", Json))!);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/flights/crew/{captain.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/api/flights/trip?year=2027&month=2&key=T1001%2002%2F04")).StatusCode);
        Assert.False((await other.GetFromJsonAsync<FlightsHomeDto>("/api/flights", Json))!.HasSchedule);

        // Removing the month takes its crew seats with it.
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync("/api/payday/schedule/2027/2")).StatusCode);
        Assert.Empty((await c.GetFromJsonAsync<List<CrewListItemDto>>("/api/flights/crew", Json))!);
    }

    [Fact]
    public async Task Overnights_are_kept_with_what_they_have_notes_and_places()
    {
        var c = await UserAsync();
        var list = (await c.GetFromJsonAsync<List<OvernightListItemDto>>("/api/flights/overnights", Json))!;
        Assert.Equal(["JLN", "PIR", "RAP", "YQR"], list.Select(o => o.Airport).Order());
        var yqr = list.Single(o => o.Airport == "YQR");
        Assert.Equal(("Test Hotel One", 1, new DateOnly(2027, 2, 4)), (yqr.Hotel, yqr.Nights, yqr.Last));
        var jln = list.Single(o => o.Airport == "JLN");
        Assert.Equal((0, new DateOnly(2027, 2, 14)), (jln.Nights, jln.Next)); // two nights coming up, the first on the 14th

        var put = await c.PutAsJsonAsync($"/api/flights/overnights/{yqr.Id}", new OvernightRequest(
            Rating: 4, HotelPhone: "555-0101", Breakfast: "free", BreakfastTimes: " 6–9 ", BreakfastRating: 3, ShuttleBy: "third", ShuttleName: " Hotel van ",
            ShuttlePhone: " 555-0100 ", Microwave: "hotel", MicrowaveWhere: "Lobby",
            Fridge: "room", Gym: "yes", GymEquipment: "Treadmill", Pool: "none", Notes: "Quiet rooms on 3", Lat: 50.45, Lon: -104.61), Json);
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        var o = (await put.Content.ReadFromJsonAsync<OvernightDto>(Json))!;
        Assert.Equal((4, "555-0101", "free", "6–9", 3), (o.Rating, o.HotelPhone, o.Breakfast, o.BreakfastTimes, o.BreakfastRating));
        Assert.Equal(("third", "Hotel van", "555-0100"), (o.ShuttleBy, o.ShuttleName, o.ShuttlePhone));
        Assert.Equal(("hotel", "Lobby", "room", "yes", "Treadmill", "none"), (o.Microwave, o.MicrowaveWhere, o.Fridge, o.Gym, o.GymEquipment, o.Pool));
        Assert.Equal(("Regina", "Quiet rooms on 3", (double?)50.45), (o.City, o.Notes, o.Lat));

        // A detail goes with its choice: no breakfast has no times or rating, a hotel-run shuttle no company, a microwave in the
        // room no place, no gym no equipment.
        o = (await (await c.PutAsJsonAsync($"/api/flights/overnights/{yqr.Id}", new OvernightRequest(
            Breakfast: "none", BreakfastTimes: "6–9", BreakfastRating: 3, ShuttleBy: "hotel", ShuttleName: "Van co", ShuttlePhone: "555-0100",
            Microwave: "room", MicrowaveWhere: "Lobby", Gym: "none", GymEquipment: "Treadmill"), Json)).Content.ReadFromJsonAsync<OvernightDto>(Json))!;
        Assert.Equal(("none", (string?)null, (int?)null, "room", (string?)null, "none", (string?)null), (o.Breakfast, o.BreakfastTimes, o.BreakfastRating, o.Microwave, o.MicrowaveWhere, o.Gym, o.GymEquipment));
        Assert.Equal(("hotel", (string?)null, (string?)null), (o.ShuttleBy, o.ShuttleName, o.ShuttlePhone));
        Assert.Equal(((int?)null, (string?)null, (double?)null), (o.Rating, o.Notes, o.Lat)); // the whole hotel is sent: left out is cleared

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/flights/overnights/{yqr.Id}", new OvernightRequest(Lat: 50), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/flights/overnights/{yqr.Id}", new OvernightRequest(Microwave: "car"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/flights/overnights/{yqr.Id}", new OvernightRequest(ShuttleBy: "bus"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/flights/overnights/{yqr.Id}", new OvernightRequest(Breakfast: "free", BreakfastRating: 0), Json)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"/api/flights/overnights/{yqr.Id}/places", new PlaceRequest(" ", null, null, null), Json)).StatusCode);
        var add = await c.PostAsJsonAsync($"/api/flights/overnights/{yqr.Id}/places", new PlaceRequest("Taco place", "Two blocks north", 50.451, -104.612), Json);
        var place = (await add.Content.ReadFromJsonAsync<PlaceDto>(Json))!;
        Assert.Equal(("Taco place", "Two blocks north", (double?)50.451), (place.Name, place.Notes, place.Lat));
        var edited = (await (await c.PutAsJsonAsync($"/api/flights/places/{place.Id}", new PlaceRequest("Taco place", null, null, null), Json)).Content.ReadFromJsonAsync<PlaceDto>(Json))!;
        Assert.Equal(((string?)null, (double?)null), (edited.Notes, edited.Lat));
        Assert.Equal(1, (await c.GetFromJsonAsync<List<OvernightListItemDto>>("/api/flights/overnights", Json))!.Single(x => x.Id == yqr.Id).Places);

        var other = await UserAsync(withSchedule: false);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/flights/overnights/{yqr.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/flights/places/{place.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/flights/places/{place.Id}")).StatusCode);
    }

    [Fact]
    public async Task Stats_count_only_what_has_flown()
    {
        var c = await UserAsync();
        var s = (await c.GetFromJsonAsync<StatsDto>("/api/flights/stats?range=all", Json))!;
        // T1001 has flown; T1002 (from the 14th) hasn't.
        Assert.Equal((1, 10, 0, 4, 1078), (s.Trips, s.Flights, s.Deadheads, s.DutyDays, s.CreditMinutes));
        Assert.Equal(4, s.DaysAway);
        Assert.Equal(14 * 60 + 51, s.BlockMinutes);
        Assert.Equal("DEN", s.Airports[0].Code); // landed there the most
        Assert.Empty(s.Aircraft); // the text export gives no types (L13)
        Assert.Equal(["PIR", "RAP", "YQR"], s.OvernightCities.Select(x => x.Label).Order());
        Assert.Equal(("1103", "DEN", "YQR"), (s.Longest!.Flight, s.Longest.Origin, s.Longest.Destination));
        Assert.True(s.Miles > 2000);
        Assert.Equal(["Pretend Captain", "Pretend Officer"], s.Crew.Select(x => x.Label).Order());
        Assert.Equal(("T1001", 510), (s.LongestDuty!.Code, s.LongestDuty.DutyMinutes));

        Assert.Equal(10, (await c.GetFromJsonAsync<StatsDto>("/api/flights/stats?range=month", Json))!.Flights);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/flights/stats?range=forever")).StatusCode);
    }

    [Fact]
    public async Task The_demo_has_trips_with_crew_and_an_overnight_with_places()
    {
        var c = app.CreateClient();
        Assert.True((await c.PostAsync("/api/auth/demo", null)).IsSuccessStatusCode);
        var months = (await c.GetFromJsonAsync<List<TripMonthDto>>("/api/flights/trips", Json))!;
        var first = months.SelectMany(m => m.Trips).First();
        var t = (await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?year={first.Year}&month={first.Month}&key={Uri.EscapeDataString(first.Key)}", Json))!;
        Assert.Equal(["CA", "FO"], t.Crew.Select(x => x.Position));
        Assert.Equal("Riverside Suites", t.Days[0].Overnight!.Hotel);
        var pir = (await c.GetFromJsonAsync<OvernightDto>($"/api/flights/overnights/{t.Days[0].Overnight!.Id}", Json))!;
        Assert.Equal(3, pir.Places.Count);
        Assert.Equal(75, (await c.GetFromJsonAsync<FlightsHomeDto>("/api/flights", Json))!.LeaveMinutes);

        // Crew reviews (L6): the last trip that ended has its captain reviewed and one left, and the next trip shows the notes.
        var tasks = (await c.GetFromJsonAsync<List<SmoothBudget.Api.Life.TaskItem>>("/api/tasks", Json))!;
        Assert.Equal(new SmoothBudget.Api.Life.TaskProgress(1, 2), Assert.Single(tasks, x => x.Source == "flights").Progress);
        var next = (await c.GetFromJsonAsync<FlightsHomeDto>("/api/flights", Json))!.Next!;
        var nextTrip = (await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?year={next.Year}&month={next.Month}&key={Uri.EscapeDataString(next.Key)}", Json))!;
        Assert.Contains("Great to fly with", nextTrip.Crew.Single(x => x.Position == "CA").Past!.Tags);
    }
}
