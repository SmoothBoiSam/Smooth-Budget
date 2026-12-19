using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
        Assert.Equal("Good (VFR)", den.Category);
        var cos = w.Airports.Single(a => a.Airport == "COS");
        Assert.Equal("Light snow, broken clouds at 1,200 ft, visibility 2 miles, wind 340° at 14 kt, −2°C.", cos.Now);
        // The forecast for when you land (20:50Z), with the temporary snow then.
        Assert.Equal("Scattered clouds at 8,000 ft, wind variable at 5 kt. At times: light snow, broken clouds at 3,000 ft, visibility 3 miles.", cos.Forecast);
        Assert.Equal(new DateTime(2027, 2, 4, 20, 50, 0, DateTimeKind.Utc), cos.ForecastForUtc);

        // Turbulence: the SIGMET crosses the route and the moderate report is on it; the light one is off to the side,
        // the icing report says nothing about the ride, and the far-away area isn't on this map at all.
        Assert.Equal("moderate", w.Turbulence);
        Assert.Equal("Moderate or worse turbulence along the route (1 pilot report, 1 advisory).", w.Summary);
        var area = Assert.Single(w.Areas);
        Assert.True(area.OnRoute);
        Assert.Equal(("turbulence", "10,000 ft to FL240"), (area.Hazard, area.Levels));
        Assert.Equal(2, w.Reports.Count);
        Assert.True(w.Reports.Single(r => r.Rating == "moderate").OnRoute);
        Assert.False(w.Reports.Single(r => r.Rating == "light").OnRoute);

        // Asked of NOAA once, with the app's generic name and nothing but airport codes and a map box; then kept.
        await c.GetFromJsonAsync<LegWeatherDto>($"/api/flights/legs/{leg.Id}/weather", Json);
        Assert.Equal(1, app.Weather.Count("metar?ids=KDEN"));
        Assert.All(app.Weather.Requests, r => Assert.Contains("SmoothLife", r.Headers.UserAgent.ToString()));

        // The next flight's conditions come from NOAA too, in the same words.
        var next = (await c.GetFromJsonAsync<NextFlightDto>("/api/flights/next", Json))!;
        Assert.Equal(den.Now, next.Conditions.Single(x => x.Airport == "DEN").Weather);
    }

    [Fact]
    public async Task The_briefing_suggests_the_service_from_your_rules_and_the_trip_sheet_and_carrier_change_it()
    {
        var (c, _, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 15, 0, 0, TimeSpan.Zero));
        var leg = await LegAsync(c, "1101");
        Assert.Equal(("UA", "United Express", "posted"), (leg.Carrier, leg.CarrierName, leg.Times.OutKind));

        // Before any rules: the briefing says so.
        var none = (await c.GetFromJsonAsync<BriefingDto>($"/api/flights/legs/{leg.Id}/briefing", Json))!;
        Assert.False(none.Service.RulesSet);
        Assert.Contains("No service rules", none.Service.Note);
        Assert.Equal(new TimingDto(25, 15, 20, 25, 8), none.Timing); // United Express boards 25 minutes out (L13)

        // A broken file is refused with what's wrong; the example loads.
        var bad = await c.PutAsJsonAsync("/api/flights/service-rules", new RulesRequest("""{"revision":"R1","partners":[{"code":"XX","bands":[]}]}"""), Json);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("UA, DL, AA or AS", await bad.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/service-rules", new RulesRequest(FlightBriefingService.ExampleRules()), Json)).StatusCode);
        var settings = (await c.GetFromJsonAsync<ServiceSettingsDto>("/api/flights/service-settings", Json))!;
        Assert.Equal("Example 1", settings.Rules!.Revision);
        Assert.Equal(["United Express"], settings.Rules.Partners);

        // Denver to Colorado Springs is short; 50 minutes of block leaves no cruise; nobody caters at COS.
        var b = (await c.GetFromJsonAsync<BriefingDto>($"/api/flights/legs/{leg.Id}/briefing", Json))!;
        Assert.True(b.Service.RulesSet);
        Assert.Equal(("Short", false), (b.Service.Band, b.Service.Overridden));
        Assert.Equal(Airports.Miles("DEN", "COS"), b.Service.Miles);
        Assert.Equal(0, b.Service.CruiseMinutes);
        Assert.Equal("No catering at COS: line station.", b.Service.Catering!.Text);
        Assert.Equal("Example 1", b.Service.Revision);
        Assert.NotEmpty(b.Service.Phases["descent"]);

        // The trip sheet shows more: you pick it, and only a band the rules have.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/flights/legs/{leg.Id}/service", new ServiceBandRequest("Banquet"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync($"/api/flights/legs/{leg.Id}/service", new ServiceBandRequest("medium"), Json)).StatusCode);
        b = (await c.GetFromJsonAsync<BriefingDto>($"/api/flights/legs/{leg.Id}/briefing", Json))!;
        Assert.Equal(("Medium", true), (b.Service.Band, b.Service.Overridden));
        Assert.Equal("Medium", b.Flight.Leg!.ServiceBand);

        // Another carrier for this flight number: remembered, listed in settings, and its rules aren't set up.
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/carriers", new CarrierRequest("1101", "dl"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/flights/carriers", new CarrierRequest("1101", "ZZ"), Json)).StatusCode);
        b = (await c.GetFromJsonAsync<BriefingDto>($"/api/flights/legs/{leg.Id}/briefing", Json))!;
        Assert.Equal(("DL", "Delta Connection"), (b.Flight.Leg!.Carrier, b.Flight.Leg.CarrierName));
        Assert.Contains("Delta Connection aren't set up yet", b.Service.Note);
        Assert.Equal("1101", Assert.Single((await c.GetFromJsonAsync<ServiceSettingsDto>("/api/flights/service-settings", Json))!.Carriers).Flight);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/carriers", new CarrierRequest("1101", null), Json)).StatusCode);
        Assert.Empty((await c.GetFromJsonAsync<ServiceSettingsDto>("/api/flights/service-settings", Json))!.Carriers);

        // Your timers: kept within bounds.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/flights/service-settings", new ServiceSettingsRequest(500, null, null, null, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/flights/service-settings", new ServiceSettingsRequest(40, 10, 15, 20, 5), Json)).StatusCode);
        Assert.Equal(new TimingDto(40, 10, 15, 20, 5), (await c.GetFromJsonAsync<ServiceSettingsDto>("/api/flights/service-settings", Json))!.Timing);

        // Removing the rules file takes it out of this account.
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync("/api/flights/service-rules")).StatusCode);
        Assert.Null((await c.GetFromJsonAsync<ServiceSettingsDto>("/api/flights/service-settings", Json))!.Rules);
    }

    [Fact]
    public async Task Someone_else_s_leg_has_no_weather_or_briefing()
    {
        var (mine, _, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 15, 0, 0, TimeSpan.Zero));
        var leg = await LegAsync(mine, "1101");
        var (other, _, _) = await UserAsync(new DateTimeOffset(2027, 2, 4, 15, 0, 0, TimeSpan.Zero));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/flights/legs/{leg.Id}/weather")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/flights/legs/{leg.Id}/briefing")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/api/flights/legs/{leg.Id}/service", new ServiceBandRequest(null), Json)).StatusCode);
    }

    [Fact]
    public async Task The_RON_reminder_comes_once_at_about_top_of_descent()
    {
        // 1103 lands in YQR at 03:30Z, late and away from base: "RON likely". Top of descent is 03:30 less 8 minutes of taxi
        // and 25 of descent: 02:57Z.
        var (_, household, endpoint) = await UserAsync(new DateTimeOffset(2027, 2, 5, 2, 30, 0, TimeSpan.Zero));
        async Task RunAsync()
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<FlightWatchService>().RunAsync(household, CancellationToken.None);
        }
        List<SmoothBudget.Api.Notifications.PushMessage> Ron() => app.Push.Sent.Where(p => p.Endpoint == endpoint && p.Message.Tag == "ron").Select(p => p.Message).ToList();

        await RunAsync();
        Assert.Empty(Ron());
        app.Clock.SetUtcNow(new DateTimeOffset(2027, 2, 5, 3, 0, 0, TimeSpan.Zero));
        await RunAsync();
        await RunAsync();
        var push = Assert.Single(Ron());
        Assert.Equal("RON prep", push.Title);
        Assert.Equal("Top of descent into YQR: the plane likely stays the night. Dump the ice, Lock the liquor, Lock the BOB.", push.Body);
    }
}
