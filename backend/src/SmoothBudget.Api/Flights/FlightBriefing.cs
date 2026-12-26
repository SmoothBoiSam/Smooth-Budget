using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

/// <param name="Now">The latest report in a sentence.</param>
/// <param name="Forecast">The forecast for when you leave (origin) or land (destination), if the forecast reaches that far.</param>
/// <param name="Rules">The flight rules now: "VFR", "MVFR", "IFR" or "LIFR" (L13); no longer shown (DECISIONS.md 474).</param>
/// <param name="Ops">The airport's operations now, from the FAA (DECISIONS.md 474): on time, delays, a ground stop or closed.</param>
public sealed record AirportWeatherDto(
    string Airport, string? Now, string? Category, DateTime? ObservedUtc, string? Raw, string? Forecast, DateTime? ForecastForUtc, string? RawForecast,
    string? Rules = null, AirportOps? Ops = null);
/// <param name="Area">Corners as [lon, lat], ready for the map.</param>
/// <param name="OnRoute">It touches your route (not just the map around it).</param>
public sealed record AreaDto(string Id, string Kind, string Hazard, string Rating, string? Levels, DateTime? UntilUtc, string Text, IReadOnlyList<double[]> Area, bool OnRoute,
    int? LowFeet = null, int? HighFeet = null);
public sealed record RideDto(double Lat, double Lon, string Rating, string? Level, string? Aircraft, DateTime SeenUtc, string Raw, bool OnRoute, int? Feet = null);
/// <summary>
/// The altitude graph (L13, DECISIONS.md 431): the planned profile with the ride at each slice, the turbulence areas and
/// pilot reports at their levels along the route, the ride estimate and what it's from, and the live line: where the plane
/// was each time the app looked while it was in the air, between takeoff and the expected landing.
/// </summary>
/// <param name="Now">The ride where the plane is right now, while it flies (DECISIONS.md 470).</param>
public sealed record ProfileDto(
    int CruiseFeet, bool CruiseFiled, IReadOnlyList<RideSlice> Slices, IReadOnlyList<RideBand> Bands, IReadOnlyList<RidePoint> Points, string Rating, string Why,
    DateTime OffUtc, DateTime OnUtc, IReadOnlyList<TrackPointDto> Track, RideNow? Now = null);
public sealed record TrackPointDto(DateTime Utc, int Feet);
/// <param name="Turbulence">The worst reported or forecast along your route: "smooth", "light", "moderate" or "severe".</param>
public sealed record LegWeatherDto(
    IReadOnlyList<AirportWeatherDto> Airports, string Turbulence, string Summary, IReadOnlyList<AreaDto> Areas, IReadOnlyList<RideDto> Reports, DateTime FetchedUtc);
/// <summary>A leg's taxi, climb and descent minutes (DECISIONS.md 471), and where they come from in a sentence.</summary>
public sealed record TimingDto(int TaxiOut, int Climb, int Descent, int TaxiIn, string? Why = null);
/// <summary>Everything the flight's screen needs, saved on the phone for when there's no wifi (L8).</summary>
/// <param name="Route">The filed route's waypoints, [lat, lon] from takeoff to landing, once it's filed (DECISIONS.md 455).</param>
public sealed record BriefingDto(NextFlightDto Flight, LegWeatherDto? Weather, TimingDto Timing, DateTime SavedUtc, ProfileDto? Profile = null,
    IReadOnlyList<double[]>? Route = null);
public sealed record CarrierDto(string Flight, string Carrier, string Name);
public sealed record CarrierChoiceDto(string Code, string Name);
public sealed record PhaseSettingsDto(IReadOnlyList<CarrierDto> Carriers, IReadOnlyList<CarrierChoiceDto> Choices, TimingDto Timing);
/// <summary>Your taxi times for when no data says (DECISIONS.md 471).</summary>
public sealed record PhaseSettingsRequest(int? TaxiOut, int? TaxiIn);
public sealed record CarrierRequest(string? Flight, string? Carrier);

/// <summary>
/// The live flight's briefing (plan 5.4, L8, DECISIONS.md 413–414): weather at both ends and turbulence along the route
/// from NOAA, the altitude graph, and the phase timers' settings. It plans no service (DECISIONS.md 443).
/// </summary>
public sealed partial class FlightBriefingService(AppDbContext db, TimeProvider clock, FlightLiveService live, AviationWeatherClient noaa, FlightWatchService watch,
    AeroApiClient api, FlightDataOptions options, TurbulenceGridCache grids, LegTimingService timings, AirportStatusClient faa)
{
    /// <summary>Reports within this many nautical miles of the route count as on it.</summary>
    public const double RouteNm = 50;

    /// <summary>Your settings' times: taxi out and in for when no data says; climb and descent a regional jet's usual to FL240.</summary>
    public static TimingDto Timing(FlightSettings? s) => new(s?.TaxiOutMinutes ?? 15, 12, 16, s?.TaxiInMinutes ?? 8);

    // ---------------------------------------------------------------- weather

    public async Task<LegWeatherDto?> WeatherAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var w = await db.LegWatches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        return w is null ? null : (await WeatherAsync(w, await watch.HomeZoneAsync(householdId, ct), ct)).Dto;
    }

    /// <summary>
    /// The weather for a leg: what the screen shows (a G-AIRMET only for the hour nearest now), and for the ride estimate every
    /// advisory around the route (each G-AIRMET hour) and every pilot report with its own words and aircraft.
    /// </summary>
    private async Task<(LegWeatherDto Dto, List<WeatherArea> Areas, List<RideReport> Reports)> WeatherAsync(LegWatch w, TimeZoneInfo home, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var from = Airports.Find(w.Origin);
        var to = Airports.Find(w.Destination);
        var route = from is not null && to is not null ? FlightWeather.Route(new(from.Lat, from.Lon), new(to.Lat, to.Lon)) : [];
        // The map around the plane coming in too, while it's on its way.
        var around = route.ToList();
        if (w.InboundOrigin is { } io && w.InboundActualInUtc is null && w.ActualOutUtc is null && Airports.Find(io) is { } inb && from is not null)
            around.AddRange(FlightWeather.Route(new(inb.Lat, inb.Lon), new(from.Lat, from.Lon)));

        var airports = new List<AirportWeatherDto>();
        var metars = await noaa.MetarsAsync([w.Origin, w.Destination], ct);
        var tafs = await noaa.TafsAsync([w.Origin, w.Destination], ct);
        foreach (var (code, at) in new[] { (w.Origin, FlightWatchService.DepartureUtc(w, home)), (w.Destination, FlightWatchService.ArrivalUtc(w, home)) })
            airports.Add(Airport(code, metars.GetValueOrDefault(code), tafs.GetValueOrDefault(code), at) with { Ops = await faa.ForAsync(code, code == w.Origin, ct) });

        var areas = new List<AreaDto>();
        var reports = new List<RideDto>();
        var allAreas = new List<WeatherArea>();
        var allReports = new List<RideReport>();
        if (around.Count > 0)
        {
            var box = FlightWeather.Box(around, 1.5);
            bool InBox(GeoPoint p) => p.Lat >= box.MinLat && p.Lat <= box.MaxLat && p.Lon >= box.MinLon && p.Lon <= box.MaxLon;
            var near = (await noaa.AreasAsync(ct)).Where(a => (a.UntilUtc is not { } until || until >= now) && (a.Area.Any(InBox) || around.Any(p => FlightWeather.Inside(a.Area, p)))).ToList();
            allAreas.AddRange(near);
            // On the map, a G-AIRMET only for the forecast hour nearest now.
            var shown = near.Where(a => a.Kind == "G-AIRMET" && a.FromUtc is not null).Select(a => a.FromUtc!.Value).Distinct()
                .OrderBy(t => Math.Abs((t - now).TotalMinutes)).Cast<DateTime?>().FirstOrDefault();
            foreach (var a in near.Where(a => a.Kind != "G-AIRMET" || a.FromUtc is null || a.FromUtc == shown))
            {
                areas.Add(new AreaDto(a.Id, a.Kind, a.Hazard, a.Rating, a.Levels, a.UntilUtc, a.Text,
                    a.Area.Select(p => new[] { Math.Round(p.Lon, 3), Math.Round(p.Lat, 3) }).ToList(), route.Count > 0 && FlightWeather.Touches(a.Area, route),
                    a.LowFeet, a.HighFeet));
            }
            allReports.AddRange(await noaa.RideReportsAsync(box, ct));
            foreach (var r in allReports)
                reports.Add(new RideDto(r.Lat, r.Lon, r.Rating, r.Feet is { } f ? FlightWeather.Level(f) : null, r.Aircraft, r.SeenUtc, r.Raw,
                    route.Count > 0 && FlightWeather.FromRoute(new(r.Lat, r.Lon), route) <= RouteNm, r.Feet));
        }
        var onRoute = reports.Where(r => r.OnRoute).Select(r => r.Rating).Concat(areas.Where(a => a.OnRoute).Select(a => a.Rating)).ToList();
        var worst = onRoute.MaxBy(FlightWeather.Rank) ?? "smooth";
        return (new LegWeatherDto(airports, worst, FlightWeather.Summary(worst, reports.Count(r => r.OnRoute), areas.Count(a => a.OnRoute)), areas, reports, now), allAreas, allReports);
    }

    private static AirportWeatherDto Airport(string code, NoaaMetar? m, NoaaTaf? t, DateTime atUtc)
    {
        string? forecast = null;
        DateTime? forUtc = null;
        if (t?.Fcsts is { Count: > 0 } periods)
        {
            bool Covers(NoaaTafPeriod p) => AviationWeatherClient.FromUnix(p.TimeFrom) <= atUtc && atUtc < AviationWeatherClient.FromUnix(p.TimeTo);
            var main = periods.LastOrDefault(p => p.FcstChange is null or "FM" or "BECMG" && Covers(p));
            var atTimes = periods.LastOrDefault(p => p.FcstChange is "TEMPO" or "PROB" && Covers(p));
            if (main is not null)
            {
                forecast = FlightWeather.Describe(AviationWeatherClient.Report(main));
                if (atTimes is not null && FlightWeather.Describe(AviationWeatherClient.Report(atTimes)) is { Length: > 0 } extra)
                    forecast += $" {(atTimes.Probability is { } pr ? $"{pr}% chance of" : "At times:")} {char.ToLowerInvariant(extra[0])}{extra[1..]}";
                forUtc = atUtc;
            }
        }
        return new AirportWeatherDto(code, m is null ? null : FlightWeather.Describe(AviationWeatherClient.Report(m)), FlightWeather.Category(m?.FltCat),
            m?.ObsTime is { } o ? AviationWeatherClient.FromUnix(o) : null, m?.RawOb, forecast, forUtc, t?.RawTaf,
            m?.FltCat?.Trim().ToUpperInvariant() switch { "VFR" => "VFR", "MVFR" => "MVFR", "IFR" => "IFR", "LIFR" => "LIFR", _ => null });
    }

    // ---------------------------------------------------------------- the carrier

    public async Task<string> CarrierAsync(Guid householdId, string flight, CancellationToken ct) =>
        await db.CarrierOverrides.AsNoTracking().Where(c => c.HouseholdId == householdId && c.Flight == flight).Select(c => c.Carrier).SingleOrDefaultAsync(ct)
        ?? FlightCodes.CarrierOf(flight);

    /// <summary>The whole briefing, for the phone to keep: the flight, its weather, the altitude graph and the timers.</summary>
    public async Task<BriefingDto?> BriefingAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        if (await live.LegAsync(householdId, id, ct) is not { } flight) return null;
        var w = await db.LegWatches.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        var home = await watch.HomeZoneAsync(householdId, ct);
        var (weather, areas, reports) = await WeatherAsync(w, home, ct);
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        var timing = await timings.ForAsync(w, s, home, ct);
        var route = await RouteAsync(id, home, ct);
        return new BriefingDto(flight, weather, timing, clock.GetUtcNow().UtcDateTime, await ProfileAsync(w, flight, areas, reports, timing, route, ct), route);
    }

    /// <summary>
    /// The filed route (DECISIONS.md 455): asked for once the flight is within 3 hours, up to 4 times half an hour apart until
    /// it's filed, then kept. Waypoints far off the way (over 500 nm from the straight line) are left out as bad data.
    /// </summary>
    private async Task<IReadOnlyList<double[]>?> RouteAsync(Guid id, TimeZoneInfo home, CancellationToken ct)
    {
        var w = await db.LegWatches.SingleAsync(x => x.Id == id, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (w.Route is null && w.FaFlightId is { } fa && options.IsConfigured && w.RouteTries < 4 && w.ActualInUtc is null && !w.Cancelled
            && (w.RouteCheckedUtc is null || now - w.RouteCheckedUtc > TimeSpan.FromMinutes(30))
            && FlightWatchService.DepartureUtc(w, home) - now < TimeSpan.FromHours(3)
            && Airports.Find(w.Origin) is { } a && Airports.Find(w.Destination) is { } b)
        {
            (w.RouteTries, w.RouteCheckedUtc) = (w.RouteTries + 1, now);
            if (await api.RouteAsync(db, fa, ct) is { Count: > 0 } fixes)
            {
                var line = FlightWeather.Route(new(a.Lat, a.Lon), new(b.Lat, b.Lon), 25);
                var points = fixes.Where(f => f.Latitude is not null && f.Longitude is not null).Select(f => new GeoPoint(f.Latitude!.Value, f.Longitude!.Value))
                    .Where(p => FlightWeather.FromRoute(p, line) <= 500).ToList();
                if (points.Count >= 1)
                    w.Route = JsonSerializer.Serialize(new[] { new GeoPoint(a.Lat, a.Lon) }.Concat(points).Append(new GeoPoint(b.Lat, b.Lon))
                        .Select(p => new[] { Math.Round(p.Lat, 4), Math.Round(p.Lon, 4) }));
            }
            await db.SaveChangesAsync(ct);
        }
        return w.Route is null ? null : JsonSerializer.Deserialize<double[][]>(w.Route);
    }

    /// <summary>
    /// The altitude graph for a leg (L13, DECISIONS.md 470), from its times, its filed altitude, NOAA's turbulence nowcast, the
    /// advisories and pilot reports along it, and its live line: where the plane is now, and the altitude it's level at.
    /// </summary>
    private async Task<ProfileDto?> ProfileAsync(LegWatch w, NextFlightDto flight, List<WeatherArea> areas, List<RideReport> reports, TimingDto timing,
        IReadOnlyList<double[]>? route, CancellationToken ct)
    {
        if (flight.Leg is not { } l || Airports.Find(w.Origin) is not { } from || Airports.Find(w.Destination) is not { } to || w.Origin == w.Destination) return null;
        var t = l.Times;
        var off = t.Off ?? t.Out.AddMinutes(timing.TaxiOut);
        var on = t.On ?? t.In.AddMinutes(-timing.TaxiIn);
        if (on <= off) on = off.AddMinutes(Math.Max(20, (l.BlockMinutes ?? 60) - timing.TaxiOut - timing.TaxiIn));
        var air = Math.Max(10, (on - off).TotalMinutes);
        var now = clock.GetUtcNow().UtcDateTime;
        var points = await db.LegTrackPoints.AsNoTracking().Where(x => x.LegWatchId == w.Id).OrderBy(x => x.SeenUtc).ToListAsync(ct);
        // In the air, with a position from the last 20 minutes: the ride there, and level when its last three agree within 500 ft.
        RideLive? here = null;
        if (w.ActualOffUtc is not null && w.ActualOnUtc is null && w.ActualInUtc is null && points.Count > 0 && points[^1] is var last && now - last.SeenUtc <= TimeSpan.FromMinutes(20))
        {
            var recent = points.TakeLast(3).Select(p => p.AltitudeFeet).ToList();
            here = new RideLive(new(last.Lat, last.Lon), last.AltitudeFeet, recent.Count == 3 && recent.Max() - recent.Min() <= 500);
        }
        var r = RideProfile.Build(new(from.Lat, from.Lon), new(to.Lat, to.Lon), w.FiledFeet, timing.Climb / air, timing.Descent / air,
            areas.Where(a => a.Hazard is "turbulence" or "thunderstorms")
                .Select(a => new RideArea(a.Area, a.Rating, a.LowFeet, a.HighFeet, a.Text, a.Kind, a.FromUtc, a.UntilUtc, a.Hazard == "thunderstorms")).ToList(),
            reports.Select(x => new RideReportPoint(new(x.Lat, x.Lon), x.Rating, x.Feet, x.Raw, x.SeenUtc, x.Intensity, Turbulence.ClassOf(x.Aircraft), x.Changing)).ToList(),
            route?.Select(p => new GeoPoint(p[0], p[1])).ToList(), now, grids.Current(), off, on, Turbulence.ClassOf(l.Aircraft), here);
        return new ProfileDto(r.CruiseFeet, r.CruiseFiled, r.Slices, r.Bands, r.Points, r.Rating, r.Why, off, on,
            points.Select(x => new TrackPointDto(x.SeenUtc, x.AltitudeFeet)).ToList(), r.Now);
    }

    // ---------------------------------------------------------------- yours: the carrier and the timers

    [GeneratedRegex("^[A-Z]{0,2}[0-9]{1,5}$")]
    private static partial Regex FlightShape();

    public async Task<string?> SetCarrierAsync(Guid householdId, CarrierRequest req, CancellationToken ct)
    {
        var flight = req.Flight?.Trim().ToUpperInvariant() ?? "";
        if (!FlightShape().IsMatch(flight)) return "Enter the flight number, like 5501.";
        var digits = new string(flight.Where(char.IsAsciiDigit).ToArray());
        var carrier = req.Carrier?.Trim().ToUpperInvariant();
        if (carrier is { Length: > 0 } && !FlightCodes.Carriers.ContainsKey(carrier)) return "Pick United Express, Delta Connection, American Eagle or Alaska.";
        var row = await db.CarrierOverrides.SingleOrDefaultAsync(c => c.HouseholdId == householdId && c.Flight == digits, ct);
        // Back to United Express (or none given): nothing to remember.
        if (carrier is null or "" or "UA")
        {
            if (row is not null) db.CarrierOverrides.Remove(row);
        }
        else if (row is null) db.CarrierOverrides.Add(new CarrierOverride { HouseholdId = householdId, Flight = digits, Carrier = carrier });
        else row.Carrier = carrier;
        await db.SaveChangesAsync(ct);
        return null;
    }

    public async Task<PhaseSettingsDto> SettingsAsync(Guid householdId, CancellationToken ct)
    {
        var carriers = await db.CarrierOverrides.AsNoTracking().Where(c => c.HouseholdId == householdId).OrderBy(c => c.Flight).ToListAsync(ct);
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        return new PhaseSettingsDto(carriers.Select(c => new CarrierDto(c.Flight, c.Carrier, FlightCodes.Carriers[c.Carrier])).ToList(),
            FlightCodes.Carriers.Select(c => new CarrierChoiceDto(c.Key, c.Value)).ToList(), Timing(s));
    }

    public async Task<string?> SaveSettingsAsync(Guid householdId, PhaseSettingsRequest req, CancellationToken ct)
    {
        if (new[] { req.TaxiOut, req.TaxiIn }.Any(x => x is < 0 or > 120)) return "Keep each time from 0 to 120 minutes.";
        var s = await db.FlightSettings.SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        if (s is null) db.FlightSettings.Add(s = new FlightSettings { HouseholdId = householdId });
        if (req.TaxiOut is { } to) s.TaxiOutMinutes = to;
        if (req.TaxiIn is { } ti) s.TaxiInMinutes = ti;
        s.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return null;
    }
}
