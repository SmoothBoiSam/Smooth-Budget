using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Notifications;
using SmoothBudget.Core.Flights;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Api.Flights;

/// <summary>
/// Follows your next few days of legs with live flight data (plan 5.4, L7, DECISIONS.md 412). The legs come from your
/// schedule; each is checked on a cadence that tightens toward departure, and only while it matters: once a day until 12
/// hours before report, hourly until 3 hours before departure, then every 15 minutes and every 5 in the last hour. A leg
/// whose plane you bring in yourself (your leg before it, same plane) is only checked every 30 minutes then, since the
/// plane is with you. A tail change and a plane running 15 minutes or more later than before send a push.
/// </summary>
public sealed class FlightWatchService(
    AppDbContext db, TimeProvider clock, FlightsService flights, AeroApiClient api, FlightDataOptions options, NotificationService notes, FlightDataMeter meter,
    AircraftRegistryClient registry)
{
    public const int DaysAhead = 3;
    /// <summary>How far ahead the service lists scheduled flights; a leg further out waits.</summary>
    public static readonly TimeSpan Visible = TimeSpan.FromHours(47);
    public static readonly TimeSpan LateStep = TimeSpan.FromMinutes(15);
    public static readonly string[] DefaultChecklist = ["Dump the ice", "Lock the liquor", "Lock the BOB"];

    public static string? Norm(string? tail) =>
        tail is null ? null : new string(tail.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant() is { Length: >= 2 } t ? t : null;

    public static TimeZoneInfo Zone(string? id, TimeZoneInfo fallback) => id is null ? fallback : ScheduleCsvParser.FindZone(id) ?? fallback;

    public static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    public static DateTime Local(DateTime utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

    public static DateTime? U(DateTime? d) => d is { } x ? DateTime.SpecifyKind(x.Kind == DateTimeKind.Local ? x.ToUniversalTime() : x, DateTimeKind.Utc) : null;

    /// <summary>The plane for this leg: yours until it leaves, then the service's, then the schedule's.</summary>
    public static (string? Tail, string Source) Tail(LegWatch w) =>
        w.OverrideTail is { } mine && w.ActualOutUtc is null ? (mine, "yours")
        : w.LiveTail is { } live ? (live, "live")
        : w.OverrideTail is { } kept ? (kept, "yours")
        : (w.PlannedTail, "schedule");

    /// <summary>
    /// The leg's type (L13, DECISIONS.md 437): the plane's, from the FAA registry by its tail; else flight data's, unless it
    /// says CRJ700 (it can't tell a CRJ550 from one); else your choice for the trip or the CSV's; else not known yet.
    /// </summary>
    public static string? Aircraft(LegWatch w) => FlightCodes.AircraftName(w.TailType) ?? FlightCodes.LegAircraft(w.AircraftType, w.ScheduleAircraft);

    /// <summary>How many new tails one run looks up in the registry, and how long a failed lookup waits.</summary>
    public const int RegistryLookupsPerRun = 5;
    public static readonly TimeSpan RegistryRetry = TimeSpan.FromDays(1);

    /// <summary>
    /// Looks up the planes on your legs that the app doesn't know yet in the FAA registry (L13), a few a run, and gives each
    /// leg its plane's type.
    /// </summary>
    public async Task PlaneTypesAsync(Guid householdId, List<LegWatch> legs, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var known = await db.TailAircraft.Where(x => x.HouseholdId == householdId).ToListAsync(ct);
        var wanted = legs.Select(w => Tail(w).Tail).OfType<string>().Where(AircraftRegistryClient.IsUs).Distinct()
            .Where(t => known.FirstOrDefault(x => x.Tail == t) is not { } k || (k.Model is null && now - k.UpdatedUtc >= RegistryRetry))
            .Take(RegistryLookupsPerRun).ToList();
        foreach (var tail in wanted)
        {
            string? model;
            try { model = await registry.ModelAsync(tail, ct); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { model = null; }
            var row = known.FirstOrDefault(x => x.Tail == tail);
            if (row is null)
            {
                row = new TailAircraft { Id = Guid.NewGuid(), HouseholdId = householdId, Tail = tail };
                db.TailAircraft.Add(row);
                known.Add(row);
            }
            (row.Model, row.Type, row.UpdatedUtc) = (model, AircraftRegistryClient.TypeOf(model), now);
        }
        foreach (var w in legs) w.TailType = Tail(w).Tail is { } t ? known.FirstOrDefault(x => x.Tail == t)?.Type : null;
        await db.SaveChangesAsync(ct);
    }

    public static DateTime DepartureUtc(LegWatch w, TimeZoneInfo home) =>
        w.ScheduledOutUtc ?? ToUtc(w.Date.ToDateTime(w.Departure), Zone(ZoneAt(w.OriginZone, w.Origin), home));

    /// <summary>An airport's time zone: the flight data's, else the app's airport list's.</summary>
    public static string? ZoneAt(string? known, string code) => known ?? Airports.Find(code)?.Zone;

    public static DateTime ArrivalUtc(LegWatch w, TimeZoneInfo home) => w.ActualInUtc ?? w.EstimatedInUtc ?? PostedArrivalUtc(w, home);

    /// <summary>The scheduled arrival (L13): the flight data's, else the schedule's.</summary>
    public static DateTime PostedArrivalUtc(LegWatch w, TimeZoneInfo home)
    {
        if (w.ScheduledInUtc is { } known) return known;
        // Without the data's time zone there, the schedule's block time from departure is the surer answer (L8).
        if (ZoneAt(w.DestinationZone, w.Destination) is null && w.BlockMinutes is > 0 and var block) return DepartureUtc(w, home).AddMinutes(block);
        var arrive = w.Date.ToDateTime(w.Arrival);
        var utc = ToUtc(arrive, Zone(ZoneAt(w.DestinationZone, w.Destination), home));
        // Past midnight: the arrival is the next day.
        return utc < DepartureUtc(w, home) ? ToUtc(arrive.AddDays(1), Zone(ZoneAt(w.DestinationZone, w.Destination), home)) : utc;
    }

    public async Task<TimeZoneInfo> HomeZoneAsync(Guid householdId, CancellationToken ct) =>
        Zone(await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct), TimeZoneInfo.Utc);

    // ---------------------------------------------------------------- the legs, from the schedule

    // Two requests at once (the Now section and the flight it shows) could make the same leg's row twice: one at a time per
    // household (DECISIONS.md 465).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> SyncGates = new();

    /// <summary>Makes a row for each flown leg from yesterday to 3 days out, and drops ones the schedule no longer has (unless flown).</summary>
    public async Task<List<LegWatch>> SyncAsync(Guid householdId, CancellationToken ct)
    {
        var gate = SyncGates.GetOrAdd(householdId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            return await SyncOnceAsync(householdId, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<List<LegWatch>> SyncOnceAsync(Guid householdId, CancellationToken ct)
    {
        var home = await HomeZoneAsync(householdId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(Local(now, home));
        DateOnly from = today.AddDays(-1), to = today.AddDays(DaysAhead);
        var wanted = new List<LegWatch>();
        foreach (var t in (await flights.TripsAsync(householdId, ct)).Where(t => !t.Dropped && t.LastDay >= from && t.FirstDay <= to))
        {
            var baseAirport = t.Pairing.Days.SelectMany(d => d.Legs).FirstOrDefault()?.Origin.ToUpperInvariant();
            foreach (var d in t.Pairing.Days.Where(d => d.Date >= from && d.Date <= to))
            {
                var legs = d.Legs.Where(l => l.Flight.Length > 0 && l.Flight.All(char.IsAsciiDigit) && l.Origin != l.Destination).ToList();
                var report = FlightsService.WindowUtc(d, home).Report;
                for (var i = 0; i < legs.Count; i++)
                {
                    var l = legs[i];
                    wanted.Add(new LegWatch
                    {
                        HouseholdId = householdId, Date = d.Date, Seq = l.Seq, Flight = l.Flight, Origin = l.Origin.ToUpperInvariant(),
                        Destination = l.Destination.ToUpperInvariant(), Departure = l.Departure, Arrival = l.Arrival, Deadhead = l.Deadhead,
                        LastOfDay = i == legs.Count - 1, EndsAtBase = l.Destination.Equals(baseAirport, StringComparison.OrdinalIgnoreCase),
                        ReportUtc = report, PlannedTail = Norm(l.Tail), ScheduleAircraft = l.OwnType && l.Aircraft?.Trim() is { Length: > 0 and <= 12 } ac ? ac : null,
                        BlockMinutes = l.BlockMinutes > 0 ? l.BlockMinutes : null,
                    });
                }
            }
        }
        // Personal flights (L13): each one as a passenger leg.
        var personal = await db.PersonalFlights.AsNoTracking().Where(f => f.HouseholdId == householdId && f.Date >= from && f.Date <= to).ToListAsync(ct);
        foreach (var f in personal)
            wanted.Add(new LegWatch
            {
                HouseholdId = householdId, Date = f.Date, Seq = 100, Flight = f.Ident, Ident = f.Ident, Personal = true, Origin = f.Origin, Destination = f.Destination,
                Departure = f.Departure, Arrival = f.Arrival, Deadhead = true, LastOfDay = false, EndsAtBase = false,
                ReportUtc = FlightsService.At(f.Date, f.Departure, f.Origin, home).AddHours(-1),
            });
        var have = await db.LegWatches.Where(w => w.HouseholdId == householdId && w.Date >= from && w.Date <= to).ToListAsync(ct);
        foreach (var w in wanted)
        {
            if (have.FirstOrDefault(e => e.Date == w.Date && e.Flight == w.Flight && e.Origin == w.Origin) is { } e)
            {
                (e.Seq, e.Destination, e.Departure, e.Arrival, e.Deadhead, e.LastOfDay, e.EndsAtBase, e.ReportUtc, e.PlannedTail) =
                    (w.Seq, w.Destination, w.Departure, w.Arrival, w.Deadhead, w.LastOfDay, w.EndsAtBase, w.ReportUtc, w.PlannedTail);
                (e.ScheduleAircraft, e.BlockMinutes, e.Personal, e.Ident) = (w.ScheduleAircraft, w.BlockMinutes, w.Personal, w.Ident);
                continue;
            }
            w.Id = Guid.NewGuid();
            w.NextCheckUtc = now;
            db.LegWatches.Add(w);
            have.Add(w);
        }
        // A personal flight you deleted goes even once it's flown.
        foreach (var gone in have.Where(e => !Looked(e) && (e.ActualOutUtc is null || e.Personal) && !wanted.Any(w => w.Date == e.Date && w.Flight == e.Flight && w.Origin == e.Origin)).ToList())
        {
            db.LegWatches.Remove(gone);
            have.Remove(gone);
        }
        // Each leg's plane, as the FAA registry has it (L13): a tail's type is looked up by the background run.
        var tails = await db.TailAircraft.AsNoTracking().Where(x => x.HouseholdId == householdId).ToListAsync(ct);
        foreach (var e in have) e.TailType = Tail(e).Tail is { } tail ? tails.FirstOrDefault(x => x.Tail == tail)?.Type : null;
        // Flights you looked up go after a day; ones you track, a day after they land (or three days after their date).
        db.LegWatches.RemoveRange(await db.LegWatches.Where(w => w.HouseholdId == householdId
                && (w.Watch == "search" && (w.SearchedUtc == null || w.SearchedUtc < now.AddDays(-1))
                    || w.Watch == "track" && (w.ActualInUtc < now.AddDays(-1) || w.Cancelled && w.Date < today || w.Date < today.AddDays(-3))))
            .ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        return have.Where(w => !Looked(w)).OrderBy(w => w.Date).ThenBy(w => w.Seq).ToList();
    }

    // ---------------------------------------------------------------- checking

    /// <summary>Checks every leg that's due. Answers how many were checked.</summary>
    public async Task<int> RunAsync(Guid householdId, CancellationToken ct)
    {
        if (!options.IsConfigured) return 0;
        var settings = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(s => s.HouseholdId == householdId, ct);
        if (settings?.OperatorCode is not { Length: > 0 } op) return 0;
        var home = await HomeZoneAsync(householdId, ct);
        var legs = await SyncAsync(householdId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var checkedCount = 0;
        // Flights you track are checked like yours (a flight you only looked up is checked when you open it).
        var tracked = await db.LegWatches.Where(w => w.HouseholdId == householdId && w.Watch == "track" && w.NextCheckUtc <= now).ToListAsync(ct);
        foreach (var w in legs.Where(w => w.NextCheckUtc is { } due && due <= now).Concat(tracked).ToList())
        {
            await CheckAsync(w, legs, op, home, now, ct);
            checkedCount++;
            await db.SaveChangesAsync(ct);
        }
        foreach (var w in legs.Where(w => RonDue(w, home, now)).ToList())
        {
            await RonAsync(w, home, now, ct);
            await db.SaveChangesAsync(ct);
        }
        foreach (var w in legs.Where(w => RonReminderDue(w, settings, home, now)).ToList())
        {
            w.RonRemindedUtc = now;
            await RonReminderAsync(w, settings, ct);
            await db.SaveChangesAsync(ct);
        }
        await PlaneTypesAsync(householdId, legs, ct);
        return checkedCount;
    }

    /// <summary>
    /// About top of descent: the expected landing (or the arrival less taxi in) less the descent from the cruise altitude
    /// (filed, else estimated by distance) at a regional jet's usual rate (DECISIONS.md 471).
    /// </summary>
    public static DateTime TopOfDescent(LegWatch w, FlightSettings? s, TimeZoneInfo home)
    {
        var cruise = w.FiledFeet is > 1000 and < 50_000 ? w.FiledFeet.Value
            : Airports.Find(w.Origin) is { } a && Airports.Find(w.Destination) is { } b ? RideProfile.EstimatedCruise(FlightWeather.Nm(new(a.Lat, a.Lon), new(b.Lat, b.Lon))) : 24_000;
        var landing = w.ActualOnUtc ?? w.EstimatedOnUtc ?? ArrivalUtc(w, home).AddMinutes(-(s?.TaxiInMinutes ?? 8));
        return landing.AddMinutes(-PhaseTiming.Minutes(cruise, PhaseTiming.Rates(Turbulence.Medium).Descent));
    }

    /// <summary>The plane stays the night, by your mark or the day's data (L8); nothing is guessed before then (DECISIONS.md 465).</summary>
    public static string? RonState(LegWatch w, FlightSettings? s) => w.RonMark ?? w.Ron;

    /// <summary>Once, from about top of descent until it lands, on a day's last leg where the plane stays (DECISIONS.md 414).</summary>
    public static bool RonReminderDue(LegWatch w, FlightSettings? s, TimeZoneInfo home, DateTime now) =>
        w.LastOfDay && !w.Cancelled && !w.Deadhead && w.RonRemindedUtc is null && w.ActualOnUtc is null && w.ActualInUtc is null
        && RonState(w, s) == "yes" && (w.ActualOutUtc is not null || now >= DepartureUtc(w, home).AddMinutes(10))
        && now >= TopOfDescent(w, s, home) && now <= ArrivalUtc(w, home).AddMinutes(30);

    private Task RonReminderAsync(LegWatch w, FlightSettings? s, CancellationToken ct)
    {
        var list = (IReadOnlyList<string>?)s?.RonChecklist ?? DefaultChecklist;
        return notes.SendEventAsync(w.HouseholdId, "ron", $"ron:{w.Id}", new PushMessage("RON prep",
            $"Top of descent into {w.Destination}: the plane stays the night.{(list.Count > 0 ? " " + string.Join(", ", list) + "." : "")}",
            $"#/flights/leg/{w.Id}", "ron"), ct);
    }

    /// <summary>Whether your previous leg brings this leg's plane: then there's nothing to watch coming in.</summary>
    public static bool YouBringThePlane(LegWatch w, IReadOnlyList<LegWatch> legs)
    {
        var prev = legs.Where(x => x.Date == w.Date && x.Seq < w.Seq).MaxBy(x => x.Seq);
        if (prev is null || prev.Destination != w.Origin) return false;
        if (prev.FaFlightId is not null && prev.FaFlightId == w.InboundFaFlightId) return true;
        return Tail(prev).Tail is { } a && a == Tail(w).Tail;
    }

    /// <summary>When to check a leg next (DECISIONS.md 412), or null when there's nothing left to learn.</summary>
    public static DateTime? NextCheck(LegWatch w, DateTime now, DateTime dep, bool bringPlane)
    {
        if (w.Cancelled || w.ActualInUtc is not null) return null;
        if (w.ActualOutUtc is not null)
        {
            // Left the gate: every 15 minutes until it takes off (the free feed brings that sooner when it sees it), then
            // once after it's due in, for the times as flown.
            var due = (w.EstimatedInUtc ?? w.ScheduledInUtc ?? dep.AddHours(3)).AddMinutes(10);
            if (now > due.AddHours(6)) return null;
            if (w.ActualOffUtc is null && now < w.ActualOutUtc.Value.AddHours(2)) return Min(now.AddMinutes(15), due);
            // In the air: every 20 minutes, so the arrival estimate follows the flight (DECISIONS.md 455).
            if (w.ActualOnUtc is null && now < due) return Min(now.AddMinutes(20), due);
            return due > now ? due : now.AddMinutes(30);
        }
        var until = dep - now;
        if (until < TimeSpan.FromHours(-3)) return null;
        if (until < TimeSpan.Zero) return now.AddMinutes(10);
        if (until > Visible) return dep - Visible;
        var watchFrom = w.ReportUtc.AddHours(-12);
        if (now < watchFrom) return Min(now.AddHours(24), watchFrom);
        if (until > TimeSpan.FromHours(3)) return Min(now.AddHours(1), dep.AddHours(-3));
        if (bringPlane) return now.AddMinutes(30);
        if (until > TimeSpan.FromHours(1)) return Min(now.AddMinutes(15), dep.AddHours(-1));
        return now.AddMinutes(5);
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    /// <summary>A flight you looked up or track, checked now when its last check is over 5 minutes old (while it can still change).</summary>
    public async Task FreshenAsync(LegWatch w, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (!options.IsConfigured || w.CheckedUtc > now.AddMinutes(-5) || w.ActualInUtc < now.AddHours(-1)) return;
        var op = await db.FlightSettings.AsNoTracking().Where(s => s.HouseholdId == w.HouseholdId).Select(s => s.OperatorCode).SingleOrDefaultAsync(ct) ?? "";
        await CheckAsync(w, [], op, await HomeZoneAsync(w.HouseholdId, ct), now, ct);
        await db.SaveChangesAsync(ct);
    }

    private async Task CheckAsync(LegWatch w, List<LegWatch> legs, string op, TimeZoneInfo home, DateTime now, CancellationToken ct)
    {
        var dep = DepartureUtc(w, home);
        w.CheckedUtc = now;
        if (dep - now > Visible)
        {
            w.NextCheckUtc = NextCheck(w, now, dep, false);
            return;
        }
        // A personal flight (L13) waits while the month's flight data is 80% used: your own flights come first.
        if ((w.Personal || w.Watch is not null) && await meter.UsedAsync(db, ct) is var (mils, capped) && (capped || mils >= options.CapMils * 8 / 10))
        {
            w.NextCheckUtc = now.AddHours(1);
            return;
        }
        var list = await api.FlightsAsync(db, w.Ident ?? op + w.Flight, "designator", dep.AddHours(-14), Min(dep.AddHours(14), now + Visible), ct);
        if (list is not null && Match(w, list, home) is { } f) await ApplyAsync(w, f, home, now, ct);
        dep = DepartureUtc(w, home);
        var bring = YouBringThePlane(w, legs);
        if (!bring && w.ActualOutUtc is null && w.InboundFaFlightId is { } inbound && w.InboundActualInUtc is null && dep - now <= TimeSpan.FromHours(3))
            if (await api.FlightsAsync(db, inbound, "fa_flight_id", null, null, ct) is { Count: > 0 } coming)
                await InboundAsync(w, coming[0], home, ct);
        w.NextCheckUtc = NextCheck(w, now, dep, bring);
    }

    /// <summary>This leg among the service's flights: same airports, nearest scheduled departure within 6 hours.</summary>
    public static FaFlight? Match(LegWatch w, IEnumerable<FaFlight> list, TimeZoneInfo home)
    {
        var planned = w.Date.ToDateTime(w.Departure);
        return list.Where(f => f.Origin?.Is(w.Origin) == true && f.Destination?.Is(w.Destination) == true && f.ScheduledOut is not null)
            .Select(f => (f, Off: Math.Abs((Local(U(f.ScheduledOut)!.Value, Zone(f.Origin!.Timezone, home)) - planned).TotalMinutes)))
            .Where(x => x.Off <= 360).OrderBy(x => x.Off).Select(x => x.f).FirstOrDefault();
    }

    public async Task ApplyAsync(LegWatch w, FaFlight f, TimeZoneInfo home, DateTime now, CancellationToken ct)
    {
        var tail = Norm(f.Registration);
        var before = w.LiveTail ?? w.PlannedTail;
        if (tail is not null && before is not null && tail != before && w.ActualOutUtc is null && f.ActualOut is null)
        {
            w.TailFrom = before;
            w.TailChangedUtc = now;
            // A new plane: what was known about the old one's day no longer holds.
            (w.Ron, w.RonNextFlight, w.RonNextOutUtc, w.RonTries, w.RonCheckUtc) = (null, null, null, 0, null);
            w.InboundAlertedInUtc = null;
            if (!Looked(w)) await TailPushAsync(w, tail, before, home, ct);
        }
        if (tail is not null) w.LiveTail = tail;
        if (f.InboundFaFlightId != w.InboundFaFlightId)
            (w.InboundFaFlightId, w.InboundIdent, w.InboundOrigin, w.InboundScheduledInUtc, w.InboundEstimatedInUtc, w.InboundActualOffUtc, w.InboundActualInUtc) =
                (f.InboundFaFlightId, null, null, null, null, null, null);
        w.AircraftType = f.AircraftType ?? w.AircraftType;
        w.FaFlightId = f.FaFlightId;
        w.Status = f.Status;
        w.Cancelled = f.Cancelled;
        w.OriginZone = f.Origin?.Timezone ?? w.OriginZone;
        w.DestinationZone = f.Destination?.Timezone ?? w.DestinationZone;
        // Takeoff and landing the free feed saw (L13) stand until the service has its own.
        (w.ScheduledOutUtc, w.EstimatedOutUtc, w.ActualOutUtc, w.ActualOffUtc, w.ActualOnUtc, w.ScheduledInUtc, w.EstimatedInUtc, w.ActualInUtc) =
            (U(f.ScheduledOut), U(f.EstimatedOut), U(f.ActualOut), U(f.ActualOff) ?? (f.ActualOut is null ? null : w.ActualOffUtc),
             U(f.ActualOn) ?? (f.ActualOut is null ? null : w.ActualOnUtc), U(f.ScheduledIn), U(f.EstimatedIn), U(f.ActualIn));
        (w.EstimatedOffUtc, w.EstimatedOnUtc) = (U(f.EstimatedOff), U(f.EstimatedOn));
        // Gates (L13): kept as last known, since a later answer can leave one out.
        static string? G(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > 12 ? s.Trim()[..12] : s.Trim();
        (w.GateOrigin, w.TerminalOrigin) = (G(f.GateOrigin) ?? w.GateOrigin, G(f.TerminalOrigin) ?? w.TerminalOrigin);
        (w.GateDestination, w.TerminalDestination) = (G(f.GateDestination) ?? w.GateDestination, G(f.TerminalDestination) ?? w.TerminalDestination);
        // The filed cruise altitude, in hundreds of feet (L13).
        if (f.FiledAltitude is > 10 and < 500) w.FiledFeet = f.FiledAltitude.Value * 100;
        if (FlightCodes.SoldAs(f.CodesharesIata, w.Flight) is { } sold) w.SoldAs = sold;
    }

    private async Task InboundAsync(LegWatch w, FaFlight f, TimeZoneInfo home, CancellationToken ct)
    {
        w.InboundIdent = f.IdentIata ?? f.Ident;
        w.InboundOrigin = f.Origin?.Short;
        w.InboundScheduledInUtc = U(f.ScheduledIn);
        w.InboundEstimatedInUtc = U(f.EstimatedIn) ?? U(f.ScheduledIn);
        w.InboundActualOffUtc = U(f.ActualOff);
        w.InboundActualInUtc = U(f.ActualIn);
        if (w.InboundActualInUtc is not null || w.InboundEstimatedInUtc is not { } est || Looked(w)) return;
        var baseline = w.InboundAlertedInUtc ?? w.InboundScheduledInUtc;
        if (baseline is not { } was) return;
        if (est - was >= LateStep)
        {
            w.InboundAlertedInUtc = est;
            var zone = Zone(ZoneAt(w.OriginZone, w.Origin), home);
            var minutes = (int)Math.Round((est - was).TotalMinutes);
            await notes.SendEventAsync(w.HouseholdId, "planelate", $"planelate:{w.Id}:{est:yyyyMMddHHmm}", new PushMessage("Your plane is running late",
                $"{When(w, home)} {w.Departure:HH:mm} to {w.Destination}: its plane{(Tail(w).Tail is { } t ? $" ({t}{(w.InboundOrigin is { } o ? $" from {o}" : "")})" : "")} now lands at {Local(est, zone):HH:mm}, {minutes} minutes later than before.",
                $"#/flights/leg/{w.Id}", "planelate"), ct);
        }
        // Earlier than before: later slips count from here.
        else if (est < was) w.InboundAlertedInUtc = est;
    }

    /// <summary>A flight you looked up or track, not one you're on: no pushes for it.</summary>
    public static bool Looked(LegWatch w) => w.Watch is "search" or "track";

    private Task TailPushAsync(LegWatch w, string tail, string was, TimeZoneInfo home, CancellationToken ct) =>
        notes.SendEventAsync(w.HouseholdId, "tail", $"tail:{w.Id}:{tail}", new PushMessage("Tail changed",
            $"{When(w, home)} {w.Departure:HH:mm} to {w.Destination} is now {tail} (was {was}).", $"#/flights/leg/{w.Id}", "tail"), ct);

    /// <summary>"Today's", "Tomorrow's" or the weekday's.</summary>
    private string When(LegWatch w, TimeZoneInfo home)
    {
        var today = DateOnly.FromDateTime(Local(clock.GetUtcNow().UtcDateTime, home));
        return w.Date == today ? "Today's" : w.Date == today.AddDays(1) ? "Tomorrow's"
            : w.Date.ToString("dddd", CultureInfo.InvariantCulture) + "'s";
    }

    // ---------------------------------------------------------------- RON

    private static bool RonDue(LegWatch w, TimeZoneInfo home, DateTime now) =>
        w.LastOfDay && !w.Cancelled && w.Ron is null && w.RonTries < 3 && Tail(w).Tail is not null
        && (w.RonCheckUtc is null || now >= w.RonCheckUtc) && now >= DepartureUtc(w, home).AddHours(-3)
        && now <= ArrivalUtc(w, home).AddHours(3);

    /// <summary>
    /// Does the plane stay the night (DECISIONS.md 412, 465)? From its next flight out of where you land: leaving on a later
    /// day there than the duty day itself, after 4 hours or more on the ground, is a yes. The duty day, not the landing, so a
    /// late flight landing after midnight still counts as that day's. Asked up to 3 times, 2 hours apart, near the end of the day.
    /// </summary>
    private async Task RonAsync(LegWatch w, TimeZoneInfo home, DateTime now, CancellationToken ct)
    {
        w.RonTries++;
        w.RonCheckUtc = now.AddHours(2);
        var arrive = ArrivalUtc(w, home);
        var list = await api.FlightsAsync(db, Tail(w).Tail!, "registration", arrive, Min(arrive.AddHours(30), now + Visible), ct);
        var next = list?.Where(f => U(f.ScheduledOut) > arrive.AddMinutes(10) && f.FaFlightId != w.FaFlightId && f.Origin?.Is(w.Destination) == true)
            .MinBy(f => f.ScheduledOut);
        if (next is null) return;
        var zone = Zone(ZoneAt(w.DestinationZone, w.Destination), home);
        var outUtc = U(next.ScheduledOut)!.Value;
        var nextDay = DateOnly.FromDateTime(Local(outUtc, zone)) > w.Date;
        w.Ron = nextDay && outUtc - arrive >= TimeSpan.FromHours(4) ? "yes" : "no";
        w.RonNextFlight = next.IdentIata ?? next.Ident;
        w.RonNextOutUtc = outUtc;
    }

}

/// <summary>Checks every household's legs each minute, while flight data is set up (DECISIONS.md 412).</summary>
public sealed class FlightWatchBackground(IServiceScopeFactory scopes, FlightDataOptions options, ILogger<FlightWatchBackground> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.IsConfigured || !options.RunInBackground)
        {
            log.LogInformation("Live flight data is off: set AEROAPI_KEY to turn it on.");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            List<Guid> households;
            using (var scope = scopes.CreateScope())
                households = await scope.ServiceProvider.GetRequiredService<AppDbContext>().FlightSettings
                    .Where(s => s.OperatorCode != null).Select(s => s.HouseholdId).ToListAsync(stoppingToken);
            foreach (var id in households)
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<FlightWatchService>().RunAsync(id, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogError("Flight data check for a household failed: {Error}", ex.GetType().Name);
                }
            }
        }
    }
}
