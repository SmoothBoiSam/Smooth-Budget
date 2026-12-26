using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Flights;
using SmoothBudget.Core.Flights;
using SmoothBudget.Core.Tests;

namespace SmoothBudget.Api.Tests;

/// <summary>
/// Live flight and service (plan 5.4, L8, DECISIONS.md 413–414), against made-up recorded weather answers, never NOAA
/// itself, and the made-up example rules. The schedule is PayFixtures' February 2027: on Thursday 02-04 you fly 1101
/// DEN-COS 13:00-13:50 (20:00Z-20:50Z), 1102 back, and 1103 DEN-YQR 18:00-21:30 (01:00Z-03:30Z), the day's last leg.
/// </summary>
public class LiveServiceApiTests(TestApp app) : IClassFixture<TestApp>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private async Task<(HttpClient C, Guid Household, string Endpoint)> UserAsync(DateTimeOffset now, string? code = "tst")
    {
        app.Clock.SetUtcNow(now);
        app.FlightData.Rules.Clear();
        app.Weather.Rules.Clear();
        app.Services.GetRequiredService<AirportConditionsCache>().Items.Clear();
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

    private static long Unix(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeSeconds();

    private static async Task<LegLiveDto> LegAsync(HttpClient c, string flight)
    {
        var next = (await c.GetFromJsonAsync<NextFlightDto>("/api/flights/next", Json))!;
        return new[] { next.Leg! }.Concat(next.Later).First(l => l.Flight == flight);
    }

    private void RecordWeather()
    {
        app.Weather.Rules["metar?ids=KDEN"] = JsonSerializer.Serialize(new[]
        {
            new { icaoId = "KDEN", obsTime = Unix("2027-02-04T14:53:00Z"), temp = -5.6, wdir = 200, wspd = 10, visib = "10+", clouds = Array.Empty<object>(), fltCat = "VFR", rawOb = "METAR KDEN 041453Z 20010KT 10SM CLR M06/M14 A2999" },
        });
        app.Weather.Rules["metar?ids=KCOS"] = JsonSerializer.Serialize(new[]
        {
            new { icaoId = "KCOS", obsTime = Unix("2027-02-04T14:54:00Z"), temp = -2.0, wdir = 340, wspd = 14, visib = "2", wxString = "-SN", clouds = new[] { new { cover = "BKN", @base = 1200 } }, fltCat = "IFR", rawOb = "METAR KCOS 041454Z 34014KT 2SM -SN BKN012 M02/M04 A3001" },
        });
        app.Weather.Rules["taf?ids=KCOS"] = JsonSerializer.Serialize(new[]
        {
            new
            {
                icaoId = "KCOS", rawTAF = "TAF KCOS 041120Z 0412/0512 VRB05KT P6SM SCT080 TEMPO 0420/0422 3SM -SN BKN030",
                fcsts = new object[]
                {
                    new { timeFrom = Unix("2027-02-04T12:00:00Z"), timeTo = Unix("2027-02-05T12:00:00Z"), wdir = "VRB", wspd = 5, visib = "6+", clouds = new[] { new { cover = "SCT", @base = 8000 } } },
                    new { timeFrom = Unix("2027-02-04T20:00:00Z"), timeTo = Unix("2027-02-04T22:00:00Z"), fcstChange = "TEMPO", visib = "3", wxString = "-SN", clouds = new[] { new { cover = "BKN", @base = 3000 } } },
                },
            },
        });
        // Severe turbulence right across the line from Denver to Colorado Springs, and an area far away in the northwest.
        app.Weather.Rules["airsigmet?"] = JsonSerializer.Serialize(new object[]
        {
            new { seriesId = "TEST 1", airSigmetType = "SIGMET", hazard = "TURB", altitudeHi2 = 24000, altitudeLow1 = 10000, validTimeTo = Unix("2027-02-04T23:00:00Z"), rawAirSigmet = "SIGMET TEST 1",
                coords = new[] { new { lat = 39.5, lon = -105.2 }, new { lat = 39.5, lon = -104.2 }, new { lat = 39.0, lon = -104.2 }, new { lat = 39.0, lon = -105.2 }, new { lat = 39.5, lon = -105.2 } } },
        });
        app.Weather.Rules["gairmet?"] = JsonSerializer.Serialize(new object[]
        {
            new { tag = "1W", hazard = "TURB-LO", severity = "MOD", top = "150", @base = "SFC", forecastHour = 3, expireTime = Unix("2027-02-05T03:00:00Z"),
                coords = new[] { new { lat = "48.0", lon = "-122.0" }, new { lat = "48.0", lon = "-120.0" }, new { lat = "46.0", lon = "-120.0" } } },
        });
        // The FAA's airport status (DECISIONS.md 474): departure delays at DEN and a ground stop for flights into COS.
        app.Weather.Rules["airport-status-information"] = """
            <AIRPORT_STATUS_INFORMATION>
            <Delay_type><Name>Ground Stops</Name><Ground_Stop_List><Program><ARPT>COS</ARPT><Reason>WX:Thunderstorms</Reason><End_Time>1:30 pm MST</End_Time></Program></Ground_Stop_List></Delay_type>
            <Delay_type><Name>General Arrival/Departure Delay Info</Name><Arrival_Departure_Delay_List><Delay><ARPT>DEN</ARPT><Reason>VOL:Volume</Reason><Arrival_Departure Type="Departure"><Min>31 minutes</Min><Max>45 minutes</Max><Trend>Increasing</Trend></Arrival_Departure></Delay></Arrival_Departure_Delay_List></Delay_type>
            </AIRPORT_STATUS_INFORMATION>
            """;
        // A center advisory for moderate turbulence over the route below the SIGMET's top (DECISIONS.md 470).
        app.Weather.Rules["cwa?"] = JsonSerializer.Serialize(new object[]
        {
            new { cwsu = "ZDV", seriesId = "101", hazard = "TURB", qualifier = "CONS MOD", @base = 12000, top = 20000, validTimeFrom = Unix("2027-02-04T14:00:00Z"),
                validTimeTo = Unix("2027-02-04T23:00:00Z"), rawText = "ZDV CWA 101 AREA CONS MOD TURB 120-200",
                coords = new[] { new { lat = "39.4", lon = "-105.0" }, new { lat = "39.4", lon = "-104.4" }, new { lat = "39.0", lon = "-104.4" }, new { lat = "39.0", lon = "-105.0" } } },
        });
        app.Weather.Rules["pirep?"] = JsonSerializer.Serialize(new object[]
        {
            new { obsTime = Unix("2027-02-04T14:40:00Z"), acType = "E75L", lat = 39.3, lon = -104.8, fltLvl = 240, tbInt1 = "MOD", rawOb = "UA /OV TEST/FL240/TP E75L/TB MOD" },
            new { obsTime = Unix("2027-02-04T14:30:00Z"), acType = "B738", lat = 38.0, lon = -103.5, fltLvl = 350, tbInt1 = "LGT", rawOb = "UA /OV TEST/FL350/TP B738/TB LGT" },
            new { obsTime = Unix("2027-02-04T14:20:00Z"), acType = "C172", lat = 39.5, lon = -104.6, fltLvl = 80, icgInt1 = "LGT", rawOb = "UA /OV TEST/FL080/IC LGT" },
        });
    }

    [Fact]
    public async Task Weather_reads_in_plain_English_with_turbulence_along_the_route()
    {
        var (c, _, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 15, 0, 0, TimeSpan.Zero));
        RecordWeather();
        var leg = await LegAsync(c, "1101");
        var w = (await c.GetFromJsonAsync<LegWeatherDto>($"/api/flights/legs/{leg.Id}/weather", Json))!;

        var den = w.Airports.Single(a => a.Airport == "DEN");
        Assert.Equal("Clear, wind 200° at 10 kt, −6°C.", den.Now);
        Assert.Equal(("Good (VFR)", "VFR"), (den.Category, den.Rules));
        var cos = w.Airports.Single(a => a.Airport == "COS");
        Assert.Equal("Light snow, broken clouds at 1,200 ft, visibility 2 miles, wind 340° at 14 kt, −2°C.", cos.Now);
        // The forecast for when you land (20:50Z), with the temporary snow then.
        Assert.Equal("Scattered clouds at 8,000 ft, wind variable at 5 kt. At times: light snow, broken clouds at 3,000 ft, visibility 3 miles.", cos.Forecast);
        Assert.Equal(new DateTime(2027, 2, 4, 20, 50, 0, DateTimeKind.Utc), cos.ForecastForUtc);

        // Turbulence: the severe SIGMET and the center advisory cross the route and the moderate report is on it; the light
        // one is off to the side, the icing report says nothing about the ride, and the far-away area isn't on this map at all.
        Assert.Equal("severe", w.Turbulence);
        Assert.Equal("Severe turbulence along the route (1 pilot report, 2 advisories).", w.Summary);
        Assert.Equal(2, w.Areas.Count);
        Assert.All(w.Areas, a => Assert.True(a.OnRoute));
        var area = w.Areas.Single(a => a.Kind == "SIGMET");
        Assert.Equal(("turbulence", "10,000 ft to FL240", "severe"), (area.Hazard, area.Levels, area.Rating));
        var cwa = w.Areas.Single(a => a.Kind == "CWA");
        Assert.Equal(("moderate", "12,000 ft to FL200"), (cwa.Rating, cwa.Levels));
        Assert.Equal(2, w.Reports.Count);
        Assert.True(w.Reports.Single(r => r.Rating == "moderate").OnRoute);
        Assert.False(w.Reports.Single(r => r.Rating == "light").OnRoute);

        // Asked of NOAA once, with the app's generic name and nothing but airport codes and a map box; then kept.
        var asked = app.Weather.Count("metar?ids=KDEN");
        await c.GetFromJsonAsync<LegWeatherDto>($"/api/flights/legs/{leg.Id}/weather", Json);
        Assert.Equal(asked, app.Weather.Count("metar?ids=KDEN"));
        Assert.All(app.Weather.Requests, r => Assert.Contains("SmoothLife", r.Headers.UserAgent.ToString()));

        // The next flight's conditions come from NOAA too, in the same words.
        var next = (await c.GetFromJsonAsync<NextFlightDto>("/api/flights/next", Json))!;
        Assert.Equal(den.Now, next.Conditions.Single(x => x.Airport == "DEN").Weather);

        // The ride estimate weighs them all: rough where the route meets them at your levels, and it says what it's from.
        // The broad forecast is asked for each forecast hour, with NOAA's product name.
        var profile = (await c.GetFromJsonAsync<BriefingDto>($"/api/flights/legs/{leg.Id}/briefing", Json))!.Profile!;
        Assert.Contains(profile.Rating, new[] { "moderate", "severe" });
        Assert.Contains("advisories at your levels", profile.Why);
        Assert.Contains(profile.Slices, s => s.Edr >= 0.2);
        Assert.True(app.Weather.Count("product=tango&fore=12") > 0);

        // Each airport's operations from the FAA: delays at DEN (yellow), a ground stop into COS (red); asked once, then kept.
        var ends = (await c.GetFromJsonAsync<BriefingDto>($"/api/flights/legs/{leg.Id}/briefing", Json))!.Weather!.Airports;
        Assert.Equal(new AirportOps("delay", "Departure delays 31–45 min", "Heavy traffic"), ends.Single(a => a.Airport == "DEN").Ops);
        Assert.Equal(new AirportOps("stop", "Ground stop until 1:30 PM MST", "Thunderstorms"), ends.Single(a => a.Airport == "COS").Ops);
        Assert.Equal("Ground stop until 1:30 PM MST: Thunderstorms", (await c.GetFromJsonAsync<NextFlightDto>("/api/flights/next", Json))!.Conditions.Single(x => x.Airport == "COS").Delay);
        var faaAsked = app.Weather.Count("airport-status-information");
        await c.GetFromJsonAsync<BriefingDto>($"/api/flights/legs/{leg.Id}/briefing", Json);
        Assert.Equal(faaAsked, app.Weather.Count("airport-status-information"));
    }

    [Fact]
    public async Task The_briefing_has_the_leg_s_own_times_the_flight_s_length_and_where_it_is_and_its_carrier()
    {
        var (c, household, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 15, 0, 0, TimeSpan.Zero));
        var leg = await LegAsync(c, "1101");
        Assert.Equal(("UA", "United Express", "posted"), (leg.Carrier, leg.CarrierName, leg.Times.OutKind));

        // No service in it (DECISIONS.md 443): the leg's own times, and for the flight page the miles, the towns and each
        // end's time zone. No boarding (DECISIONS.md 471): taxi from each airport's usual for the time of day, climb and
        // descent from the estimated cruise for a short hop (17,000 ft) at a regional jet's usual rates.
        var b = (await c.GetFromJsonAsync<BriefingDto>($"/api/flights/legs/{leg.Id}/briefing", Json))!;
        var depHour = int.Parse(leg.Departure[..2], System.Globalization.CultureInfo.InvariantCulture);
        var arrHour = int.Parse(leg.Arrival[..2], System.Globalization.CultureInfo.InvariantCulture);
        var usualOut = TaxiTimes.Out("DEN", depHour) ?? 15;
        Assert.Equal((usualOut, PhaseTiming.Minutes(17_000, 2000), PhaseTiming.Minutes(17_000, 1500), TaxiTimes.In("COS", arrHour) ?? 8),
            (b.Timing.TaxiOut, b.Timing.Climb, b.Timing.Descent, b.Timing.TaxiIn));
        Assert.Contains("climb", b.Timing.Why);
        Assert.DoesNotContain("boarding", (await (await c.GetAsync($"/api/flights/legs/{leg.Id}/briefing")).Content.ReadAsStringAsync()).ToLowerInvariant());
        Assert.Equal(Airports.Miles("DEN", "COS"), b.Flight.Leg!.Miles);
        Assert.Equal(("America/Denver", "America/Denver"), (b.Flight.Leg.OriginZone, b.Flight.Leg.DestinationZone));
        Assert.Equal(("Denver, CO", "Colorado Springs, CO"), (b.Flight.From!.Location, b.Flight.To!.Location));
        Assert.DoesNotContain("\"service", (await (await c.GetAsync($"/api/flights/legs/{leg.Id}/briefing")).Content.ReadAsStringAsync()).ToLowerInvariant());

        // Your own flights from DEN take over once there are three; snow forecast for departure adds deicing.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Data.AppDbContext>();
            foreach (var (day, taxi) in new[] { (20, 28), (21, 31), (22, 30) })
            {
                var outUtc = new DateTime(2027, 1, day, 15, 0, 0, DateTimeKind.Utc);
                db.LegWatches.Add(new SmoothBudget.Api.Data.LegWatch
                {
                    Id = Guid.NewGuid(), HouseholdId = household, Date = new DateOnly(2027, 1, day), Seq = 1, Flight = "9" + day, Origin = "DEN", Destination = "GJT",
                    Departure = new TimeOnly(8, 0), Arrival = new TimeOnly(9, 0), ActualOutUtc = outUtc, ActualOffUtc = outUtc.AddMinutes(taxi),
                });
            }
            await db.SaveChangesAsync();
        }
        app.Weather.Rules["taf?ids=KDEN"] = JsonSerializer.Serialize(new[]
        {
            new { icaoId = "KDEN", rawTAF = "TAF KDEN 041120Z 0412/0512 36010KT 2SM -SN OVC015", fcsts = new object[]
                { new { timeFrom = Unix("2027-02-04T12:00:00Z"), timeTo = Unix("2027-02-05T12:00:00Z"), wspd = 10, visib = "2", wxString = "-SN" } } },
        });
        app.Services.GetRequiredService<AirportConditionsCache>().Items.Clear();
        b = (await c.GetFromJsonAsync<BriefingDto>($"/api/flights/legs/{leg.Id}/briefing", Json))!;
        Assert.Equal(30 + PhaseTiming.DeiceMinutes, b.Timing.TaxiOut);
        Assert.Contains("from your 3 flights from DEN", b.Timing.Why);
        Assert.Contains("deicing (snow)", b.Timing.Why);

        // Another carrier for this flight number: remembered and listed in settings.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/carriers", new CarrierRequest("1101", "dl"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/flights/carriers", new CarrierRequest("1101", "ZZ"), Json)).StatusCode);
        b = (await c.GetFromJsonAsync<BriefingDto>($"/api/flights/legs/{leg.Id}/briefing", Json))!;
        Assert.Equal(("DL", "Delta Connection"), (b.Flight.Leg!.Carrier, b.Flight.Leg.CarrierName));
        Assert.Equal("1101", Assert.Single((await c.GetFromJsonAsync<PhaseSettingsDto>("/api/flights/phase-settings", Json))!.Carriers).Flight);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/carriers", new CarrierRequest("1101", null), Json)).StatusCode);
        Assert.Empty((await c.GetFromJsonAsync<PhaseSettingsDto>("/api/flights/phase-settings", Json))!.Carriers);

        // Your taxi times for an airport with no data: kept within bounds.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/flights/phase-settings", new PhaseSettingsRequest(500, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/phase-settings", new PhaseSettingsRequest(12, 5), Json)).StatusCode);
        var saved = (await c.GetFromJsonAsync<PhaseSettingsDto>("/api/flights/phase-settings", Json))!.Timing;
        Assert.Equal((12, 5), (saved.TaxiOut, saved.TaxiIn));

        // The service endpoints are gone.
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync("/api/flights/service-rules")).StatusCode);
    }

    [Fact]
    public async Task Someone_else_s_leg_has_no_weather_or_briefing()
    {
        var (mine, _, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 15, 0, 0, TimeSpan.Zero));
        var leg = await LegAsync(mine, "1101");
        var (other, _, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 15, 0, 0, TimeSpan.Zero));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/flights/legs/{leg.Id}/weather")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/flights/legs/{leg.Id}/briefing")).StatusCode);
    }

    [Fact]
    public async Task The_RON_reminder_comes_once_at_about_top_of_descent()
    {
        // 1103 lands in YQR at 03:30Z, and the day's data says the plane stays (nothing is guessed: DECISIONS.md 465). Top of
        // descent is 03:30 less 8 minutes of taxi and 25 of descent: 02:57Z.
        var (_, household, endpoint) = await UserAsync(new DateTimeOffset(2027, 2, 5, 2, 30, 0, TimeSpan.Zero));
        async Task RunAsync()
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<FlightWatchService>().RunAsync(household, CancellationToken.None);
        }
        List<SmoothBudget.Api.Notifications.PushMessage> Ron() => app.Push.Sent.Where(p => p.Endpoint == endpoint && p.Message.Tag == "ron").Select(p => p.Message).ToList();

        await RunAsync();
        Assert.Empty(Ron());
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmoothBudget.Api.Data.AppDbContext>();
            (await db.LegWatches.SingleAsync(w => w.HouseholdId == household && w.Flight == "1103")).Ron = "yes";
            await db.SaveChangesAsync();
        }
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 5, 3, 0, 0, TimeSpan.Zero));
        await RunAsync();
        await RunAsync();
        var push = Assert.Single(Ron());
        Assert.Equal("RON prep", push.Title);
        Assert.Equal("Top of descent into YQR: the plane stays the night. Dump the ice, Lock the liquor, Lock the BOB.", push.Body);
    }
}
