using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

/// <param name="Now">The latest report in a sentence.</param>
/// <param name="Forecast">The forecast for when you leave (origin) or land (destination), if the forecast reaches that far.</param>
public sealed record AirportWeatherDto(
    string Airport, string? Now, string? Category, DateTime? ObservedUtc, string? Raw, string? Forecast, DateTime? ForecastForUtc, string? RawForecast);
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
public sealed record BriefingDto(NextFlightDto Flight, LegWeatherDto? Weather, ServicePlan Service, TimingDto Timing, DateTime SavedUtc, ProfileDto? Profile = null);
public sealed record RulesInfoDto(string? Source, string Revision, string? RevisionDate, DateTime LoadedUtc, IReadOnlyList<string> Partners);
public sealed record CarrierDto(string Flight, string Carrier, string Name);
public sealed record CarrierChoiceDto(string Code, string Name);
public sealed record ServiceSettingsDto(RulesInfoDto? Rules, IReadOnlyList<CarrierDto> Carriers, IReadOnlyList<CarrierChoiceDto> Choices, TimingDto Timing);
public sealed record ServiceSettingsRequest(int? Boarding, int? TaxiOut, int? Climb, int? Descent, int? TaxiIn);
public sealed record RulesRequest(string? Json);
public sealed record CarrierRequest(string? Flight, string? Carrier);
public sealed record ServiceBandRequest(string? Band);

/// <summary>
/// The live flight's briefing (plan 5.4, L8, DECISIONS.md 413–414): weather at both ends and turbulence along the route
/// from NOAA, the suggested service from your private rules, catering where you land, and the phase timers' settings.
/// </summary>
public sealed partial class FlightBriefingService(AppDbContext db, TimeProvider clock, FlightLiveService live, AviationWeatherClient noaa, FlightWatchService watch)
{
    /// <summary>Reports within this many nautical miles of the route count as on it.</summary>
    public const double RouteNm = 50;

    public static TimingDto Timing(FlightSettings? s) =>
        new(s?.BoardingMinutes ?? 30, s?.TaxiOutMinutes ?? 15, s?.ClimbMinutes ?? 20, s?.DescentMinutes ?? 25, s?.TaxiInMinutes ?? 8);

    /// <summary>Boarding before departure by carrier when your rules file doesn't say (L13): United Express boards 25 minutes out.</summary>
    public static readonly IReadOnlyDictionary<string, int> CarrierBoarding = new Dictionary<string, int> { ["UA"] = 25 };

    /// <summary>
    /// A leg's timing (L13): boarding is the carrier's, from your rules file or the built-in default, and otherwise yours;
    /// the rest are yours.
    /// </summary>
    public static TimingDto TimingFor(FlightSettings? s, ServiceRules? rules, string carrier) =>
        Timing(s) with
        {
            Boarding = rules?.Partners.FirstOrDefault(p => p.Code == carrier)?.BoardingMinutes is { } b and > 0 and < 120 ? b
                : CarrierBoarding.TryGetValue(carrier, out var d) ? d : s?.BoardingMinutes ?? 30,
        };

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
            m?.ObsTime is { } o ? AviationWeatherClient.FromUnix(o) : null, m?.RawOb, forecast, forUtc, t?.RawTaf);
    }

    // ---------------------------------------------------------------- the service plan

    private async Task<ServiceRules?> RulesAsync(Guid householdId, CancellationToken ct) =>
        await db.ServiceRuleSets.AsNoTracking().Where(r => r.HouseholdId == householdId).Select(r => r.Json).SingleOrDefaultAsync(ct) is { } json
            ? ServicePlanner.Read(json).Rules : null;

    public async Task<string> CarrierAsync(Guid householdId, string flight, CancellationToken ct) =>
        await db.CarrierOverrides.AsNoTracking().Where(c => c.HouseholdId == householdId && c.Flight == flight).Select(c => c.Carrier).SingleOrDefaultAsync(ct)
        ?? ServicePlanner.CarrierOf(flight);

    /// <summary>The usable cruise time: block less taxi, climb and descent; once airborne with live data, takeoff to the expected landing.</summary>
    public static int? CruiseMinutes(LegWatch w, TimingDto t, TimeZoneInfo home)
    {
        int? minutes;
        if (w.ActualOffUtc is { } off && (w.ActualOnUtc ?? w.EstimatedOnUtc) is { } on)
            minutes = (int)Math.Round((on - off).TotalMinutes) - t.Climb - t.Descent;
        else
        {
            var block = w.BlockMinutes ?? (w.ScheduledInUtc is { } si && w.ScheduledOutUtc is { } so ? (int)Math.Round((si - so).TotalMinutes)
                : (int)Math.Round((FlightWatchService.ArrivalUtc(w, home) - FlightWatchService.DepartureUtc(w, home)).TotalMinutes));
            minutes = block - t.TaxiOut - t.TaxiIn - t.Climb - t.Descent;
        }
        return Math.Max(0, minutes.Value);
    }

    public async Task<ServicePlan?> ServiceAsync(Guid householdId, Guid id, string? turbulence, CancellationToken ct)
    {
        var w = await db.LegWatches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (w is null) return null;
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        var (rules, carrier) = (await RulesAsync(householdId, ct), await CarrierAsync(householdId, w.Flight, ct));
        return Plan(w, rules, carrier, TimingFor(s, rules, carrier), await watch.HomeZoneAsync(householdId, ct), turbulence);
    }

    private static ServicePlan Plan(LegWatch w, ServiceRules? rules, string carrier, TimingDto timing, TimeZoneInfo home, string? turbulence) =>
        ServicePlanner.Plan(rules, carrier, ServicePlanner.LegAircraft(w.AircraftType, w.ScheduleAircraft), w.Origin, w.Destination,
            Airports.Miles(w.Origin, w.Destination), CruiseMinutes(w, timing, home), turbulence, w.ServiceBand);

    /// <summary>The whole briefing, for the phone to keep: the flight, its weather, the service and the timers.</summary>
    public async Task<BriefingDto?> BriefingAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        if (await live.LegAsync(householdId, id, ct) is not { } flight) return null;
        var w = await db.LegWatches.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        var home = await watch.HomeZoneAsync(householdId, ct);
        var weather = await WeatherAsync(w, home, ct);
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        var (rules, carrier) = (await RulesAsync(householdId, ct), await CarrierAsync(householdId, w.Flight, ct));
        var timing = TimingFor(s, rules, carrier);
        var plan = Plan(w, rules, carrier, timing, home, weather.Turbulence);
        return new BriefingDto(flight, weather, plan, timing, clock.GetUtcNow().UtcDateTime, await ProfileAsync(w, flight, weather, timing, ct));
    }

    /// <summary>The altitude graph for a leg (L13), from its times, its filed altitude, the weather along it and its live line.</summary>
    private async Task<ProfileDto?> ProfileAsync(LegWatch w, NextFlightDto flight, LegWeatherDto weather, TimingDto timing, CancellationToken ct)
    {
        if (flight.Leg is not { } l || Airports.Find(w.Origin) is not { } from || Airports.Find(w.Destination) is not { } to || w.Origin == w.Destination) return null;
        var t = l.Times;
        var off = t.Off ?? t.Out.AddMinutes(timing.TaxiOut);
        var on = t.On ?? t.In.AddMinutes(-timing.TaxiIn);
        if (on <= off) on = off.AddMinutes(Math.Max(20, (l.BlockMinutes ?? 60) - timing.TaxiOut - timing.TaxiIn));
        var air = Math.Max(10, (on - off).TotalMinutes);
        static IReadOnlyList<GeoPoint> Polygon(IReadOnlyList<double[]> a) => a.Select(p => new GeoPoint(p[1], p[0])).ToList();
        var r = RideProfile.Build(new(from.Lat, from.Lon), new(to.Lat, to.Lon), w.FiledFeet, timing.Climb / air, timing.Descent / air,
            weather.Areas.Where(a => a.Hazard is "turbulence" or "thunderstorms").Select(a => new RideArea(Polygon(a.Area), a.Rating, a.LowFeet, a.HighFeet, a.Text)).ToList(),
            weather.Reports.Select(x => new RideReportPoint(new(x.Lat, x.Lon), x.Rating, x.Feet, x.Raw)).ToList());
        var track = await db.LegTrackPoints.AsNoTracking().Where(x => x.LegWatchId == w.Id).OrderBy(x => x.SeenUtc)
            .Select(x => new TrackPointDto(x.SeenUtc, x.AltitudeFeet)).ToListAsync(ct);
        return new ProfileDto(r.CruiseFeet, r.CruiseFiled, r.Slices, r.Bands, r.Points, r.Rating, r.Why, off, on, track);
    }

    // ---------------------------------------------------------------- yours: the band, the carrier, the rules, the timers

    public async Task<string?> SetBandAsync(Guid householdId, Guid id, string? band, CancellationToken ct)
    {
        var w = await db.LegWatches.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (w is null) return "not found";
        if (band is { Length: > 0 })
        {
            var rules = await RulesAsync(householdId, ct);
            var carrier = await CarrierAsync(householdId, w.Flight, ct);
            if (rules?.Partners.FirstOrDefault(p => p.Code == carrier)?.Bands.FirstOrDefault(b => b.Name.Equals(band, StringComparison.OrdinalIgnoreCase)) is not { } found)
                return "Pick one of the service bands in your rules.";
            band = found.Name;
        }
        w.ServiceBand = band is { Length: > 0 } ? band : null;
        await db.SaveChangesAsync(ct);
        return null;
    }

    [GeneratedRegex("^[A-Z]{0,2}[0-9]{1,5}$")]
    private static partial Regex FlightShape();

    public async Task<string?> SetCarrierAsync(Guid householdId, CarrierRequest req, CancellationToken ct)
    {
        var flight = req.Flight?.Trim().ToUpperInvariant() ?? "";
        if (!FlightShape().IsMatch(flight)) return "Enter the flight number, like 5501.";
        var digits = new string(flight.Where(char.IsAsciiDigit).ToArray());
        var carrier = req.Carrier?.Trim().ToUpperInvariant();
        if (carrier is { Length: > 0 } && !ServicePlanner.Carriers.ContainsKey(carrier)) return "Pick United Express, Delta Connection, American Eagle or Alaska.";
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

    public async Task<ServiceSettingsDto> SettingsAsync(Guid householdId, CancellationToken ct)
    {
        var set = await db.ServiceRuleSets.AsNoTracking().SingleOrDefaultAsync(r => r.HouseholdId == householdId, ct);
        RulesInfoDto? info = null;
        if (set is not null)
            info = new RulesInfoDto(set.Source, set.Revision, set.RevisionDate, set.LoadedUtc,
                ServicePlanner.Read(set.Json).Rules?.Partners.Select(p => ServicePlanner.Carriers[p.Code]).ToList() ?? []);
        var carriers = await db.CarrierOverrides.AsNoTracking().Where(c => c.HouseholdId == householdId).OrderBy(c => c.Flight).ToListAsync(ct);
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        return new ServiceSettingsDto(info, carriers.Select(c => new CarrierDto(c.Flight, c.Carrier, ServicePlanner.Carriers[c.Carrier])).ToList(),
            ServicePlanner.Carriers.Select(c => new CarrierChoiceDto(c.Key, c.Value)).ToList(), Timing(s));
    }

    public async Task<string?> SaveSettingsAsync(Guid householdId, ServiceSettingsRequest req, CancellationToken ct)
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

    /// <summary>Loads your rules file in place of the last one. Only its checked contents are kept.</summary>
    public async Task<string?> SaveRulesAsync(Guid householdId, string? json, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(json)) return "Choose your rules file.";
        var (rules, problem) = ServicePlanner.Read(json);
        if (rules is null) return problem;
        var set = await db.ServiceRuleSets.SingleOrDefaultAsync(r => r.HouseholdId == householdId, ct);
        if (set is null) db.ServiceRuleSets.Add(set = new ServiceRuleSet { HouseholdId = householdId, Revision = rules.Revision, Json = json });
        (set.Source, set.Revision, set.RevisionDate, set.Json, set.LoadedUtc) =
            (rules.Source, rules.Revision, rules.RevisionDate, System.Text.Json.JsonSerializer.Serialize(rules), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>The made-up example rules that ship with the app (the demo's), with the same shape as your private file.</summary>
    public static string ExampleRules()
    {
        using var stream = typeof(FlightBriefingService).Assembly.GetManifestResourceStream("service-rules.example.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public async Task RemoveRulesAsync(Guid householdId, CancellationToken ct) =>
        await db.ServiceRuleSets.Where(r => r.HouseholdId == householdId).ExecuteDeleteAsync(ct);
}
