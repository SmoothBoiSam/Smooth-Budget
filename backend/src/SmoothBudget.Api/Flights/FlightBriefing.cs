using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

/// <param name="Now">The latest report in a sentence.</param>
/// <param name="Forecast">The forecast for when you leave (origin) or land (destination), if the forecast reaches that far.</param>
/// <param name="Rules">The flight rules now: "VFR", "MVFR", "IFR" or "LIFR" (L13).</param>
public sealed record AirportWeatherDto(
    string Airport, string? Now, string? Category, DateTime? ObservedUtc, string? Raw, string? Forecast, DateTime? ForecastForUtc, string? RawForecast,
    string? Rules = null);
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
public sealed record ProfileDto(
    int CruiseFeet, bool CruiseFiled, IReadOnlyList<RideSlice> Slices, IReadOnlyList<RideBand> Bands, IReadOnlyList<RidePoint> Points, string Rating, string Why,
    DateTime OffUtc, DateTime OnUtc, IReadOnlyList<TrackPointDto> Track);
public sealed record TrackPointDto(DateTime Utc, int Feet);
/// <param name="Turbulence">The worst along your route: "smooth", "light" or "moderate" (moderate or worse).</param>
public sealed record LegWeatherDto(
    IReadOnlyList<AirportWeatherDto> Airports, string Turbulence, string Summary, IReadOnlyList<AreaDto> Areas, IReadOnlyList<RideDto> Reports, DateTime FetchedUtc);
public sealed record TimingDto(int Boarding, int TaxiOut, int Climb, int Descent, int TaxiIn);
/// <summary>Everything the flight's screen needs, saved on the phone for when there's no wifi (L8).</summary>
/// <param name="Route">The filed route's waypoints, [lat, lon] from takeoff to landing, once it's filed (DECISIONS.md 455).</param>
public sealed record BriefingDto(NextFlightDto Flight, LegWeatherDto? Weather, TimingDto Timing, DateTime SavedUtc, ProfileDto? Profile = null,
    IReadOnlyList<double[]>? Route = null);
public sealed record CarrierDto(string Flight, string Carrier, string Name);
public sealed record CarrierChoiceDto(string Code, string Name);
public sealed record PhaseSettingsDto(IReadOnlyList<CarrierDto> Carriers, IReadOnlyList<CarrierChoiceDto> Choices, TimingDto Timing);
public sealed record PhaseSettingsRequest(int? Boarding, int? TaxiOut, int? Climb, int? Descent, int? TaxiIn);
public sealed record CarrierRequest(string? Flight, string? Carrier);

/// <summary>
/// The live flight's briefing (plan 5.4, L8, DECISIONS.md 413–414): weather at both ends and turbulence along the route
/// from NOAA, the altitude graph, and the phase timers' settings. It plans no service (DECISIONS.md 443).
/// </summary>
public sealed partial class FlightBriefingService(AppDbContext db, TimeProvider clock, FlightLiveService live, AviationWeatherClient noaa, FlightWatchService watch,
    AeroApiClient api, FlightDataOptions options)
{
    /// <summary>Reports within this many nautical miles of the route count as on it.</summary>
    public const double RouteNm = 50;

    public static TimingDto Timing(FlightSettings? s) =>
        new(s?.BoardingMinutes ?? 30, s?.TaxiOutMinutes ?? 15, s?.ClimbMinutes ?? 20, s?.DescentMinutes ?? 25, s?.TaxiInMinutes ?? 8);

    /// <summary>Boarding before departure by carrier (L13): United Express boards 25 minutes out.</summary>
    public static readonly IReadOnlyDictionary<string, int> CarrierBoarding = new Dictionary<string, int> { ["UA"] = 25 };

    /// <summary>A leg's timing (L13): boarding is the carrier's when it has one, and otherwise yours; the rest are yours.</summary>
    public static TimingDto TimingFor(FlightSettings? s, string carrier) =>
        Timing(s) with { Boarding = CarrierBoarding.TryGetValue(carrier, out var d) ? d : s?.BoardingMinutes ?? 30 };

    // ---------------------------------------------------------------- weather

    public async Task<LegWeatherDto?> WeatherAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var w = await db.LegWatches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        return w is null ? null : await WeatherAsync(w, await watch.HomeZoneAsync(householdId, ct), ct);
    }

    private async Task<LegWeatherDto> WeatherAsync(LegWatch w, TimeZoneInfo home, CancellationToken ct)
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
            airports.Add(Airport(code, metars.GetValueOrDefault(code), tafs.GetValueOrDefault(code), at));

        var areas = new List<AreaDto>();
        var reports = new List<RideDto>();
        if (around.Count > 0)
        {
            var box = FlightWeather.Box(around, 1.5);
            bool InBox(GeoPoint p) => p.Lat >= box.MinLat && p.Lat <= box.MaxLat && p.Lon >= box.MinLon && p.Lon <= box.MaxLon;
            foreach (var a in await noaa.AreasAsync(ct))
            {
                if (a.UntilUtc is { } until && until < now) continue;
                if (!a.Area.Any(InBox) && !around.Any(p => FlightWeather.Inside(a.Area, p))) continue;
                areas.Add(new AreaDto(a.Id, a.Kind, a.Hazard, a.Rating, a.Levels, a.UntilUtc, a.Text,
                    a.Area.Select(p => new[] { Math.Round(p.Lon, 3), Math.Round(p.Lat, 3) }).ToList(), route.Count > 0 && FlightWeather.Touches(a.Area, route),
                    a.LowFeet, a.HighFeet));
            }
            foreach (var r in await noaa.RideReportsAsync(box, ct))
                reports.Add(new RideDto(r.Lat, r.Lon, r.Rating, r.Feet is { } f ? FlightWeather.Level(f) : null, r.Aircraft, r.SeenUtc, r.Raw,
                    route.Count > 0 && FlightWeather.FromRoute(new(r.Lat, r.Lon), route) <= RouteNm, r.Feet));
        }
        var onRoute = reports.Where(r => r.OnRoute).Select(r => r.Rating).Concat(areas.Where(a => a.OnRoute).Select(a => a.Rating)).ToList();
        var worst = onRoute.MaxBy(FlightWeather.Rank) ?? "smooth";
        return new LegWeatherDto(airports, worst, FlightWeather.Summary(worst, reports.Count(r => r.OnRoute), areas.Count(a => a.OnRoute)), areas, reports, now);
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
        var weather = await WeatherAsync(w, home, ct);
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        var timing = TimingFor(s, await CarrierAsync(householdId, w.Flight, ct));
        var route = await RouteAsync(id, home, ct);
        return new BriefingDto(flight, weather, timing, clock.GetUtcNow().UtcDateTime, await ProfileAsync(w, flight, weather, timing, route, ct), route);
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

    /// <summary>The altitude graph for a leg (L13), from its times, its filed altitude, the weather along it and its live line.</summary>
    private async Task<ProfileDto?> ProfileAsync(LegWatch w, NextFlightDto flight, LegWeatherDto weather, TimingDto timing, IReadOnlyList<double[]>? route, CancellationToken ct)
    {
        if (flight.Leg is not { } l || Airports.Find(w.Origin) is not { } from || Airports.Find(w.Destination) is not { } to || w.Origin == w.Destination) return null;
        var t = l.Times;
        var off = t.Off ?? t.Out.AddMinutes(timing.TaxiOut);
        var on = t.On ?? t.In.AddMinutes(-timing.TaxiIn);
        if (on <= off) on = off.AddMinutes(Math.Max(20, (l.BlockMinutes ?? 60) - timing.TaxiOut - timing.TaxiIn));
        var air = Math.Max(10, (on - off).TotalMinutes);
        static IReadOnlyList<GeoPoint> Polygon(IReadOnlyList<double[]> a) => a.Select(p => new GeoPoint(p[1], p[0])).ToList();
        var r = RideProfile.Build(new(from.Lat, from.Lon), new(to.Lat, to.Lon), w.FiledFeet, timing.Climb / air, timing.Descent / air,
            weather.Areas.Where(a => a.Hazard is "turbulence" or "thunderstorms").Select(a => new RideArea(Polygon(a.Area), a.Rating, a.LowFeet, a.HighFeet, a.Text, a.Kind == "G-AIRMET")).ToList(),
            weather.Reports.Select(x => new RideReportPoint(new(x.Lat, x.Lon), x.Rating, x.Feet, x.Raw, x.SeenUtc)).ToList(),
            route?.Select(p => new GeoPoint(p[0], p[1])).ToList(), clock.GetUtcNow().UtcDateTime);
        var track = await db.LegTrackPoints.AsNoTracking().Where(x => x.LegWatchId == w.Id).OrderBy(x => x.SeenUtc)
            .Select(x => new TrackPointDto(x.SeenUtc, x.AltitudeFeet)).ToListAsync(ct);
        return new ProfileDto(r.CruiseFeet, r.CruiseFiled, r.Slices, r.Bands, r.Points, r.Rating, r.Why, off, on, track);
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
        if (new[] { req.Boarding, req.TaxiOut, req.Climb, req.Descent, req.TaxiIn }.Any(x => x is < 0 or > 120)) return "Keep each time from 0 to 120 minutes.";
        var s = await db.FlightSettings.SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        if (s is null) db.FlightSettings.Add(s = new FlightSettings { HouseholdId = householdId });
        if (req.Boarding is { } b) s.BoardingMinutes = b;
        if (req.TaxiOut is { } to) s.TaxiOutMinutes = to;
        if (req.Climb is { } c) s.ClimbMinutes = c;
        if (req.Descent is { } d) s.DescentMinutes = d;
        if (req.TaxiIn is { } ti) s.TaxiInMinutes = ti;
        s.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return null;
    }
}
