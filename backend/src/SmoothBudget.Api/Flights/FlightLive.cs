using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;

namespace SmoothBudget.Api.Flights;

/// <param name="Lands">When it lands where your flight leaves from, local there.</param>
/// <param name="Left">It has taken off.</param>
/// <param name="LateMinutes">Past its own schedule.</param>
/// <param name="SpareMinutes">From its landing to your posted departure; below zero, it lands after.</param>
public sealed record InboundDto(string? Flight, string? From, string? Lands, bool Left, bool Landed, int? LateMinutes, int? SpareMinutes);
/// <param name="State">"yes" or "no": from the day's data or your own mark, never a guess (DECISIONS.md 465).</param>
/// <param name="Source">"yours", "data" or "guess".</param>
public sealed record RonDto(string State, string Source, string? NextFlight, string? NextOut, IReadOnlyList<string> Checklist, IReadOnlyList<string> Checked);
/// <param name="TailSource">"yours", "live" or "schedule".</param>
/// <param name="Phase">"before", "out" (left the gate), "air", "landed" (on the ground there) or "in" (at the gate).</param>
/// <param name="DelayMinutes">The expected departure past the posted one.</param>
public sealed record LegLiveDto(
    Guid Id, DateOnly Date, string Flight, string Origin, string Destination, string Departure, string Arrival, bool Deadhead,
    string? Tail, string TailSource, string? PlannedTail, string? TailFrom, string? Aircraft,
    string? ExpectedOut, string? ActualOut, string? ActualOff, string? ActualOn, string? ExpectedIn, string? ActualIn, int? DelayMinutes,
    string? Status, bool Cancelled, string Phase, InboundDto? Inbound, RonDto? Ron, DateTime DepartureUtc, DateTime ArrivalUtc,
    string Carrier, string CarrierName, bool? Wifi, int? BlockMinutes, LegTimesDto Times,
    string? Gate = null, string? Terminal = null, string? ArrivalGate = null, string? ArrivalTerminal = null, int? HoldingMinutes = null, bool Personal = false,
    string? OriginZone = null, string? DestinationZone = null, int? Miles = null, DateTime? PostedArrivalUtc = null, string? Watch = null);
/// <summary>Holding minutes for a leg (L13); null clears them.</summary>
public sealed record HoldingRequest(int? Minutes);
/// <summary>The leg's four times in UTC for the phase timers (L8), each "actual", "expected" or "posted".</summary>
public sealed record LegTimesDto(DateTime Out, string OutKind, DateTime? Off, string? OffKind, DateTime? On, string? OnKind, DateTime In, string InKind);
public sealed record ConditionsDto(string Airport, string? Weather, string? Wind, string? Clouds, string? Raw, string? Observed, string? Delay);
/// <param name="State">"on", "off" (no key), "nocode" (no airline code yet) or "capped" (this month's cap is used).</param>
public sealed record FlightDataStatusDto(string State, string Note, int UsedCents, int CapDollars);
/// <param name="Later">Your other legs from here to 3 days out.</param>
public sealed record NextFlightDto(
    LegLiveDto? Leg, IReadOnlyList<LegLiveDto> Later, AirportDto? From, AirportDto? To, AirportDto? InboundFrom, IReadOnlyList<ConditionsDto> Conditions,
    FlightDataStatusDto Data);
/// <summary>The brief version on a trip's leg rows: the plane and the times as flown.</summary>
/// <param name="Aircraft">The type flight data says is flying it (a schedule's CRJ550 kept over its CRJ700), when it's known.</param>
/// <param name="On">When it touched down, before it reached the gate (DECISIONS.md 465): the trip's progress line moves on then.</param>
/// <param name="Carrier">The airline it's sold as ("UA").</param>
public sealed record LegFlownDto(Guid Id, string? Tail, string? TailFrom, string? Out, string? In, string? Ron, string? Aircraft = null, string? On = null, string? Carrier = null);
public sealed record LiveSettingsDto(string? OperatorCode, IReadOnlyList<string> RonChecklist, int RonAfterHour, FlightDataStatusDto Data);
public sealed record LiveSettingsRequest(string? OperatorCode, IReadOnlyList<string>? RonChecklist, int? RonAfterHour);
public sealed record TailRequest(string? Tail);
public sealed record RonMarkRequest(string? Mark);
public sealed record ChecklistRequest(IReadOnlyList<string>? Checked);

/// <summary>The next-flight screen and its settings (plan 5.4, L7, DECISIONS.md 412).</summary>
public sealed partial class FlightLiveService(
    AppDbContext db, TimeProvider clock, FlightWatchService watch, AeroApiClient api, LiveFeedClient feed, FlightDataOptions options,
    FlightDataMeter meter, AirportConditionsCache cache, AviationWeatherClient noaa)
{
    private static string Hm(DateTime utc, TimeZoneInfo zone) => FlightWatchService.Local(utc, zone).ToString("HH:mm", CultureInfo.InvariantCulture);

    public async Task<FlightDataStatusDto> StatusAsync(FlightSettings? s, CancellationToken ct)
    {
        var (mils, capped) = await meter.UsedAsync(db, ct);
        var cents = (int)Math.Round(mils / 10.0);
        var month = FlightWatchService.Local(clock.GetUtcNow().UtcDateTime, TimeZoneInfo.Utc);
        var next = new DateTime(month.Year, month.Month, 1).AddMonths(1);
        return !options.IsConfigured ? new("off", "Live flight data is off. Tails and times come from your schedule.", cents, options.MonthlyCapDollars)
            : s?.OperatorCode is null ? new("nocode", "Add your airline's code in Flights settings to turn on live flight data.", cents, options.MonthlyCapDollars)
            : capped ? new("capped", $"This month's ${options.MonthlyCapDollars} of flight data is used, so it's paused until {next:MMM d}. Tails and times come from your schedule until then.", cents, options.MonthlyCapDollars)
            : new("on", "Live from the flight-data service.", cents, options.MonthlyCapDollars);
    }

    public static LegLiveDto Dto(LegWatch w, FlightSettings? s, TimeZoneInfo home, string? carrier = null)
    {
        carrier ??= w.SoldAs ?? SmoothBudget.Core.Flights.FlightCodes.CarrierOf(w.Flight);
        var from = FlightWatchService.Zone(FlightWatchService.ZoneAt(w.OriginZone, w.Origin), home);
        var to = FlightWatchService.Zone(FlightWatchService.ZoneAt(w.DestinationZone, w.Destination), home);
        var (tail, source) = FlightWatchService.Tail(w);
        var dep = FlightWatchService.DepartureUtc(w, home);
        var postedOut = w.ScheduledOutUtc ?? dep;
        var expectedOut = w.ActualOutUtc is null ? w.EstimatedOutUtc : null;
        int? delay = (w.ActualOutUtc ?? w.EstimatedOutUtc) is { } o && w.ScheduledOutUtc is not null ? (int)Math.Round((o - postedOut).TotalMinutes) : null;
        var phase = w.ActualInUtc is not null ? "in" : w.ActualOnUtc is not null ? "landed" : w.ActualOffUtc is not null ? "air" : w.ActualOutUtc is not null ? "out" : "before";

        InboundDto? inbound = null;
        if (w.InboundFaFlightId is not null && (w.InboundIdent is not null || w.InboundEstimatedInUtc is not null))
        {
            var lands = w.InboundActualInUtc ?? w.InboundEstimatedInUtc;
            inbound = new InboundDto(w.InboundIdent, w.InboundOrigin, lands is { } l ? Hm(l, from) : null, w.InboundActualOffUtc is not null,
                w.InboundActualInUtc is not null,
                lands is { } a && w.InboundScheduledInUtc is { } si ? (int)Math.Round((a - si).TotalMinutes) : null,
                lands is { } b ? (int)Math.Round((postedOut - b).TotalMinutes) : null);
        }

        RonDto? ron = null;
        var state = FlightWatchService.RonState(w, s);
        if (w.LastOfDay && state is not null)
            ron = new RonDto(state, w.RonMark is not null ? "yours" : "data", w.RonNextFlight,
                w.RonNextOutUtc is { } n ? FlightWatchService.Local(n, to).ToString("ddd HH:mm", CultureInfo.InvariantCulture) : null,
                (IReadOnlyList<string>?)s?.RonChecklist ?? FlightWatchService.DefaultChecklist, w.RonChecked);

        var aircraft = FlightWatchService.Aircraft(w);
        var arr = FlightWatchService.ArrivalUtc(w, home);
        var times = new LegTimesDto(
            w.ActualOutUtc ?? w.EstimatedOutUtc ?? dep, w.ActualOutUtc is not null ? "actual" : w.EstimatedOutUtc is not null ? "expected" : "posted",
            w.ActualOffUtc ?? w.EstimatedOffUtc, w.ActualOffUtc is not null ? "actual" : w.EstimatedOffUtc is not null ? "expected" : null,
            w.ActualOnUtc ?? w.EstimatedOnUtc, w.ActualOnUtc is not null ? "actual" : w.EstimatedOnUtc is not null ? "expected" : null,
            arr, w.ActualInUtc is not null ? "actual" : w.EstimatedInUtc is not null ? "expected" : "posted");
        return new LegLiveDto(w.Id, w.Date, w.Flight, w.Origin, w.Destination, w.Departure.ToString("HH:mm", CultureInfo.InvariantCulture),
            // A deadhead only on your schedule (DECISIONS.md 472): a flight you added, looked up or track is a normal flight.
            w.Arrival.ToString("HH:mm", CultureInfo.InvariantCulture), w.Deadhead && !w.Personal && w.Watch is null, tail, source, w.PlannedTail, w.TailFrom, aircraft,
            expectedOut is { } e ? Hm(e, from) : null, w.ActualOutUtc is { } ao ? Hm(ao, from) : null, w.ActualOffUtc is { } af ? Hm(af, from) : null,
            w.ActualOnUtc is { } an ? Hm(an, to) : null, w.ActualInUtc is null && w.EstimatedInUtc is { } ei ? Hm(ei, to) : null,
            w.ActualInUtc is { } ai ? Hm(ai, to) : null, delay, w.Status, w.Cancelled, phase, inbound, ron, dep, arr,
            carrier, SmoothBudget.Core.Flights.FlightCodes.Carriers.GetValueOrDefault(carrier, carrier),
            SmoothBudget.Core.Flights.FlightCodes.Wifi(SmoothBudget.Core.Flights.FlightCodes.AircraftName(aircraft)), w.BlockMinutes, times,
            w.GateOrigin, w.TerminalOrigin, w.GateDestination, w.TerminalDestination, w.HoldingMinutes, w.Personal,
            // Each end's time zone, for showing its times in local time there (L13): the flight data's, else the airport list's.
            w.OriginZone ?? SmoothBudget.Core.Flights.Airports.Find(w.Origin)?.Zone, w.DestinationZone ?? SmoothBudget.Core.Flights.Airports.Find(w.Destination)?.Zone,
            SmoothBudget.Core.Flights.Airports.Miles(w.Origin, w.Destination), FlightWatchService.PostedArrivalUtc(w, home), w.Watch);
    }

    /// <summary>Your next leg (or the one you're on), with what's known about it.</summary>
    public async Task<NextFlightDto> NextAsync(Guid householdId, CancellationToken ct) => await BuildAsync(householdId, null, ct);

    public async Task<NextFlightDto?> LegAsync(Guid householdId, Guid id, CancellationToken ct) =>
        await db.LegWatches.AnyAsync(w => w.Id == id && w.HouseholdId == householdId, ct) ? await BuildAsync(householdId, id, ct) : null;

    private async Task<NextFlightDto> BuildAsync(Guid householdId, Guid? id, CancellationToken ct)
    {
        var legs = await watch.SyncAsync(householdId, ct);
        var home = await watch.HomeZoneAsync(householdId, ct);
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        LegWatch? leg;
        if (id is { } want)
            leg = legs.FirstOrDefault(w => w.Id == want) ?? await db.LegWatches.SingleAsync(w => w.Id == want, ct);
        else
            leg = legs.FirstOrDefault(w => !w.Cancelled && w.ActualInUtc is null && FlightWatchService.ArrivalUtc(w, home) > now)
                  ?? legs.FirstOrDefault(w => FlightWatchService.ArrivalUtc(w, home) > now);
        var status = await StatusAsync(s, ct);
        if (leg is null) return new NextFlightDto(null, [], null, null, null, [], status);
        // A flight you looked up or track: asked again when its answer is over 5 minutes old.
        if (FlightWatchService.Looked(leg)) await watch.FreshenAsync(leg, ct);

        var carriers = await db.CarrierOverrides.AsNoTracking().Where(c => c.HouseholdId == householdId).ToDictionaryAsync(c => c.Flight, c => c.Carrier, ct);
        string Carrier(LegWatch w) => carriers.GetValueOrDefault(w.Flight) ?? w.SoldAs ?? SmoothBudget.Core.Flights.FlightCodes.CarrierOf(w.Flight);
        // Your legs after this one, by when they leave: none that's already landed.
        var after = FlightWatchService.DepartureUtc(leg, home);
        var later = FlightWatchService.Looked(leg) ? [] : legs.Where(w => w.Id != leg.Id && w.ActualInUtc is null && FlightWatchService.DepartureUtc(w, home) > after)
            .OrderBy(w => FlightWatchService.DepartureUtc(w, home)).Select(w => Dto(w, s, home, Carrier(w))).ToList();
        var conditions = new List<ConditionsDto>();
        var dep = FlightWatchService.DepartureUtc(leg, home);
        // Weather (free, from NOAA) near the flight; delays from the paid service only while it's on.
        if (leg.ActualInUtc is null && dep - now < TimeSpan.FromHours(24))
            conditions.AddRange(await ConditionsAsync([leg.Origin, leg.Destination], status.State == "on", ct));
        return new NextFlightDto(Dto(leg, s, home, Carrier(leg)), later, FlightsService.Where(leg.Origin), FlightsService.Where(leg.Destination),
            leg.InboundOrigin is { } io && leg.InboundActualInUtc is null ? FlightsService.Where(io) : null, conditions, status);
    }

    /// <summary>Each airport's weather now in plain English (NOAA, free) and, while the paid data is on, its delays (kept 30 minutes).</summary>
    private async Task<List<ConditionsDto>> ConditionsAsync(string[] airports, bool paid, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var metars = await noaa.MetarsAsync(airports, ct);
        var list = new List<ConditionsDto>();
        foreach (var airport in airports)
        {
            string? delay = null;
            if (paid)
            {
                if (cache.Items.TryGetValue("delay:" + airport, out var hit) && now - hit.At < TimeSpan.FromMinutes(30)) delay = hit.Value as string;
                else
                {
                    var delays = await api.DelaysAsync(db, airport, ct);
                    if (delays is { DelaySecs: > 0 } d)
                    {
                        var why = d.Reasons?.Select(r => r.Reason).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r));
                        delay = $"Delays about {Math.Max(1, (int)Math.Round(d.DelaySecs.Value / 60.0))} min{(why is null ? "" : $": {why}")}";
                    }
                    if (delays is not null) cache.Items["delay:" + airport] = (now, delay);
                }
            }
            var m = metars.GetValueOrDefault(airport);
            var said = m is null ? null : SmoothBudget.Core.Flights.FlightWeather.Describe(AviationWeatherClient.Report(m));
            list.Add(new ConditionsDto(airport, string.IsNullOrEmpty(said) ? null : said, null, SmoothBudget.Core.Flights.FlightWeather.Category(m?.FltCat), m?.RawOb,
                m?.ObsTime is { } o ? AviationWeatherClient.FromUnix(o).ToString("HH:mm'Z'", CultureInfo.InvariantCulture) : null, delay));
        }
        return list;
    }

    // ---------------------------------------------------------------- yours: tail, RON, checklist

    [GeneratedRegex("^[A-Z0-9]{2,10}$")]
    private static partial Regex TailShape();

    public async Task<string?> SetTailAsync(Guid householdId, Guid id, string? tail, CancellationToken ct)
    {
        var w = await db.LegWatches.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (w is null) return "not found";
        var t = FlightWatchService.Norm(tail);
        if (tail is { Length: > 0 } && (t is null || !TailShape().IsMatch(t))) return "Enter the tail as letters and numbers, like N123AB.";
        w.OverrideTail = t;
        // Another plane: what was known about the RON is for the old one, and its position is asked for by the new tail.
        (w.Ron, w.RonNextFlight, w.RonNextOutUtc, w.RonTries, w.RonCheckUtc) = (null, null, null, 0, null);
        await db.SaveChangesAsync(ct);
        return null;
    }

    public async Task<string?> SetRonAsync(Guid householdId, Guid id, string? mark, CancellationToken ct)
    {
        var w = await db.LegWatches.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (w is null) return "not found";
        if (mark is not (null or "yes" or "no")) return "Pick yes, no or neither.";
        w.RonMark = mark;
        await db.SaveChangesAsync(ct);
        return null;
    }

    public async Task<string?> SetCheckedAsync(Guid householdId, Guid id, IReadOnlyList<string>? done, CancellationToken ct)
    {
        var w = await db.LegWatches.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (w is null) return "not found";
        var list = (await db.FlightSettings.AsNoTracking().Where(x => x.HouseholdId == householdId).Select(x => x.RonChecklist).SingleOrDefaultAsync(ct))
                   ?? [.. FlightWatchService.DefaultChecklist];
        w.RonChecked = (done ?? []).Where(list.Contains).Distinct().ToList();
        await db.SaveChangesAsync(ct);
        return null;
    }

    // ---------------------------------------------------------------- where the plane is

    /// <summary>
    /// The plane's position: from the free feed by its tail, or, when the feed can't see it and it's flying, from the paid
    /// service at most every 5 minutes per leg.
    /// </summary>
    public async Task<PositionDto?> PositionAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var w = await db.LegWatches.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (w is null) return null;
        var now = clock.GetUtcNow().UtcDateTime;
        // At the gate: the path it flew, whole (DECISIONS.md 465). The tail is on its next flight by now, so it isn't looked for.
        if (w.ActualInUtc is not null && !w.Cancelled) return await FlownPathAsync(w, now, ct);
        if (FlightWatchService.Tail(w).Tail is not { } tail) return null;
        var p = await FindAsync(w, tail, ct);
        // This leg is the one flying (it left the gate and isn't in): what the feed sees is your flight, not the one before.
        var yours = w.ActualOutUtc is not null && w.ActualInUtc is null && !w.Cancelled;
        var changed = false;
        if (yours && p is not null && p.Source == "feed")
        {
            if (Airborne(p) && w.ActualOffUtc is null)
            {
                // Seen in the air before the paid service said it took off (L13): it has, about now. The service is asked
                // within the minute for the real time, which replaces this one.
                w.ActualOffUtc = p.SeenUtc < w.ActualOutUtc!.Value ? now : p.SeenUtc;
                w.NextCheckUtc = now;
                changed = true;
            }
            else if (!Airborne(p) && w.ActualOffUtc is { } off && w.ActualOnUtc is null && p.SeenUtc > off.AddMinutes(5))
            {
                w.ActualOnUtc = p.SeenUtc;
                w.NextCheckUtc = now;
                changed = true;
            }
        }
        // Your own flight in the air: kept for the map's trail and the altitude graph's live line (L13).
        if (yours && p is { OnGround: false, AltitudeFeet: { } feet } && w.ActualOffUtc is not null && w.ActualOnUtc is null
            && !await db.LegTrackPoints.AnyAsync(x => x.LegWatchId == w.Id && x.SeenUtc == p.SeenUtc, ct)
            && await db.LegTrackPoints.CountAsync(x => x.LegWatchId == w.Id, ct) < MaxTrackPoints)
        {
            db.LegTrackPoints.Add(new LegTrackPoint { Id = Guid.NewGuid(), LegWatchId = w.Id, SeenUtc = p.SeenUtc, AltitudeFeet = feet, Lat = p.Lat, Lon = p.Lon });
            changed = true;
        }
        // The path it flew while nobody looked (DECISIONS.md 455, 465): from the flight data once it's off, and again whenever the
        // trail has a gap of 5 minutes or more (at most every 10 minutes), so the map and the graph are whole from takeoff.
        if (yours && w.ActualOffUtc is not null && options.IsConfigured
            && (w.TrackLoadedUtc is null || now - w.TrackLoadedUtc.Value >= TrackAgain && now - await LastPointAsync(w, ct) >= TrackGap))
            changed |= await LoadTrackAsync(w, now, ct);
        if (changed) await db.SaveChangesAsync(ct);
        var trail = yours ? await TrailAsync(w, ct) : [];
        var phase = w.ActualOnUtc is not null ? "landed" : w.ActualOffUtc is not null ? "air" : w.ActualOutUtc is not null ? "out" : "before";
        // Nothing sees it right now: where the trail last had it, if there's a trail.
        if (p is null)
            return trail is [.., var last]
                ? new PositionDto(last.Lat, last.Lon, last.Feet, null, null, last.Utc, w.ActualOnUtc is not null, "trail", null, phase, trail)
                : null;
        return new PositionDto(p.Lat, p.Lon, p.AltitudeFeet, p.SpeedKnots, p.Track, p.SeenUtc, p.OnGround, p.Source, p.ClimbFpm, phase, trail);
    }

    /// <summary>In the air by the feed: not marked on the ground, and moving faster than a taxi.</summary>
    public static bool Airborne(PlanePosition p) => !p.OnGround && p.SpeedKnots is > 70;

    /// <summary>
    /// Holding you entered on a leg (L13): unscheduled ground time over 30 minutes with passengers on board. Only the
    /// minutes past the first 30 are paid, so that's what's asked for. Null clears it.
    /// </summary>
    public async Task<(bool Found, string? Problem)> SaveHoldingAsync(Guid householdId, Guid id, int? minutes, CancellationToken ct)
    {
        if (minutes is < 0 or > 600) return (true, "Holding is from 0 to 600 minutes.");
        var n = await db.LegWatches.Where(x => x.Id == id && x.HouseholdId == householdId)
            .ExecuteUpdateAsync(x => x.SetProperty(w => w.HoldingMinutes, minutes is > 0 ? minutes : null), ct);
        return (n > 0, null);
    }

    /// <summary>The most points kept for one flight's live line.</summary>
    public const int MaxTrackPoints = 400;

    /// <summary>At most <paramref name="room"/> of the points, evenly spread, the last always kept.</summary>
    public static List<T> Thin<T>(IReadOnlyList<T> all, int room)
    {
        if (room <= 0) return [];
        if (all.Count <= room) return [.. all];
        var step = (double)(all.Count - 1) / Math.Max(1, room - 1);
        return Enumerable.Range(0, room).Select(i => all[(int)Math.Round(i * step)]).Distinct().ToList();
    }

    /// <summary>The flight data's track is asked again at most this often while the flight flies…</summary>
    public static readonly TimeSpan TrackAgain = TimeSpan.FromMinutes(10);
    /// <summary>…and only when the newest point kept is this old.</summary>
    public static readonly TimeSpan TrackGap = TimeSpan.FromMinutes(5);

    private async Task<DateTime> LastPointAsync(LegWatch w, CancellationToken ct) =>
        await db.LegTrackPoints.Where(x => x.LegWatchId == w.Id).MaxAsync(x => (DateTime?)x.SeenUtc, ct) ?? DateTime.MinValue;

    private Task<List<TrailPointDto>> TrailAsync(LegWatch w, CancellationToken ct) =>
        db.LegTrackPoints.AsNoTracking().Where(x => x.LegWatchId == w.Id).OrderBy(x => x.SeenUtc)
            .Select(x => new TrailPointDto(x.SeenUtc, x.Lat, x.Lon, x.AltitudeFeet)).ToListAsync(ct);

    /// <summary>The flight data's track for the leg, the points not kept yet added, evenly spread into the room left. Answers whether anything changed.</summary>
    private async Task<bool> LoadTrackAsync(LegWatch w, DateTime now, CancellationToken ct)
    {
        if (w.FaFlightId is not { } fa) return false;
        w.TrackLoadedUtc = now;
        if (await api.TrackAsync(db, fa, ct) is not { Count: > 0 } flown) return true;
        var have = (await db.LegTrackPoints.Where(x => x.LegWatchId == w.Id).Select(x => x.SeenUtc).ToListAsync(ct)).ToHashSet();
        var missing = flown.Where(t => t.Timestamp is not null && t.Altitude is > 0 && !have.Contains(DateTime.SpecifyKind(t.Timestamp.Value, DateTimeKind.Utc))).ToList();
        foreach (var t in Thin(missing, Math.Max(0, MaxTrackPoints - have.Count)))
            db.LegTrackPoints.Add(new LegTrackPoint { Id = Guid.NewGuid(), LegWatchId = w.Id, SeenUtc = DateTime.SpecifyKind(t.Timestamp!.Value, DateTimeKind.Utc),
                AltitudeFeet = t.Altitude!.Value * 100, Lat = t.Latitude, Lon = t.Longitude });
        return true;
    }

    /// <summary>
    /// A flight at the gate (DECISIONS.md 465): the whole path it flew, the flight data's track asked once more after it
    /// arrived to fill in what was missed. The plane sits at the end of it, on the ground.
    /// </summary>
    private async Task<PositionDto?> FlownPathAsync(LegWatch w, DateTime now, CancellationToken ct)
    {
        if (options.IsConfigured && w.ActualOffUtc is not null && (w.TrackLoadedUtc is null || w.TrackLoadedUtc < w.ActualInUtc))
        {
            await LoadTrackAsync(w, now, ct);
            await db.SaveChangesAsync(ct);
        }
        var trail = await TrailAsync(w, ct);
        if (trail is not [.., var last]) return null;
        var at = SmoothBudget.Core.Flights.Airports.Find(w.Destination) is { } a ? (a.Lat, a.Lon) : (last.Lat, last.Lon);
        return new PositionDto(at.Item1, at.Item2, 0, null, null, w.ActualInUtc ?? last.Utc, true, "trail", null, "in", trail);
    }

    private async Task<PlanePosition?> FindAsync(LegWatch w, string tail, CancellationToken ct)
    {
        if (await feed.ByTailAsync(tail, ct) is { } seen) return seen;
        var flying = w.ActualOutUtc is not null && w.ActualOnUtc is null && w.ActualInUtc is null ? w.FaFlightId
            : w.InboundActualOffUtc is not null && w.InboundActualInUtc is null ? w.InboundFaFlightId : null;
        if (flying is null || !options.IsConfigured) return null;
        var now = clock.GetUtcNow().UtcDateTime;
        var key = "pos:" + flying;
        if (cache.Items.TryGetValue(key, out var hit) && now - hit.At < TimeSpan.FromMinutes(5)) return hit.Value as PlanePosition;
        var p = await api.PositionAsync(db, flying, ct);
        PlanePosition? where = p is null ? null
            : new PlanePosition(p.Latitude, p.Longitude, p.Altitude is { } a ? a * 100 : null, p.Groundspeed, p.Heading,
                p.Timestamp is { } t ? DateTime.SpecifyKind(t.ToUniversalTime(), DateTimeKind.Utc) : now, false, "service");
        cache.Items[key] = (now, where);
        return where;
    }

    // ---------------------------------------------------------------- settings

    public async Task<LiveSettingsDto> SettingsAsync(Guid householdId, CancellationToken ct)
    {
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        return new LiveSettingsDto(s?.OperatorCode, (IReadOnlyList<string>?)s?.RonChecklist ?? FlightWatchService.DefaultChecklist, s?.RonAfterHour ?? 20, await StatusAsync(s, ct));
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CodeShape();

    public async Task<string?> SaveSettingsAsync(Guid householdId, LiveSettingsRequest req, CancellationToken ct)
    {
        var code = req.OperatorCode?.Trim().ToUpperInvariant();
        if (code is { Length: > 0 } && !CodeShape().IsMatch(code)) return "The airline code is three letters (its ICAO code).";
        if (req.RonAfterHour is < 0 or > 23) return "Pick an hour from 0 to 23.";
        var items = req.RonChecklist?.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (items is { Count: > 20 } || items?.Any(x => x.Length > 60) == true) return "Keep the checklist to 20 items of up to 60 characters.";
        var s = await db.FlightSettings.SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        if (s is null) db.FlightSettings.Add(s = new FlightSettings { HouseholdId = householdId });
        var turnedOn = s.OperatorCode is null && code is { Length: > 0 };
        s.OperatorCode = code is { Length: > 0 } ? code : null;
        if (items is not null) s.RonChecklist = items.SequenceEqual(FlightWatchService.DefaultChecklist) ? null : items;
        if (req.RonAfterHour is { } h) s.RonAfterHour = h;
        s.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        // Just turned on: every leg is due now.
        if (turnedOn)
            await db.LegWatches.Where(w => w.HouseholdId == householdId && w.ActualInUtc == null)
                .ExecuteUpdateAsync(x => x.SetProperty(w => w.NextCheckUtc, clock.GetUtcNow().UtcDateTime), ct);
        return null;
    }
}
