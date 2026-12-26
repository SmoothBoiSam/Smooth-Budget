using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Notifications;
using SmoothBudget.Api.Payday;
using SmoothBudget.Core.Commute;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Api.Flights;

/// <summary>
/// Where the commute planner's train times come from (plan D10, DECISIONS.md 416): RTD's free GTFS schedule and its GTFS
/// Realtime trip updates, read from the server with a generic app name. Nothing about you is sent.
/// </summary>
public sealed class TransitOptions
{
    public string Agency { get; set; } = "RTD";
    public Uri ScheduleUrl { get; set; } = new("https://www.rtd-denver.com/files/gtfs/google_transit.zip");
    public Uri TripUpdatesUrl { get; set; } = new("https://www.rtd-denver.com/files/gtfs-rt/TripUpdate.pb");
    /// <summary>Part of the airport station's name in the schedule.</summary>
    public string AirportStation { get; set; } = "Denver Airport";
    /// <summary>The airport the trains serve: a trip from here needs the commute, and one back here the trip home.</summary>
    public string Airport { get; set; } = "DEN";
    /// <summary>How often to ask the agency for a newer schedule.</summary>
    public TimeSpan RefreshEvery { get; set; } = TimeSpan.FromHours(24);
    /// <summary>How long a read of the live feed is kept (it's accurate to about two minutes).</summary>
    public TimeSpan LiveFor { get; set; } = TimeSpan.FromSeconds(30);
    public bool RunInBackground { get; set; } = true;
}

/// <summary>The agency's schedule (downloaded to a temporary file: it's large) and its live feed.</summary>
public sealed class TransitClient(HttpClient http, TransitOptions options)
{
    /// <summary>The schedule, unless it hasn't changed since the copy with this ETag or date (then NotModified and no file).</summary>
    public async Task<(HttpStatusCode Status, string? ETag, string? LastModified, string? File)> ScheduleAsync(string? etag, string? lastModified, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, options.ScheduleUrl);
        if (etag is { Length: > 0 } && System.Net.Http.Headers.EntityTagHeaderValue.TryParse(etag, out var tag)) req.Headers.IfNoneMatch.Add(tag);
        if (lastModified is { Length: > 0 } && DateTimeOffset.TryParse(lastModified, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var since))
            req.Headers.IfModifiedSince = since;
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (res.StatusCode == HttpStatusCode.NotModified) return (res.StatusCode, etag, lastModified, null);
        res.EnsureSuccessStatusCode();
        var file = Path.GetTempFileName();
        await using (var to = File.Create(file))
            await res.Content.CopyToAsync(to, ct);
        return (res.StatusCode, res.Headers.ETag?.ToString(), res.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture), file);
    }

    public Task<byte[]> TripUpdatesAsync(CancellationToken ct) => http.GetByteArrayAsync(options.TripUpdatesUrl, ct);
}

/// <summary>The schedule kept in memory (read again only when a newer copy is stored), and the last read of the live feed.</summary>
public sealed class TransitCache
{
    public (DateTime Fetched, Timetable Table)? Table { get; set; }
    public (DateTime At, IReadOnlyDictionary<string, LiveTrip> Trips)? Live { get; set; }
    public SemaphoreSlim Gate { get; } = new(1, 1);
}

/// <param name="Status">"On time", "6 min late" or "2 min early" from the live feed; null from the schedule alone.</param>
public sealed record TrainDto(string Route, string? Headsign, string From, string To, string Departs, string Arrives, string ScheduledDeparts, string? Status, bool Live);

/// <param name="Change">When the live feed moved you to another train: what happened to yours ("Your 05:58 is cancelled").</param>
public sealed record CommuteOutDto(DateOnly Date, string LeaveBy, TrainDto Train, TrainDto? Backup, string ArriveBy, string Report, string? Change);
public sealed record CommuteHomeDto(DateOnly Date, string Release, TrainDto Train, string Home);
/// <param name="Note">Why there's no train to show, when there isn't.</param>
public sealed record CommutePlanDto(string Station, string Airport, CommuteOutDto? Out, CommuteHomeDto? Home, string? Note);
public sealed record CommuteStationDto(string Id, string Name);
public sealed record CommuteSettingsDto(
    string? StationId, string? StationName, int MinutesToStation, int MinutesBeforeReport, int MinutesAfterRelease, bool ShowBackup,
    IReadOnlyList<CommuteStationDto> Stations, string Agency, string? AirportName, DateTime? ScheduleFetchedUtc, DateOnly? ScheduleUntil);
public sealed record CommuteSettingsRequest(string? StationId, int MinutesToStation, int MinutesBeforeReport, int MinutesAfterRelease, bool ShowBackup);

/// <summary>
/// The commute planner (plan 5.4, L10, DECISIONS.md 416): from a trip's report, when to leave home and which train to catch,
/// with a backup; the trip home after release; the live feed's delays near the time; and the reminders.
/// </summary>
public sealed class CommuteService(
    AppDbContext db, TimeProvider clock, TransitClient transit, TransitOptions options, TransitCache cache, NotificationService notes,
    ILogger<CommuteService> log)
{
    /// <summary>The evening-before reminder comes from this hour, the day before you leave.</summary>
    public const int EveningHour = 19;
    /// <summary>The time-to-leave reminder comes this long before you need to leave.</summary>
    public const int LeaveReminderMinutes = 30;
    /// <summary>The live feed is read from this long before you leave (it only knows trains about to run).</summary>
    public const int LiveFromMinutes = 90;

    // ---------------------------------------------------------------- the schedule

    public async Task<Timetable?> TimetableAsync(CancellationToken ct)
    {
        var fetched = await db.TransitTimetables.AsNoTracking().Where(t => t.Agency == options.Agency).Select(t => (DateTime?)t.FetchedUtc).SingleOrDefaultAsync(ct);
        if (fetched is null) return null;
        if (cache.Table is { } c && c.Fetched == fetched) return c.Table;
        var json = await db.TransitTimetables.AsNoTracking().Where(t => t.Agency == options.Agency).Select(t => t.Json).SingleAsync(ct);
        var table = JsonSerializer.Deserialize<Timetable>(json, JsonSerializerOptions.Web)!;
        cache.Table = (fetched.Value, table);
        return table;
    }

    /// <summary>Asks the agency for a newer schedule when it's time (or <paramref name="force"/>), and stores it trimmed.</summary>
    public async Task<bool> RefreshAsync(bool force, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var row = await db.TransitTimetables.SingleOrDefaultAsync(t => t.Agency == options.Agency, ct);
        if (!force && row is not null && now - row.CheckedUtc < options.RefreshEvery) return false;
        var (status, etag, lastModified, file) = await transit.ScheduleAsync(row?.ETag, row?.LastModified, ct);
        try
        {
            if (row is not null) row.CheckedUtc = now;
            if (status == HttpStatusCode.NotModified || file is null)
            {
                await db.SaveChangesAsync(ct);
                return false;
            }
            Timetable table;
            await using (var zip = File.OpenRead(file))
                table = GtfsReader.Read(zip, options.AirportStation);
            if (row is null) db.TransitTimetables.Add(row = new TransitTimetable { Agency = options.Agency });
            (row.ETag, row.LastModified, row.FetchedUtc, row.CheckedUtc) = (etag, lastModified, now, now);
            row.Json = JsonSerializer.Serialize(table, JsonSerializerOptions.Web);
            await db.SaveChangesAsync(ct);
            log.LogInformation("Loaded the {Agency} schedule: {Trips} trains to and from the airport, {Stations} stations.", options.Agency, table.Trips.Count, table.Stations.Count);
            return true;
        }
        finally
        {
            if (file is not null) File.Delete(file);
        }
    }

    /// <summary>The live feed by trip id, read at most every <see cref="TransitOptions.LiveFor"/>; empty when it can't be read.</summary>
    public async Task<IReadOnlyDictionary<string, LiveTrip>> LiveAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (cache.Live is { } l && now - l.At < options.LiveFor) return l.Trips;
        await cache.Gate.WaitAsync(ct);
        try
        {
            if (cache.Live is { } again && now - again.At < options.LiveFor) return again.Trips;
            IReadOnlyDictionary<string, LiveTrip> trips;
            try
            {
                trips = LiveFeedReader.Read(await transit.TripUpdatesAsync(ct)).GroupBy(t => t.TripId).ToDictionary(g => g.Key, g => g.First());
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
            {
                log.LogWarning("The live train feed couldn't be read: {Error}", ex.GetType().Name);
                trips = new Dictionary<string, LiveTrip>();
            }
            cache.Live = (now, trips);
            return trips;
        }
        finally
        {
            cache.Gate.Release();
        }
    }

    // ---------------------------------------------------------------- settings

    public async Task<CommuteSettingsDto> SettingsAsync(Guid householdId, CancellationToken ct)
    {
        var s = await db.CommuteSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct) ?? new CommuteSettings();
        var table = await TimetableAsync(ct);
        var fetched = await db.TransitTimetables.AsNoTracking().Where(t => t.Agency == options.Agency).Select(t => (DateTime?)t.FetchedUtc).SingleOrDefaultAsync(ct);
        return new CommuteSettingsDto(s.StationId, s.StationName, s.MinutesToStation, s.MinutesBeforeReport, s.MinutesAfterRelease, s.ShowBackup,
            table?.Stations.Where(x => x.Id != table.Airport).Select(x => new CommuteStationDto(x.Id, x.Name)).ToList() ?? [],
            options.Agency, table?.AirportName, fetched, table?.Until);
    }

    public async Task<string?> SaveAsync(Guid householdId, CommuteSettingsRequest req, CancellationToken ct)
    {
        if (req.MinutesToStation is < 0 or > 180 || req.MinutesBeforeReport is < 0 or > 180 || req.MinutesAfterRelease is < 0 or > 180)
            return "Pick from 0 to 180 minutes.";
        string? name = null;
        if (req.StationId is { Length: > 0 } id)
        {
            var table = await TimetableAsync(ct);
            if (table is null) return "Train times aren't loaded yet. Try again in a few minutes.";
            if (table.Station(id) is not { } st || st.Id == table.Airport) return "Pick your station from the list.";
            name = st.Name;
        }
        var s = await db.CommuteSettings.SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        if (s is null) db.CommuteSettings.Add(s = new CommuteSettings { HouseholdId = householdId });
        (s.StationId, s.StationName) = (name is null ? null : req.StationId, name);
        (s.MinutesToStation, s.MinutesBeforeReport, s.MinutesAfterRelease, s.ShowBackup) = (req.MinutesToStation, req.MinutesBeforeReport, req.MinutesAfterRelease, req.ShowBackup);
        s.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return null;
    }

    // ---------------------------------------------------------------- plans

    /// <summary>
    /// A trip's commute: out, when its first flight leaves the airport the trains serve; home, when its last one lands there.
    /// The live feed is used near the time (from 90 minutes before you leave until report; around release for the trip home).
    /// Null without a station or a schedule.
    /// </summary>
    public async Task<CommutePlanDto?> PlanAsync(Guid householdId, Pairing p, CancellationToken ct, CommuteSettings? settings = null, Timetable? table = null, bool live = true)
    {
        settings ??= await db.CommuteSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        if (settings?.StationId is not { } station) return null;
        table ??= await TimetableAsync(ct);
        var first = p.Days.SelectMany(d => d.Legs).FirstOrDefault();
        var last = p.Days.LastOrDefault(d => d.Legs.Count > 0);
        var startsHere = first?.Origin.Equals(options.Airport, StringComparison.OrdinalIgnoreCase) == true;
        var endsHere = last?.Legs[^1].Destination.Equals(options.Airport, StringComparison.OrdinalIgnoreCase) == true;
        if (!startsHere && !endsHere) return null;
        var name = settings.StationName ?? station;
        if (table is null) return new CommutePlanDto(name, options.Airport, null, null, "Train times aren't loaded yet.");
        if (table.Station(station) is null) return new CommutePlanDto(name, options.Airport, null, null, "Your station isn't in the newest schedule. Pick it again in Flights settings.");

        var now = await NowLocalAsync(householdId, ct);
        var zone = Zone(table.Zone);
        CommuteOutDto? @out = null;
        string? note = null;
        if (startsHere)
        {
            var plan = CommutePlanner.Out(table, station, p.Start, settings.MinutesToStation, settings.MinutesBeforeReport, 0);
            if (plan is null) note = "No train gets you there in time for this report.";
            else
            {
                CommuteOut? withLive = null;
                TrainTime? planned = plan.Train;
                if (live && now >= plan.LeaveBy.AddMinutes(-LiveFromMinutes) && now <= p.Start && await LiveAsync(ct) is { Count: > 0 } feed)
                {
                    withLive = CommutePlanner.Out(table, station, p.Start, settings.MinutesToStation, settings.MinutesBeforeReport, 0,
                        x => CommutePlanner.Apply(x, feed, zone));
                    planned = CommutePlanner.Apply(plan.Train, feed, zone);
                }
                @out = OutDto(plan, withLive, planned, p.Start, settings.ShowBackup, table);
            }
        }
        CommuteHomeDto? home = null;
        if (endsHere && last is not null)
        {
            var release = last.Date.ToDateTime(last.Release);
            if (release < p.Start) release = p.Start.AddMinutes(p.TafbMinutes);
            Func<TrainTime, TrainTime?>? apply = null;
            if (live && now >= release.AddMinutes(-60) && now <= release.AddHours(2) && await LiveAsync(ct) is { Count: > 0 } feed)
                apply = x => CommutePlanner.Apply(x, feed, zone);
            if (CommutePlanner.Home(table, station, release, settings.MinutesAfterRelease, settings.MinutesToStation, apply) is { } h)
                home = new CommuteHomeDto(DateOnly.FromDateTime(h.Train.Departs), Hm(release), Train(h.Train, table), Hm(h.Home));
        }
        return new CommutePlanDto(name, options.Airport, @out, home, note);
    }

    /// <param name="planned">Your scheduled train as the live feed has it now: null when it's cancelled or skips your station.</param>
    /// <remarks>
    /// A late train keeps your plan (DECISIONS.md 465): it shows how late it's running, but you still leave by the scheduled
    /// time, since late trains often catch up. Only a train that's cancelled or skips your station moves you to the next one.
    /// </remarks>
    private static CommuteOutDto OutDto(CommuteOut plan, CommuteOut? live, TrainTime? planned, DateTime report, bool backup, Timetable table)
    {
        if (live is null || planned is not null)
            return new CommuteOutDto(DateOnly.FromDateTime(plan.LeaveBy), Hm(plan.LeaveBy), Train(planned ?? plan.Train, table),
                backup && plan.Backup is { } pb ? Train(pb, table) : null, Hm(plan.ArriveBy), Hm(report), null);
        var change = live.Train.Trip.Id != plan.Train.Trip.Id ? $"Your {Hm(plan.Train.ScheduledDeparts)} {plan.Train.Trip.Route} is cancelled." : null;
        return new CommuteOutDto(DateOnly.FromDateTime(live.LeaveBy), Hm(live.LeaveBy), Train(live.Train, table),
            backup && live.Backup is { } b ? Train(b, table) : null, Hm(live.ArriveBy), Hm(report), change);
    }

    private static TrainDto Train(TrainTime t, Timetable table) => new(
        t.Trip.Route, t.Trip.Headsign, table.Station(t.From.Station)?.Name ?? t.From.Station, table.Station(t.To.Station)?.Name ?? t.To.Station,
        Hm(t.Departs), Hm(t.Arrives), Hm(t.ScheduledDeparts),
        t.Live ? t.LateMinutes switch { 0 => "On time", > 0 and var m => $"{m} min late", var m => $"{-m} min early" } : null, t.Live);

    /// <summary>"Leave by 05:42 · Catch the 05:58 A Line at Bravo Station · At DEN 06:35 · Report 07:15".</summary>
    public static string Line(CommutePlanDto plan) => plan.Out is not { } o ? "" :
        $"Leave by {o.LeaveBy} · Catch the {o.Train.Departs} {o.Train.Route} at {plan.Station} · At {plan.Airport} {o.Train.Arrives} · Report {o.Report}";

    // ---------------------------------------------------------------- reminders

    /// <summary>
    /// For your next trip that starts at the airport (DECISIONS.md 416): the evening before, from 19:00, your train; about 30
    /// minutes before you need to leave, again with the live feed's word; and if the live feed moves you to another train
    /// (yours cancelled or too late), the next option, once per change. Each once.
    /// </summary>
    public async Task<int> RemindAsync(Guid householdId, CancellationToken ct)
    {
        var settings = await db.CommuteSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        if (settings?.StationId is null) return 0;
        var table = await TimetableAsync(ct);
        if (table is null) return 0;
        var now = await NowLocalAsync(householdId, ct);
        var next = (await PairingsAsync(householdId, DateOnly.FromDateTime(now), ct))
            .Where(p => p.Start > now && p.Start <= now.AddHours(40) && p.Days.SelectMany(d => d.Legs).FirstOrDefault()?.Origin.Equals(options.Airport, StringComparison.OrdinalIgnoreCase) == true)
            .MinBy(p => p.Start);
        if (next is null) return 0;
        var scheduled = CommutePlanner.Out(table, settings.StationId, next.Start, settings.MinutesToStation, settings.MinutesBeforeReport, 0);
        if (scheduled is null) return 0;
        var day = DateOnly.FromDateTime(scheduled.LeaveBy);
        var link = $"#/flights/trip/{next.Start.Year}-{next.Start.Month:00}/{Uri.EscapeDataString(next.Key)}";
        var sent = 0;

        if (DateOnly.FromDateTime(now) == day.AddDays(-1) && now.Hour >= EveningHour)
        {
            var plan = await PlanAsync(householdId, next, ct, settings, table, live: false);
            if (plan?.Out is { } o
                && await notes.SendEventAsync(householdId, "commute", $"commute-eve:{next.Key}:{day:yyyyMMdd}", new PushMessage("Tomorrow's commute",
                    $"Leave by {o.LeaveBy} for the {o.Train.Departs} {o.Train.Route} at {plan.Station}. At {plan.Airport} {o.Train.Arrives}, report {o.Report}."
                    + (o.Backup is { } b ? $" Backup: the {b.Departs}." : ""), link, "commute"), ct))
                sent++;
        }

        if (now >= scheduled.LeaveBy.AddMinutes(-LiveFromMinutes) && now <= scheduled.LeaveBy.AddMinutes(5))
        {
            var plan = await PlanAsync(householdId, next, ct, settings, table);
            if (plan?.Out is not { } o) return sent;
            if (o.Change is { } change
                && await notes.SendEventAsync(householdId, "commute", $"commute-change:{next.Key}:{day:yyyyMMdd}:{o.Train.ScheduledDeparts}", new PushMessage("Your train changed",
                    $"{change} Catch the {o.Train.Departs} instead: leave by {o.LeaveBy}.", link, "commute"), ct))
                sent++;
            if (now >= scheduled.LeaveBy.AddMinutes(-LeaveReminderMinutes)
                && await notes.SendEventAsync(householdId, "commute", $"commute-leave:{next.Key}:{day:yyyyMMdd}", new PushMessage($"Leave by {o.LeaveBy}",
                    $"For the {o.Train.Departs} {o.Train.Route} at {plan.Station}{(o.Train.Status is { } st ? $" ({st.ToLowerInvariant()})" : "")}. Report {o.Report}.", link, "commute"), ct))
                sent++;
        }
        return sent;
    }

    // ---------------------------------------------------------------- helpers

    public async Task<DateTime> NowLocalAsync(Guid householdId, CancellationToken ct)
    {
        var tz = await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct);
        return TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, ScheduleCsvParser.FindZone(tz) ?? TimeZoneInfo.Utc);
    }

    /// <summary>Your trips (dropped ones left out) in the months around a day.</summary>
    private async Task<List<Pairing>> PairingsAsync(Guid householdId, DateOnly around, CancellationToken ct)
    {
        var (a, b) = (around.AddMonths(-1), around.AddMonths(1));
        var months = await db.ScheduleMonths.AsNoTracking()
            .Where(m => m.HouseholdId == householdId && m.Year * 12 + m.Month >= a.Year * 12 + a.Month && m.Year * 12 + m.Month <= b.Year * 12 + b.Month)
            .ToListAsync(ct);
        return CarryOver.Unique(months.ToDictionary(m => (m.Year, m.Month), PaydayService.Input)).Where(t => !t.Dropped && t.Pairing.Days.Count > 0).Select(t => t.Pairing).ToList();
    }

    private static TimeZoneInfo Zone(string id) => ScheduleCsvParser.FindZone(id) ?? TimeZoneInfo.Utc;
    private static string Hm(DateTime d) => d.ToString("HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>Keeps the schedule fresh (checked each hour, downloaded when the agency has a newer one) and sends the reminders each minute.</summary>
public sealed class CommuteBackground(IServiceScopeFactory scopes, TransitOptions options, ILogger<CommuteBackground> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.RunInBackground) return;
        var lastRefresh = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            if (DateTime.UtcNow - lastRefresh >= TimeSpan.FromHours(1))
            {
                lastRefresh = DateTime.UtcNow;
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<CommuteService>().RefreshAsync(false, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning("The train schedule couldn't be refreshed: {Error}", ex.GetType().Name);
                }
            }
            // The hotel van you typed in on an overnight (L13), about 15 minutes before it leaves. It's in the layover's own
            // time zone, so the message says how long, not the time.
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var notes = scope.ServiceProvider.GetRequiredService<NotificationService>();
                var utc = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
                foreach (var v in await db.VanTimes.AsNoTracking().Where(v => v.VanUtc > utc && v.VanUtc <= utc.AddMinutes(NotificationService.VanMinutes)).ToListAsync(stoppingToken))
                    await notes.SendEventAsync(v.HouseholdId, "van", $"van:{v.Night:yyyy-MM-dd}:{v.VanUtc:HHmm}", new PushMessage("Van soon",
                        $"Your hotel van leaves in about {Math.Max(1, (int)Math.Round((v.VanUtc - utc).TotalMinutes))} minutes.", "#/flights", "van"), stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Van reminders failed: {Error}", ex.GetType().Name);
            }
            // A friend you follow landed (L13): from their own live flight data, while they share their flights with you.
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var notes = scope.ServiceProvider.GetRequiredService<NotificationService>();
                var utc = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
                foreach (var viewer in await db.FriendFollows.AsNoTracking().Select(f => f.HouseholdId).Distinct().ToListAsync(stoppingToken))
                {
                    var follows = await db.FriendFollows.AsNoTracking().Where(f => f.HouseholdId == viewer).Select(f => f.FriendId).ToListAsync(stoppingToken);
                    foreach (var sharer in (await Shared.SharingService.SharedWithAsync(db, viewer, "flightslive", stoppingToken)).Where(s => follows.Contains(s.FriendId)))
                        foreach (var w in await db.LegWatches.AsNoTracking()
                                     .Where(w => w.HouseholdId == sharer.HouseholdId && !w.Personal && w.Watch == null && w.ActualInUtc != null && w.ActualInUtc > utc.AddMinutes(-15)).ToListAsync(stoppingToken))
                            await notes.SendEventAsync(viewer, "friendlanded", $"friendlanded:{w.Id:N}", new PushMessage($"{sharer.Name} landed",
                                $"{sharer.Name}'s flight {w.Flight} got in to {SmoothBudget.Core.Flights.Airports.Find(w.Destination)?.City ?? w.Destination}.", "#/flights/friends", "friendlanded"),
                                stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Friend landing pushes failed: {Error}", ex.GetType().Name);
            }
            List<Guid> households;
            using (var scope = scopes.CreateScope())
                households = await scope.ServiceProvider.GetRequiredService<AppDbContext>().CommuteSettings
                    .Where(s => s.StationId != null).Select(s => s.HouseholdId).ToListAsync(stoppingToken);
            foreach (var id in households)
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<CommuteService>().RemindAsync(id, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogError("Commute reminders for a household failed: {Error}", ex.GetType().Name);
                }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
