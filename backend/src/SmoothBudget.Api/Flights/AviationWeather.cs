using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

/// <summary>
/// The NOAA Aviation Weather Center's data API (plan 5.4, L8, DECISIONS.md 413): free, no key, US coverage. Asked from the
/// server only, with a generic app name as its User-Agent and nothing but airport codes and a map box. Answers are kept a
/// few minutes and shared by everyone, so opening a screen again doesn't ask again.
/// </summary>
public sealed class AviationWeatherOptions
{
    public Uri BaseAddress { get; set; } = new("https://aviationweather.gov/api/data/");
}

public sealed record NoaaCloud([property: JsonPropertyName("cover")] string? Cover, [property: JsonPropertyName("base")] int? Base);

public sealed record NoaaMetar(
    [property: JsonPropertyName("icaoId")] string? IcaoId,
    [property: JsonPropertyName("obsTime")] long? ObsTime,
    [property: JsonPropertyName("temp")] double? Temp,
    [property: JsonPropertyName("wdir")] JsonElement? Wdir,
    [property: JsonPropertyName("wspd")] int? Wspd,
    [property: JsonPropertyName("wgst")] int? Wgst,
    [property: JsonPropertyName("visib")] JsonElement? Visib,
    [property: JsonPropertyName("wxString")] string? WxString,
    /// <summary>In hundreds of feet, as the report gives it (VV001 is 100 ft).</summary>
    [property: JsonPropertyName("vertVis")] int? VertVis,
    [property: JsonPropertyName("clouds")] IReadOnlyList<NoaaCloud>? Clouds,
    [property: JsonPropertyName("fltCat")] string? FltCat,
    [property: JsonPropertyName("rawOb")] string? RawOb);

public sealed record NoaaTafPeriod(
    [property: JsonPropertyName("timeFrom")] long TimeFrom,
    [property: JsonPropertyName("timeTo")] long TimeTo,
    [property: JsonPropertyName("fcstChange")] string? FcstChange,
    [property: JsonPropertyName("probability")] int? Probability,
    [property: JsonPropertyName("wdir")] JsonElement? Wdir,
    [property: JsonPropertyName("wspd")] int? Wspd,
    [property: JsonPropertyName("wgst")] int? Wgst,
    [property: JsonPropertyName("visib")] JsonElement? Visib,
    [property: JsonPropertyName("wxString")] string? WxString,
    [property: JsonPropertyName("vertVis")] int? VertVis,
    [property: JsonPropertyName("clouds")] IReadOnlyList<NoaaCloud>? Clouds);

public sealed record NoaaTaf(
    [property: JsonPropertyName("icaoId")] string? IcaoId,
    [property: JsonPropertyName("rawTAF")] string? RawTaf,
    [property: JsonPropertyName("fcsts")] IReadOnlyList<NoaaTafPeriod>? Fcsts);

public sealed record NoaaPoint([property: JsonPropertyName("lat")] JsonElement Lat, [property: JsonPropertyName("lon")] JsonElement Lon);

public sealed record NoaaSigmet(
    [property: JsonPropertyName("seriesId")] string? SeriesId,
    [property: JsonPropertyName("airSigmetType")] string? Type,
    [property: JsonPropertyName("hazard")] string? Hazard,
    [property: JsonPropertyName("altitudeLow1")] int? Low1,
    [property: JsonPropertyName("altitudeLow2")] int? Low2,
    [property: JsonPropertyName("altitudeHi1")] int? Hi1,
    [property: JsonPropertyName("altitudeHi2")] int? Hi2,
    [property: JsonPropertyName("validTimeTo")] long? ValidTo,
    [property: JsonPropertyName("rawAirSigmet")] string? Raw,
    [property: JsonPropertyName("coords")] IReadOnlyList<NoaaPoint>? Coords);

public sealed record NoaaGairmet(
    [property: JsonPropertyName("tag")] string? Tag,
    [property: JsonPropertyName("hazard")] string? Hazard,
    [property: JsonPropertyName("severity")] string? Severity,
    [property: JsonPropertyName("due_to")] string? DueTo,
    [property: JsonPropertyName("top")] JsonElement? Top,
    [property: JsonPropertyName("base")] JsonElement? Base,
    [property: JsonPropertyName("forecastHour")] int? ForecastHour,
    [property: JsonPropertyName("expireTime")] long? ExpireTime,
    [property: JsonPropertyName("coords")] IReadOnlyList<NoaaPoint>? Coords,
    [property: JsonPropertyName("validTime")] DateTime? ValidTime = null);

/// <summary>A center weather advisory (CWA): a center's meteorologist's warning for the next two hours, often from reports.</summary>
public sealed record NoaaCwa(
    [property: JsonPropertyName("cwsu")] string? Cwsu,
    [property: JsonPropertyName("seriesId")] string? SeriesId,
    [property: JsonPropertyName("hazard")] string? Hazard,
    [property: JsonPropertyName("qualifier")] string? Qualifier,
    [property: JsonPropertyName("base")] int? Base,
    [property: JsonPropertyName("top")] int? Top,
    [property: JsonPropertyName("validTimeFrom")] long? ValidFrom,
    [property: JsonPropertyName("validTimeTo")] long? ValidTo,
    [property: JsonPropertyName("rawText")] string? Raw,
    [property: JsonPropertyName("coords")] IReadOnlyList<NoaaPoint>? Coords);

public sealed record NoaaPirep(
    [property: JsonPropertyName("obsTime")] long? ObsTime,
    [property: JsonPropertyName("acType")] string? AcType,
    [property: JsonPropertyName("lat")] double? Lat,
    [property: JsonPropertyName("lon")] double? Lon,
    [property: JsonPropertyName("fltLvl")] JsonElement? FltLvl,
    [property: JsonPropertyName("tbInt1")] string? TbInt1,
    [property: JsonPropertyName("tbInt2")] string? TbInt2,
    [property: JsonPropertyName("rawOb")] string? RawOb,
    /// <summary>"DURC" or "DURD" when it was reported in a climb or descent.</summary>
    [property: JsonPropertyName("fltLvlType")] string? FltLvlType = null);

/// <summary>A turbulence or thunderstorm area: its corners, its rating and the levels it covers.</summary>
/// <param name="LowFeet">The lowest level it covers, in feet (0 from the surface); null when it doesn't say (L13).</param>
/// <param name="HighFeet">The highest; null when it doesn't say.</param>
/// <param name="FromUtc">When it starts; for a G-AIRMET, the time its forecast is for (DECISIONS.md 470).</param>
public sealed record WeatherArea(string Id, string Kind, string Hazard, string Rating, string? Levels, DateTime? UntilUtc, string Text, IReadOnlyList<GeoPoint> Area,
    int? LowFeet = null, int? HighFeet = null, DateTime? FromUtc = null);

/// <summary>A pilot's report of the ride: where, how high, and how rough.</summary>
/// <param name="Intensity">Its own words, the rougher of its two ("LGT-MOD").</param>
/// <param name="Changing">Reported in a climb or descent.</param>
public sealed record RideReport(double Lat, double Lon, string Rating, int? Feet, string? Aircraft, DateTime SeenUtc, string Raw, string? Intensity = null,
    bool Changing = false);

public sealed class AviationWeatherClient(HttpClient http, AirportConditionsCache cache, TimeProvider clock, ILogger<AviationWeatherClient> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.AllowReadingFromString };
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();

    private static double? Num(JsonElement? e) => e switch
    {
        { ValueKind: JsonValueKind.Number } n => n.GetDouble(),
        { ValueKind: JsonValueKind.String } s when double.TryParse(s.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    private static string? Str(JsonElement? e) => e switch
    {
        { ValueKind: JsonValueKind.String } s => s.GetString(),
        { ValueKind: JsonValueKind.Number } n => n.GetRawText(),
        _ => null,
    };

    public static DateTime FromUnix(long s) => DateTime.SpecifyKind(DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime, DateTimeKind.Utc);

    private static IReadOnlyList<CloudLayer> Clouds(IReadOnlyList<NoaaCloud>? c) =>
        (c ?? []).Where(x => x.Cover is not null).Select(x => new CloudLayer(x.Cover!, x.Base)).ToList();

    public static WeatherReport Report(NoaaMetar m) =>
        new(Str(m.Wdir), m.Wspd, m.Wgst, Str(m.Visib), m.WxString, Clouds(m.Clouds), m.Temp, m.VertVis * 100);

    public static WeatherReport Report(NoaaTafPeriod p) =>
        new(Str(p.Wdir), p.Wspd, p.Wgst, Str(p.Visib), p.WxString, Clouds(p.Clouds), null, p.VertVis * 100);

    /// <summary>One answer per key, kept for <paramref name="keep"/>; while one request is out, others for the same key wait for it.</summary>
    private async Task<T?> CachedAsync<T>(string key, TimeSpan keep, string path, CancellationToken ct) where T : class
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (cache.Items.TryGetValue(key, out var hit) && now - hit.At < keep) return hit.Value as T;
        var gate = Gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (cache.Items.TryGetValue(key, out hit) && clock.GetUtcNow().UtcDateTime - hit.At < keep) return hit.Value as T;
            T? value = null;
            try
            {
                using var res = await http.GetAsync(path, ct);
                if (res.IsSuccessStatusCode && res.StatusCode != System.Net.HttpStatusCode.NoContent)
                    value = await res.Content.ReadFromJsonAsync<T>(Json, ct);
                else if (!res.IsSuccessStatusCode)
                    log.LogInformation("Aviation weather {Kind} answered {Status}", path.Split('?')[0], (int)res.StatusCode);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                log.LogInformation("Aviation weather {Kind} didn't answer: {Error}", path.Split('?')[0], ex.GetType().Name);
            }
            // A failure is kept a minute, so a slow service isn't asked again on every screen.
            cache.Items[key] = (value is null ? now - keep + TimeSpan.FromMinutes(1) : now, value);
            return value;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The latest report (METAR) at each airport, by its three-letter code.</summary>
    public async Task<Dictionary<string, NoaaMetar>> MetarsAsync(IEnumerable<string> airports, CancellationToken ct)
    {
        var map = new Dictionary<string, NoaaMetar>();
        foreach (var a in airports.Select(x => x.ToUpperInvariant()).Distinct())
        {
            var icao = Airports.Icao(a);
            if (await CachedAsync<List<NoaaMetar>>("noaa:metar:" + icao, TimeSpan.FromMinutes(5), $"metar?ids={icao}&format=json", ct) is [var m, ..])
                map[a] = m;
        }
        return map;
    }

    public async Task<Dictionary<string, NoaaTaf>> TafsAsync(IEnumerable<string> airports, CancellationToken ct)
    {
        var map = new Dictionary<string, NoaaTaf>();
        foreach (var a in airports.Select(x => x.ToUpperInvariant()).Distinct())
        {
            var icao = Airports.Icao(a);
            if (await CachedAsync<List<NoaaTaf>>("noaa:taf:" + icao, TimeSpan.FromMinutes(20), $"taf?ids={icao}&format=json", ct) is [var t, ..])
                map[a] = t;
        }
        return map;
    }

    /// <summary>
    /// Turbulence and thunderstorm areas over the US now: SIGMETs (severe turbulence, thunderstorms) and the G-AIRMETs for
    /// turbulence (moderate, high and low), each as an area with its levels.
    /// </summary>
    public async Task<IReadOnlyList<WeatherArea>> AreasAsync(CancellationToken ct)
    {
        var list = new List<WeatherArea>();
        var sig = await CachedAsync<List<NoaaSigmet>>("noaa:sigmet", TimeSpan.FromMinutes(5), "airsigmet?format=json", ct) ?? [];
        foreach (var s in sig.Where(s => s.Hazard is "TURB" or "CONVECTIVE"))
        {
            var area = Points(s.Coords);
            if (area.Count < 3) continue;
            var low = s.Low1 ?? s.Low2;
            var high = s.Hi2 ?? s.Hi1;
            var levels = low is null && high is null ? null
                : $"{(low is { } l ? FlightWeather.Level(l) : "the surface")} to {(high is { } h ? FlightWeather.Level(h) : "the top")}";
            var convective = s.Hazard == "CONVECTIVE";
            list.Add(new WeatherArea($"sigmet:{s.SeriesId}:{s.ValidTo}", convective ? "CONVECTIVE" : "SIGMET", convective ? "thunderstorms" : "turbulence", convective ? "moderate" : "severe",
                convective ? (high is { } top ? $"tops {FlightWeather.Level(top)}" : null) : levels, s.ValidTo is { } v ? FromUnix(v) : null,
                convective ? "Thunderstorms (SIGMET)" : "Severe turbulence (SIGMET)", area, convective ? 0 : low, high));
        }
        // Each forecast hour (now, 3, 6, 9 and 12 hours out), so a flight later today meets the forecast for its time.
        var gair = new List<NoaaGairmet>();
        foreach (var fore in new[] { 0, 3, 6, 9, 12 })
            gair.AddRange(await CachedAsync<List<NoaaGairmet>>($"noaa:gairmet:{fore}", TimeSpan.FromMinutes(15), $"gairmet?format=json&product=tango&fore={fore}", ct) ?? []);
        foreach (var g in gair.Where(g => g.Hazard is "TURB-HI" or "TURB-LO").DistinctBy(g => (g.Tag, g.Hazard, g.ForecastHour, g.ValidTime)))
        {
            var area = Points(g.Coords);
            if (area.Count < 3) continue;
            string Lvl(JsonElement? e) => Str(e) is { } t ? t.Equals("SFC", StringComparison.OrdinalIgnoreCase) ? "the surface"
                : int.TryParse(t, out var hundreds) ? FlightWeather.Level(hundreds * 100) : t : "?";
            var rating = FlightWeather.Rate(g.Severity) ?? "moderate";
            var valid = g.ValidTime is { } vt ? DateTime.SpecifyKind(vt.ToUniversalTime(), DateTimeKind.Utc) : (DateTime?)null;
            list.Add(new WeatherArea($"gairmet:{g.Tag}:{g.Hazard}:{g.ForecastHour}:{g.ExpireTime}", "G-AIRMET", "turbulence", rating, $"{Lvl(g.Base)} to {Lvl(g.Top)}",
                g.ExpireTime is { } x ? FromUnix(x) : null,
                $"{(rating == "moderate" ? "Moderate" : "Light")} turbulence forecast{(g.DueTo is { Length: > 0 } d ? $" ({d.ToLowerInvariant()})" : "")}", area,
                Feet(g.Base), Feet(g.Top), valid));
        }
        // Center weather advisories: turbulence and thunderstorms for the next two hours, from the center's meteorologist.
        var cwas = await CachedAsync<List<NoaaCwa>>("noaa:cwa", TimeSpan.FromMinutes(5), "cwa?format=json", ct) ?? [];
        foreach (var c in cwas)
        {
            var hazard = c.Hazard?.ToUpperInvariant();
            if (hazard is not ("TURB" or "TS")) continue;
            var area = Points(c.Coords);
            if (area.Count < 3) continue;
            var storms = hazard == "TS";
            var rating = storms ? "moderate" : FlightWeather.Rate(c.Qualifier) ?? FlightWeather.Rate(c.Raw) ?? "moderate";
            var levels = c.Base is null && c.Top is null ? null
                : $"{(c.Base is { } lo ? FlightWeather.Level(lo) : "the surface")} to {(c.Top is { } hi ? FlightWeather.Level(hi) : "the top")}";
            list.Add(new WeatherArea($"cwa:{c.Cwsu}:{c.SeriesId}:{c.ValidTo}", "CWA", storms ? "thunderstorms" : "turbulence", rating, levels,
                c.ValidTo is { } to ? FromUnix(to) : null,
                storms ? "Thunderstorms (center advisory)" : $"{char.ToUpperInvariant(rating[0])}{rating[1..]} turbulence (center advisory)", area,
                storms ? 0 : c.Base, c.Top, c.ValidFrom is { } from ? FromUnix(from) : null));
        }
        return list;
    }

    /// <summary>A G-AIRMET level as feet: "SFC" is 0, a number is hundreds of feet.</summary>
    private static int? Feet(JsonElement? e) =>
        Str(e) is { } t ? t.Equals("SFC", StringComparison.OrdinalIgnoreCase) ? 0 : int.TryParse(t, out var hundreds) ? hundreds * 100 : null : null;

    private static List<GeoPoint> Points(IReadOnlyList<NoaaPoint>? coords) =>
        (coords ?? []).Select(c => (Lat: Num(c.Lat), Lon: Num(c.Lon))).Where(c => c.Lat is not null && c.Lon is not null)
            .Select(c => new GeoPoint(c.Lat!.Value, c.Lon!.Value)).ToList();

    /// <summary>Pilot reports (and airliners' AIREPs) with a turbulence rating from the last 3 hours inside a box.</summary>
    public async Task<IReadOnlyList<RideReport>> RideReportsAsync((double MinLat, double MinLon, double MaxLat, double MaxLon) box, CancellationToken ct)
    {
        var b = string.Join(',', new[] { box.MinLat, box.MinLon, box.MaxLat, box.MaxLon }.Select(x => x.ToString("0.0", CultureInfo.InvariantCulture)));
        var reps = await CachedAsync<List<NoaaPirep>>("noaa:pirep:" + b, TimeSpan.FromMinutes(5), $"pirep?format=json&age=3&bbox={b}", ct) ?? [];
        var list = new List<RideReport>();
        foreach (var p in reps)
        {
            if (p.Lat is not { } lat || p.Lon is not { } lon) continue;
            // The rougher of its two turbulence entries, by what it means for the aircraft that sent it.
            var reporter = Turbulence.ClassOf(p.AcType);
            var intensity = new[] { p.TbInt1, p.TbInt2 }.Where(x => Turbulence.ReportEdr(x, reporter) is not null)
                .MaxBy(x => Turbulence.ReportEdr(x, reporter));
            if (intensity is null || FlightWeather.Rate(intensity) is not { } rating) continue;
            int? feet = Num(p.FltLvl) is { } fl ? (int)Math.Round(fl * 100) : null;
            list.Add(new RideReport(lat, lon, rating, feet, p.AcType, p.ObsTime is { } t ? FromUnix(t) : clock.GetUtcNow().UtcDateTime, p.RawOb ?? "",
                intensity.Trim().ToUpperInvariant(), p.FltLvlType is "DURC" or "DURD"));
        }
        return list.OrderByDescending(r => r.SeenUtc).Take(150).ToList();
    }
}
