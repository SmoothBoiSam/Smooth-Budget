using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Flights;
using SmoothBudget.Api.Shared;
using SmoothBudget.Core.Flights;
using SmoothBudget.Core.Tests;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// The Flights rework (L13, DECISIONS.md 430): My Trips' equipment, Friends Trips, the Now section's states, the van time
/// and boarding by carrier. Everything is invented (PayFixtures' February 2027, Denver).
/// </summary>
public class FlightsReworkApiTests(TestApp app) : IClassFixture<TestApp>
{
    [Fact]
    public void A_day_at_the_hotel_on_a_long_overnight_is_part_of_one_overnight()
    {
        // Out to PIR on the 21st; the 22nd is printed as CDT PIR-PIR 13:00-14:00 for its pay; home on the 23rd.
        static SmoothBudget.Core.Pay.ScheduleLeg Leg(int seq, string flight, string from, string to, int block) =>
            new(seq, flight, from, to, new TimeOnly(13, 0), new TimeOnly(14, 0), block, block, false);
        var days = new List<SmoothBudget.Core.Pay.DutyDay>
        {
            new(new DateOnly(2027, 2, 21), new TimeOnly(18, 0), new TimeOnly(20, 43), 83, 83, 300, 163, [Leg(1, "9101", "DEN", "PIR", 83)], "Riverside Suites", 917),
            new(new DateOnly(2027, 2, 22), new TimeOnly(13, 0), new TimeOnly(14, 0), 0, 0, 252, 60, [Leg(2, "CDT", "PIR", "PIR", 0)], null, 1035),
            new(new DateOnly(2027, 2, 23), new TimeOnly(6, 15), new TimeOnly(14, 0), 102, 102, 276, 465, [Leg(3, "9102", "PIR", "DEN", 102)]),
        };
        Assert.True(days[1].IsHotelDay);
        Assert.False(days[0].IsHotelDay);
        var trip = new FlownTrip(2027, 2, new SmoothBudget.Core.Pay.Pairing("N1 02/21", "N1", new DateTime(2027, 2, 21, 18, 0, 0), 185, 828, 3600, days), false);
        // One overnight, from the 21st's release to the 23rd's report, with the first night's hotel; the 22nd isn't worked.
        Assert.Equal([(new DateOnly(2027, 2, 21), "PIR", "Riverside Suites", (int?)(917 + 60 + 1035))], trip.Nights.ToList());
        Assert.Equal([new DateOnly(2027, 2, 21), new DateOnly(2027, 2, 23)], trip.Worked.Select(d => d.Date).ToList());
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly TimeZoneInfo Denver = TimeZoneInfo.FindSystemTimeZoneById("America/Denver");

    private void At(int day, int hour, int minute = 0) =>
        app.Clock.SetUtcNow(new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2027, 2, day, hour, minute, 0), Denver), TimeSpan.Zero));

    private async Task<HttpClient> UserAsync(string? name = null)
    {
        At(1, 12);
        var c = app.CreateClient();
        await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1"), Json);
        if (name is not null) await c.PutAsJsonAsync("/api/shared/name", new SetNameRequest(name), Json);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(PayFixtures.Text));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "schedule.txt");
        form.Add(new StringContent("true"), "confirm");
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/payday/schedule", form)).StatusCode);
        return c;
    }

    private static async Task<NowDto> NowAsync(HttpClient c) => (await c.GetFromJsonAsync<NowDto>("/api/flights/now", Json))!;

    [Fact]
    public async Task My_trips_have_no_equipment_from_the_text_export()
    {
        var c = await UserAsync();
        var trips = (await c.GetFromJsonAsync<List<TripMonthDto>>("/api/flights/trips", Json))!.SelectMany(m => m.Trips).ToList();
        Assert.All(trips, t => Assert.Empty(t.Aircraft!)); // its CR7 isn't a type (L13): "—" until it's known
    }

    [Fact]
    public async Task The_now_section_follows_the_day_from_the_train_to_the_van_to_the_trip_summary()
    {
        var c = await UserAsync();
        var trip = (await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?year=2027&month=2&key={Uri.EscapeDataString("T1001 02/04")}", Json))!;
        var day2Report = TimeOnly.Parse(trip.Days[1].Report);

        // A day off: the next trip, a few days out.
        var off = await NowAsync(c);
        Assert.Equal(("off", "T1001"), (off.State, off.Trip!.Code));
        Assert.Null(off.LeaveBy);
        // With your minutes before report set, a day off says when to leave for the next trip too.
        await c.PutAsJsonAsync("/api/flights/settings", new FlightSettingsRequest(90), Json);
        Assert.Equal("10:45", (await NowAsync(c)).LeaveBy);

        // The morning of the trip, before report (12:15): the first flight and how long until report.
        At(4, 10);
        var commute = await NowAsync(c);
        Assert.Equal(("commute", 135, "T1001", "out"), (commute.State, commute.MinutesToReport, commute.Trip!.Code, commute.CommuteLeg));
        Assert.Equal(new DateOnly(2027, 2, 4), commute.Day!.Date);
        // The progress line (DECISIONS.md 465, 466): each day's flights as one step and each overnight, in order (no commute
        // set up here), nothing done yet.
        var steps = commute.Steps!;
        Assert.Equal(trip.Days.Count(d => !d.HotelDay && d.Legs.Count > 0) + trip.Trip.Overnights.Count, steps.Count);
        Assert.Equal("flight", steps[0].Kind);
        Assert.Contains(" · UA", steps[0].Label);
        Assert.Contains(steps, s => s.Kind == "overnight");
        Assert.All(steps, s => Assert.False(s.Done));

        // The day before the trip, the card already shows: the commute out.
        At(3, 9);
        Assert.Equal(("commute", "out"), ((await NowAsync(c)).State, (await NowAsync(c)).CommuteLeg));

        // On duty: the day's flights (the screen follows the live flight itself).
        At(4, 14);
        var work = await NowAsync(c);
        Assert.Equal(("work", new DateOnly(2027, 2, 4)), (work.State, work.Day!.Date));

        // Released at the overnight: the hotel, the next report, and the van, suggested an hour before report.
        At(4, 23);
        var layover = await NowAsync(c);
        Assert.Equal("layover", layover.State);
        var night = layover.Night!;
        Assert.Equal(("YQR", "Test Hotel One", new DateOnly(2027, 2, 4)), (night.Airport, night.Hotel, night.Night));
        Assert.Equal(day2Report.ToString("HH:mm"), night.Report);
        Assert.Equal((night.ReportUtc.AddMinutes(-60), false, (DateTime?)null), (night.SuggestedVanUtc, night.SuggestedFromLastStay, night.VanUtc));

        // The van, typed at check-in: it has to fall between release and the next report.
        var bad = await c.PutAsJsonAsync("/api/flights/van", new VanRequest(night.Night, night.ReportUtc.AddMinutes(5)), Json);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PutAsJsonAsync("/api/flights/van", new VanRequest(new DateOnly(2027, 3, 1), night.ReportUtc), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/van", new VanRequest(night.Night, night.ReportUtc.AddMinutes(-75)), Json)).StatusCode);
        Assert.Equal(night.ReportUtc.AddMinutes(-75), (await NowAsync(c)).Night!.VanUtc);

        // Rated from the Now section, and what the hotel has said short.
        var put = await c.PutAsJsonAsync($"/api/flights/overnights/{night.OvernightId}",
            new OvernightRequest(Rating: 4, HotelPhone: "555-0101", Breakfast: "paid", BreakfastTimes: "6–9", Microwave: "hotel", MicrowaveWhere: "Lobby", Fridge: "none",
                Gym: "yes", Pool: "yes", ShuttleBy: "third", ShuttleName: "Van co"), Json);
        Assert.True(put.IsSuccessStatusCode);
        var rated = (await NowAsync(c)).Night!;
        Assert.Equal((4, "555-0101", "third", "Van co"), (rated.Rating, rated.HotelPhone, rated.ShuttleBy, rated.ShuttleName));
        Assert.Equal(["Paid breakfast 6–9", "Microwave: Lobby", "Gym", "Pool"], rated.Amenities);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await c.PutAsJsonAsync($"/api/flights/overnights/{night.OvernightId}", new OvernightRequest(Rating: 6), Json)).StatusCode);

        // After the trip's last flight: the way home (90 minutes after release with no commute set up), then what the trip
        // came to, for 18 hours, then a day off again.
        var end = DateTime.SpecifyKind(trip.Trip.End, DateTimeKind.Unspecified);
        void After(int hours) => app.Clock.SetUtcNow(new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(end.AddHours(hours), Denver), TimeSpan.Zero));
        After(1);
        var home = await NowAsync(c);
        Assert.Equal(("commute", "home"), (home.State, home.CommuteLeg));
        After(2);
        var done = await NowAsync(c);
        Assert.Equal(("done", "T1001"), (done.State, done.Trip!.Code));
        Assert.Equal((trip.Trip.Legs, trip.TafbMinutes, 3), (done.Done!.Flights, done.Done.TafbMinutes, done.Done.Nights));
        Assert.Equal(trip.Pay!.AfterTaxCents, done.Done.AfterTaxCents);
        Assert.All(done.Steps!, s => Assert.True(s.Done));
        After(19);
        Assert.Equal("done", (await NowAsync(c)).State);
        After(25);
        Assert.Equal("off", (await NowAsync(c)).State);
    }

    [Fact]
    public async Task The_next_stay_at_a_hotel_suggests_the_same_van_gap_as_the_last()
    {
        var c = await UserAsync();
        At(4, 23);
        var night = (await NowAsync(c)).Night!;
        Assert.False(night.SuggestedFromLastStay);

        // An earlier stay at this hotel had the van 50 minutes before report: tonight is filled in the same way.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Data.AppDbContext>();
            var household = db.Overnights.Single(o => o.Id == night.OvernightId).HouseholdId;
            db.VanTimes.Add(new SmoothBudget.Api.Data.VanTime { Id = Guid.NewGuid(), HouseholdId = household, Night = new DateOnly(2027, 1, 20), OvernightId = night.OvernightId,
                VanUtc = new DateTime(2027, 1, 21, 12, 0, 0, DateTimeKind.Utc), MinutesBeforeReport = 50, CreatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var again = (await NowAsync(c)).Night!;
        Assert.Equal((again.ReportUtc.AddMinutes(-50), true, (DateTime?)null), (again.SuggestedVanUtc, again.SuggestedFromLastStay, again.VanUtc));
    }

    [Fact]
    public async Task Friends_trips_show_everyone_who_shares_by_name_with_only_their_days_and_times()
    {
        var alex = await UserAsync("Alex");
        var friend = (await (await alex.PostAsJsonAsync("/api/shared/friends", new SetNameRequest("Blair"), Json)).Content.ReadFromJsonAsync<FriendDto>(Json))!;
        var invite = (await (await alex.PostAsJsonAsync($"/api/shared/friends/{friend.Id}/invite", new { }, Json)).Content.ReadFromJsonAsync<InviteCreatedDto>(Json))!;
        var blair = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK,
            (await blair.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1", invite.Token, "Blair"), Json)).StatusCode);
        var alexForBlair = (await blair.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends.Single(f => f.Name == "Alex").Id;

        Assert.Empty((await blair.GetFromJsonAsync<List<FriendTripsDto>>("/api/flights/friends", Json))!);
        await alex.PutAsJsonAsync($"/api/shared/friends/{friend.Id}/sharing/flights", new ShareOnRequest(true), Json);
        Assert.Empty((await blair.GetFromJsonAsync<List<FriendTripsDto>>("/api/flights/friends", Json))!); // asked, not accepted yet
        await blair.PostAsJsonAsync($"/api/shared/friends/{alexForBlair}/sharing/flights/answer", new ShareAnswerRequest(true), Json);

        var shared = Assert.Single((await blair.GetFromJsonAsync<List<FriendTripsDto>>("/api/flights/friends", Json))!);
        Assert.Equal(("Alex", alexForBlair), (shared.Name, shared.FriendId));
        Assert.Equal(2, shared.Trips.Count);
        Assert.All(shared.Trips, t => Assert.Equal("upcoming", t.Status));
        var raw = await blair.GetStringAsync("/api/flights/friends");
        Assert.DoesNotContain("T1001", raw); // the days and times, not the pairing, its flights or its crew
        Assert.DoesNotContain("Pretend", raw);
        Assert.Empty((await alex.GetFromJsonAsync<List<FriendTripsDto>>("/api/flights/friends", Json))!); // Blair shares nothing back
    }

    private async Task<Guid> HouseholdAsync(HttpClient c) => (await c.GetFromJsonAsync<SmoothBudget.Api.Auth.MeResponse>("/api/auth/me", Json))!.HouseholdId;

    /// <summary>A watched leg as live flight data saw it, for a schedule leg.</summary>
    private async Task<Guid> FlewAsync(Guid household, DateOnly date, LegDto leg, DateTime outUtc, DateTime inUtc, bool personal = false, string? tail = null, string? type = null)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Data.AppDbContext>();
        var w = new SmoothBudget.Api.Data.LegWatch
        {
            Id = Guid.NewGuid(), HouseholdId = household, Date = date, Seq = leg.Seq, Flight = leg.Flight, Origin = leg.Origin, Destination = leg.Destination,
            Departure = TimeOnly.Parse(leg.Departure), Arrival = TimeOnly.Parse(leg.Arrival), Deadhead = leg.Deadhead, ReportUtc = outUtc.AddHours(-1),
            RonChecked = [], ActualOutUtc = outUtc, ActualOffUtc = outUtc.AddMinutes(10), ActualOnUtc = inUtc.AddMinutes(-5), ActualInUtc = inUtc,
            ScheduledInUtc = TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.Parse(leg.Arrival)), Denver), Personal = personal,
            LiveTail = tail, AircraftType = type,
        };
        db.LegWatches.Add(w);
        await db.SaveChangesAsync();
        return w.Id;
    }

    /// <summary>Uploads a schedule file for the month, previewing first; the preview's answer.</summary>
    private static async Task<(HttpStatusCode Status, JsonElement Body)> UploadAsync(HttpClient c, string text, string name, bool confirm)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        file.Headers.ContentType = new MediaTypeHeaderValue(name.EndsWith(".csv") ? "text/csv" : "text/plain");
        form.Add(file, "file", name);
        form.Add(new StringContent(confirm ? "true" : "false"), "confirm");
        var r = await c.PostAsync("/api/payday/schedule", form);
        return (r.StatusCode, await r.Content.ReadFromJsonAsync<JsonElement>(Json));
    }

    /// <summary>The registry's answer for a tail (L13), as if it had been looked up.</summary>
    private async Task RegisteredAsync(Guid household, string tail, string model)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Data.AppDbContext>();
        db.TailAircraft.Add(new SmoothBudget.Api.Data.TailAircraft
        {
            Id = Guid.NewGuid(), HouseholdId = household, Tail = tail, Model = model, Type = AircraftRegistryClient.TypeOf(model), UpdatedUtc = app.Clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task The_csv_gives_each_leg_its_planned_type_and_the_plane_wins_once_its_tail_is_known()
    {
        var c = await UserAsync();
        const string Key = "T1001 02/04";
        var url = $"/api/flights/trip?year=2027&month=2&key={Uri.EscapeDataString(Key)}";
        var csv = string.Join("\n", PayFixtures.Csv.Split('\n').Select(l => l.StartsWith("11") ? l.Replace(",CRJ,", ",CR5,") : l.Replace(",CRJ,", ",CR7,")));

        Assert.Equal(HttpStatusCode.BadRequest,
            (await UploadAsync(c, string.Join("\n", csv.Split('\n').Select((l, n) => n == 0 ? l : "9" + l[1..])), "schedule.csv", confirm: false)).Status);
        var preview = await UploadAsync(c, csv, "schedule.csv", confirm: false);
        Assert.Equal((HttpStatusCode.OK, true, false), (preview.Status, preview.Body.GetProperty("fills").GetBoolean(), preview.Body.GetProperty("replaces").GetBoolean()));
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(c, csv, "schedule.csv", confirm: true)).Status);

        var trip = (await c.GetFromJsonAsync<TripDto>(url, Json))!;
        Assert.All(trip.Days.SelectMany(d => d.Legs), l => Assert.Equal("CRJ550", l.Aircraft));
        Assert.NotEmpty(trip.Crew); // the text export's crew and times stay
        Assert.Equal("text", (await c.GetFromJsonAsync<JsonElement>("/api/payday/schedule", Json))[0].GetProperty("source").GetString());
        var mine = (await c.GetFromJsonAsync<List<TripMonthDto>>("/api/flights/trips", Json))!.SelectMany(m => m.Trips).ToList();
        Assert.Equal(["CRJ550"], mine.Single(t => t.Code == "T1001").Aircraft);
        Assert.Equal(["CRJ700"], mine.Single(t => t.Code == "T1002").Aircraft);

        // On the day, one leg's plane turns out to be a CRJ700 by the registry; flight data alone calls both "CRJ7".
        var household = await HouseholdAsync(c);
        await RegisteredAsync(household, "N701TS", "CL-600-2C10");
        await RegisteredAsync(household, "N501TS", "CL-600-2C11");
        var day = trip.Days[1];
        var (first, second) = (day.Legs[0], day.Legs[1]);
        DateTime Out(LegDto l) => TimeZoneInfo.ConvertTimeToUtc(day.Date.ToDateTime(TimeOnly.Parse(l.Departure)), Denver);
        await FlewAsync(household, day.Date, first, Out(first), Out(first).AddMinutes(first.BlockMinutes), tail: "N701TS", type: "CRJ7");
        await FlewAsync(household, day.Date, second, Out(second), Out(second).AddMinutes(second.BlockMinutes), tail: "N501TS", type: "CRJ7");
        At(day.Date.Day, 23);
        await c.GetAsync("/api/flights/next"); // the leg sync gives each leg its plane's type
        var flown = (await c.GetFromJsonAsync<TripDto>(url, Json))!;
        Assert.Equal(("CRJ700", "CRJ550"), (flown.Days[1].Legs[0].Flown!.Aircraft, flown.Days[1].Legs[1].Flown!.Aircraft));
        // A trip with a swapped plane lists both, and nothing breaks.
        Assert.Equal(["CRJ550", "CRJ700"], flown.Trip.Aircraft!.Order());

        // A new text export for the month keeps the CSV's types on the legs that are still there.
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(c, PayFixtures.Text, "schedule.txt", confirm: true)).Status);
        Assert.All((await c.GetFromJsonAsync<TripDto>(url, Json))!.Days[0].Legs, l => Assert.Equal("CRJ550", l.Aircraft));
    }

    [Fact]
    public async Task You_can_set_a_trips_aircraft_until_its_planes_are_known()
    {
        var c = await UserAsync();
        const string Key = "T1001 02/04";
        var url = $"/api/flights/trip?year=2027&month=2&key={Uri.EscapeDataString(Key)}";
        var put = (string? type, string key) => c.PutAsJsonAsync($"/api/flights/trip/aircraft?year=2027&month=2&key={Uri.EscapeDataString(key)}", new TripAircraftRequest(type), Json);
        Assert.Equal(HttpStatusCode.BadRequest, (await put("A320", Key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await put("CRJ900", Key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await put(null, Key)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await put("CRJ550", "nope")).StatusCode);

        Assert.All((await c.GetFromJsonAsync<TripDto>(url, Json))!.Days.SelectMany(d => d.Legs), l => Assert.Null(l.Aircraft));
        Assert.Equal(HttpStatusCode.NoContent, (await put("550", Key)).StatusCode);
        Assert.All((await c.GetFromJsonAsync<TripDto>(url, Json))!.Days.SelectMany(d => d.Legs), l => Assert.Equal("CRJ550", l.Aircraft));
        var mine = (await c.GetFromJsonAsync<List<TripMonthDto>>("/api/flights/trips", Json))!.SelectMany(m => m.Trips).ToList();
        Assert.Equal(["CRJ550"], mine.Single(t => t.Code == "T1001").Aircraft);
        Assert.Empty(mine.Single(t => t.Code == "T1002").Aircraft!);

        // A new text export keeps it; setting it again changes it.
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(c, PayFixtures.Text, "schedule.txt", confirm: true)).Status);
        Assert.All((await c.GetFromJsonAsync<TripDto>(url, Json))!.Days.SelectMany(d => d.Legs), l => Assert.Equal("CRJ550", l.Aircraft));
        Assert.Equal(HttpStatusCode.NoContent, (await put("CRJ700", Key)).StatusCode);
        Assert.All((await c.GetFromJsonAsync<TripDto>(url, Json))!.Days.SelectMany(d => d.Legs), l => Assert.Equal("CRJ700", l.Aircraft));
    }

    [Theory]
    [InlineData("<td data-label=\"Model\">CL-600-2C11         </td><td data-label=\"Model\">CF34-8C5B1</td>", "CL-600-2C11", "CRJ550")]
    [InlineData("<td data-label=\"Model\">CL-600-2C10</td>", "CL-600-2C10", "CRJ700")]
    [InlineData("<td data-label=\"Model\">CL-600-2B19</td>", "CL-600-2B19", "CRJ200")]
    [InlineData("<td data-label=\"Model\">ERJ 170-200 LR</td>", "ERJ 170-200 LR", "E175")]
    [InlineData("<td data-label=\"Model\">737-800</td>", "737-800", null)]
    [InlineData("<p>No aircraft found</p>", null, null)]
    public async Task The_registry_page_gives_the_planes_model_and_type(string page, string? model, string? type)
    {
        var http = new HttpClient(new PageHandler(page));
        var client = new AircraftRegistryClient(http, new AircraftRegistryOptions());
        var found = await client.ModelAsync("N501TS", default);
        Assert.Equal((model, type), (found, AircraftRegistryClient.TypeOf(found)));
        Assert.Null(await client.ModelAsync("C-GABC", default)); // only US tails are asked about
    }

    private sealed class PageHandler(string page) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page) });
    }

    [Fact]
    public async Task Pay_follows_what_flew_and_holding_adds_to_it()
    {
        var c = await UserAsync();
        const string Key = "T1001 02/04";
        var before = (await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?year=2027&month=2&key={Uri.EscapeDataString(Key)}", Json))!;
        Assert.False(before.Pay!.Live);

        // The day's last leg gets in three hours late: a longer duty day, and a longer time away on the last day's per diem.
        var day = before.Days[0];
        var last = day.Legs[^1];
        var scheduledIn = TimeZoneInfo.ConvertTimeToUtc(day.Date.ToDateTime(TimeOnly.Parse(last.Arrival)), Denver);
        var legId = await FlewAsync(await HouseholdAsync(c), day.Date, last, scheduledIn.AddMinutes(180 - last.BlockMinutes), scheduledIn.AddMinutes(180));
        At(8, 12);
        var after = (await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?year=2027&month=2&key={Uri.EscapeDataString(Key)}", Json))!;
        Assert.True(after.Pay!.Live);
        Assert.Equal(before.Pay.TotalCents, after.Pay.ScheduledTotalCents);
        Assert.True(after.Pay.TotalCents > before.Pay.TotalCents);
        Assert.True(after.Pay.CreditMinutes >= before.Trip.CreditMinutes);

        // Holding: 45 minutes at $15 an hour.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/flights/legs/{legId}/holding", new HoldingRequest(900), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync($"/api/flights/legs/{legId}/holding", new HoldingRequest(45), Json)).StatusCode);
        var held = (await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?year=2027&month=2&key={Uri.EscapeDataString(Key)}", Json))!;
        Assert.Equal(11_25, held.Pay!.HoldingCents);
        Assert.Equal(after.Pay.TotalCents + 11_25, held.Pay.TotalCents);
    }

    [Fact]
    public async Task Your_own_flight_has_a_now_card_from_3_hours_before_it_leaves_to_6_hours_after_it_lands()
    {
        var c = await UserAsync();
        await c.PostAsJsonAsync("/api/flights/personal", new PersonalFlightRequest(new DateOnly(2027, 2, 20), "UA1234", "DEN", "LAX", "08:00", "09:45", null, null), Json);
        async Task<NowCardsDto> CardsAsync()
        {
            await c.GetAsync("/api/flights/next"); // the flight's live row
            return (await c.GetFromJsonAsync<NowCardsDto>("/api/flights/now-cards", Json))!;
        }
        At(20, 4);
        Assert.Empty((await CardsAsync()).Flights);
        At(20, 6);
        var card = Assert.Single((await CardsAsync()).Flights);
        Assert.Equal(("UA1234", "UA"), (card.Flight, card.Carrier));
        // It lands at 09:45 in Los Angeles (10:45 in Denver): the card stays until 16:45 Denver time.
        At(20, 16, 30);
        Assert.Single((await CardsAsync()).Flights);
        At(20, 17);
        Assert.Empty((await CardsAsync()).Flights);
        Assert.Empty((await CardsAsync()).Tracked);
        Assert.Empty((await CardsAsync()).Friends);
    }

    [Fact]
    public async Task Personal_flights_have_standby_options_show_in_days_and_stay_out_of_pay()
    {
        var c = await UserAsync();
        var bad = await c.PostAsJsonAsync("/api/flights/personal", new PersonalFlightRequest(new DateOnly(2027, 2, 20), "1234", "DEN", "LAX", "08:00", "09:45", null, null), Json);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var first = (await (await c.PostAsJsonAsync("/api/flights/personal",
            new PersonalFlightRequest(new DateOnly(2027, 2, 20), "ua 1234", "den", "lax", "08:00", "09:45", null, "Non-rev"), Json)).Content.ReadFromJsonAsync<PersonalFlightDto>(Json))!;
        Assert.Equal(("UA1234", "DEN", "LAX", true), (first.Ident, first.Origin, first.Destination, first.Chosen));
        var second = (await (await c.PostAsJsonAsync("/api/flights/personal",
            new PersonalFlightRequest(new DateOnly(2027, 2, 20), "UA1500", "DEN", "LAX", "11:00", "12:45", first.TripId, null), Json)).Content.ReadFromJsonAsync<PersonalFlightDto>(Json))!;
        Assert.False(second.Chosen);

        // Bumped from the first: you got on the second.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsync($"/api/flights/personal/{second.Id}/chosen", null)).StatusCode);
        var trip = Assert.Single((await c.GetFromJsonAsync<List<PersonalTripDto>>("/api/flights/personal", Json))!);
        Assert.Equal([false, true], trip.Options.Select(o => o.Chosen));

        // Days shows the one you got on; your pay doesn't change.
        var days = await c.GetStringAsync("/api/timeline?from=2027-02-19&to=2027-02-21");
        Assert.Contains("Flight UA1500", days);
        Assert.DoesNotContain("Flight UA1234", days);
        var pay = (await c.GetFromJsonAsync<TripDto>($"/api/flights/trip?year=2027&month=2&key={Uri.EscapeDataString("T1002 02/14")}", Json))!.Pay;
        Assert.False(pay!.Live);

        // Removing the one you got on makes the other the trip's flight.
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/flights/personal/{second.Id}")).StatusCode);
        Assert.True(Assert.Single(Assert.Single((await c.GetFromJsonAsync<List<PersonalTripDto>>("/api/flights/personal", Json))!).Options).Chosen);
    }

    [Fact]
    public async Task Friends_who_share_their_flights_show_where_they_are_and_can_be_followed()
    {
        var alex = await UserAsync("Alex");
        var friend = (await (await alex.PostAsJsonAsync("/api/shared/friends", new SetNameRequest("Blair"), Json)).Content.ReadFromJsonAsync<FriendDto>(Json))!;
        var invite = (await (await alex.PostAsJsonAsync($"/api/shared/friends/{friend.Id}/invite", new { }, Json)).Content.ReadFromJsonAsync<InviteCreatedDto>(Json))!;
        var blair = app.CreateClient();
        await blair.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"{Guid.NewGuid():N}@example.test", "Test-password-1", invite.Token, "Blair"), Json);
        var alexForBlair = (await blair.GetFromJsonAsync<SharedOverviewDto>("/api/shared", Json))!.Friends.Single(f => f.Name == "Alex").Id;
        foreach (var app_ in new[] { "flights", "flightslive" })
        {
            await alex.PutAsJsonAsync($"/api/shared/friends/{friend.Id}/sharing/{app_}", new ShareOnRequest(true), Json);
            await blair.PostAsJsonAsync($"/api/shared/friends/{alexForBlair}/sharing/{app_}/answer", new ShareAnswerRequest(true), Json);
        }

        // Alex's first flight of the trip is in the air, from Alex's own live data.
        var trip = (await alex.GetFromJsonAsync<TripDto>($"/api/flights/trip?year=2027&month=2&key={Uri.EscapeDataString("T1001 02/04")}", Json))!;
        var leg = trip.Days[0].Legs[0];
        var outUtc = TimeZoneInfo.ConvertTimeToUtc(trip.Days[0].Date.ToDateTime(TimeOnly.Parse(leg.Departure)), Denver);
        var alexHousehold = await HouseholdAsync(alex);
        await FlewAsync(alexHousehold, trip.Days[0].Date, leg, outUtc, outUtc.AddMinutes(leg.BlockMinutes));
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Data.AppDbContext>();
            var w = db.LegWatches.Single(x => x.HouseholdId == alexHousehold && x.Flight == leg.Flight && x.Date == trip.Days[0].Date);
            (w.ActualOnUtc, w.ActualInUtc) = (null, null);
            await db.SaveChangesAsync();
        }
        At(4, 14);
        var shared = Assert.Single((await blair.GetFromJsonAsync<List<FriendTripsDto>>("/api/flights/friends", Json))!);
        Assert.True(shared.Flights);
        var now = shared.Trips.Single(t => t.Status == "now");
        var flying = now.Legs!.Single(l => l.Flight == leg.Flight);
        Assert.Equal(("air", leg.Origin), (flying.Phase, flying.Origin));
        Assert.DoesNotContain("Test Hotel", await blair.GetStringAsync("/api/flights/friends")); // the city, never the hotel

        // Following: a switch per friend; only someone you know can be followed.
        Assert.Equal(HttpStatusCode.NoContent, (await blair.PutAsJsonAsync($"/api/flights/friends/{alexForBlair}/follow", new FollowRequest(true), Json)).StatusCode);
        Assert.True(Assert.Single((await blair.GetFromJsonAsync<List<FriendTripsDto>>("/api/flights/friends", Json))!).Following);
        Assert.Equal(HttpStatusCode.NotFound, (await blair.PutAsJsonAsync($"/api/flights/friends/{Guid.NewGuid()}/follow", new FollowRequest(true), Json)).StatusCode);
    }

    [Fact]
    public void Hotel_lookups_send_only_a_short_safe_name_and_read_the_amenity_tags()
    {
        Assert.Equal("Test Hotel", HotelLookupClient.SearchName("Test Hotel One \"Downtown\""));
        Assert.Null(HotelLookupClient.SearchName("  "));
        var tags = new Dictionary<string, string> { ["swimming_pool"] = "indoor", ["breakfast"] = "yes", ["fitness_centre"] = "no", ["airport_shuttle"] = "free" };
        Assert.Equal(["pool", "breakfast", "shuttle"], HotelLookupClient.Amenities(tags));
    }

    [Fact]
    public void Boarding_is_the_carriers_then_yours()
    {
        var mine = new SmoothBudget.Api.Data.FlightSettings { HouseholdId = Guid.NewGuid(), BoardingMinutes = 35, TaxiOutMinutes = 12 };
        Assert.Equal((25, 12), (FlightBriefingService.TimingFor(mine, "UA").Boarding, FlightBriefingService.TimingFor(mine, "UA").TaxiOut));
        Assert.Equal(35, FlightBriefingService.TimingFor(mine, "DL").Boarding);
        Assert.Equal(30, FlightBriefingService.TimingFor(null, "AA").Boarding);
    }
}
