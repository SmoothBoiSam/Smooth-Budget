using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Import;
using SmoothBudget.Core.Flights;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Api.Flights;

/// <summary>
/// The Now section at the top of Flights (L13): what's going on, worked out on the server from your trips and its clock.
/// "off" (no trip today: the next one), "commute" (a trip starts today, before its report: the train and the first
/// flight), "work" (on duty: the screen follows the flight itself, at the airport or in the air), "layover" (released at
/// an overnight, before the next day's report: the van and the hotel) and "done" (the trip's last release, for 12 hours:
/// the train home and the trip's summary).
/// </summary>
/// <param name="ReportUtc">The next report, for "commute" and "layover".</param>
public sealed record NowDto(
    string State, TripSummaryDto? Trip, TripDayDto? Day, int? MinutesToReport, string? LeaveBy, CommutePlanDto? Commute, NowNightDto? Night, NowDoneDto? Done,
    DateTime? ReportUtc = null);

/// <summary>The night away you're on (L13): the hotel as you keep it, the next report, and the van.</summary>
/// <param name="VanUtc">The van time you typed for tonight.</param>
/// <param name="SuggestedVanUtc">With none typed: the same gap before report as your last stay at this hotel, else an hour.</param>
public sealed record NowNightDto(
    DateOnly Night, Guid OvernightId, string Airport, string? City, string? Hotel, IReadOnlyList<string> Amenities, int? Rating, string? Notes,
    string? HotelPhone, string? ShuttleBy, string? ShuttleName, string? ShuttlePhone, double? Lat, double? Lon, AirportDto Where, string Report, DateTime ReportUtc, DateTime? VanUtc, DateTime SuggestedVanUtc,
    bool SuggestedFromLastStay);

/// <summary>A trip just finished (L13): what it came to.</summary>
public sealed record NowDoneDto(int Flights, int BlockMinutes, int CreditMinutes, int TafbMinutes, int Nights, long? TotalCents, long? AfterTaxCents, int? FlatNetPercent);

/// <param name="VanUtc">Null clears tonight's van time.</param>
public sealed record VanRequest(DateOnly Night, DateTime? VanUtc);

public sealed partial class FlightsService
{
    /// <summary>How long after a trip's last release the Now section still shows its summary and the train home.</summary>
    public const int DoneHours = 12;
    /// <summary>A trip starting within this many hours counts as today's, before report.</summary>
    public const int CommuteHours = 16;
    /// <summary>The van with nothing to go on: this long before report.</summary>
    public const int DefaultVanMinutes = 60;

    /// <summary>
    /// A duty day's report and release in UTC. The schedule prints each in its airport's local time: the report where the
    /// first flight leaves, the release where the last one lands (Central in Kansas City, Mountain in Salt Lake City).
    /// </summary>
    public static (DateTime Report, DateTime Release) WindowUtc(DutyDay d, TimeZoneInfo home)
    {
        var report = At(d.Date, d.Report, d.Legs.FirstOrDefault()?.Origin, home);
        var release = At(d.Release < d.Report ? d.Date.AddDays(1) : d.Date, d.Release, d.Legs.LastOrDefault()?.Destination, home);
        return (report, release < report ? release.AddDays(1) : release);
    }

    /// <summary>A schedule date and time, local at an airport (home when it isn't known), in UTC.</summary>
    public static DateTime At(DateOnly date, TimeOnly time, string? airport, TimeZoneInfo home) =>
        Utc(date.ToDateTime(time), FlightWatchService.Zone(airport is null ? null : Airports.Find(airport)?.Zone, home));

    private async Task<TimeZoneInfo> HomeZoneAsync(Guid householdId, CancellationToken ct) =>
        ScheduleCsvParser.FindZone(await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct)) ?? TimeZoneInfo.Utc;

    private static DateTime Utc(DateTime local, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone);

    public async Task<NowDto> NowAsync(Guid householdId, CancellationToken ct)
    {
        var trips = (await TripsAsync(householdId, ct)).Where(t => !t.Dropped).ToList();
        var planes = await PlanesAsync(householdId, ct);
        var now = await NowLocalAsync(householdId, ct);
        var zone = await HomeZoneAsync(householdId, ct);
        var overnights = await OvernightsByKeyAsync(householdId, trips, ct);

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var current = trips.FirstOrDefault(t => t.Pairing.Start <= now && now <= t.End)
                      ?? trips.FirstOrDefault(t => t.Worked.Count > 0 && WindowUtc(t.Worked[0], zone).Report <= nowUtc && nowUtc <= WindowUtc(t.Worked[^1], zone).Release);
        if (current is not null)
        {
            // A day at the hotel on a 24+ hour overnight isn't duty here: the overnight runs to the next report (DECISIONS.md 439).
            var days = current.Worked;
            var flown = await FlownAsync(householdId, current.FirstDay, current.LastDay, ct);
            if (days.FirstOrDefault(d => WindowUtc(d, zone) is var w && w.Report <= nowUtc && nowUtc <= w.Release) is { } on)
                return new NowDto("work", Summary(current, now, planes), Day(current, on, overnights, flown, zone), null, null, null, null, null);
            var before = days.LastOrDefault(d => WindowUtc(d, zone).Release < nowUtc);
            var after = days.FirstOrDefault(d => WindowUtc(d, zone).Report > nowUtc);
            if (before is not null && after is not null)
            {
                var report = WindowUtc(after, zone).Report;
                var night = await NightAsync(householdId, current, before, after, report, overnights, ct);
                // Once the van has left, the overnight is over: the day's first flight takes its place.
                if (night?.VanUtc is { } van && nowUtc >= van)
                    return new NowDto("work", Summary(current, now, planes), Day(current, after, overnights, flown, zone), (int)Math.Ceiling((report - nowUtc).TotalMinutes),
                        null, null, null, null, report);
                return new NowDto("layover", Summary(current, now, planes), Day(current, before, overnights, flown, zone), (int)Math.Ceiling((report - nowUtc).TotalMinutes),
                    null, null, night, null, report);
            }
        }

        var next = trips.FirstOrDefault(t => t.Pairing.Start > now);
        var last = trips.LastOrDefault(t => t.End < now);
        var startsSoon = next is not null && (next.Pairing.Start - now).TotalHours <= CommuteHours && DateOnly.FromDateTime(next.Pairing.Start) <= DateOnly.FromDateTime(now).AddDays(1);
        if (last is not null && (now - last.End).TotalHours <= DoneHours && !(startsSoon && (next!.Pairing.Start - now).TotalHours <= 3))
        {
            var trip = await TripAsync(householdId, last.Year, last.Month, last.Pairing.Key, ct);
            var plan = await commute.PlanAsync(householdId, last.Pairing, ct);
            var done = trip is null ? null : new NowDoneDto(
                last.Pairing.Days.Sum(d => d.Legs.Count(l => !l.Deadhead)), last.Pairing.BlockMinutes, last.Pairing.CreditMinutes, last.Pairing.TafbMinutes,
                last.Nights.Count(), trip.Pay?.TotalCents, trip.Pay?.AfterTaxCents, trip.Pay?.FlatNetPercent);
            return new NowDto("done", Summary(last, now, planes), null, null, null, plan?.Home is null ? null : plan, null, done);
        }
        if (next is null) return new NowDto("off", null, null, null, null, null, null, null);

        var minutes = (int)Math.Ceiling((next.Pairing.Start - now).TotalMinutes);
        // When to leave for it, on a day off too: the train (L10), or your minutes before report.
        var settings = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(s => s.HouseholdId == householdId, ct);
        var out_ = await commute.PlanAsync(householdId, next.Pairing, ct);
        var leaveBy = out_?.Out?.LeaveBy
                      ?? (settings?.LeaveMinutes is { } lm ? next.Pairing.Start.AddMinutes(-lm).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null);
        if (!startsSoon) return new NowDto("off", Summary(next, now, planes), null, minutes, leaveBy, out_?.Out is null ? null : out_, null, null, Utc(next.Pairing.Start, zone));
        var first = next.Pairing.Days[0];
        return new NowDto("commute", Summary(next, now, planes), Day(next, first, overnights, await FlownAsync(householdId, first.Date, first.Date, ct), zone), minutes, leaveBy,
            out_?.Out is null ? null : out_, null, null, Utc(next.Pairing.Start, zone));
    }

    private async Task<NowNightDto?> NightAsync(Guid householdId, FlownTrip t, DutyDay before, DutyDay after, DateTime reportUtc,
        Dictionary<(string, string), Overnight> overnights, CancellationToken ct)
    {
        if (t.Nights.FirstOrDefault(n => n.Night == before.Date) is not { Airport: not null } n || !overnights.TryGetValue((n.Airport, Cut(n.Hotel, 60)), out var o))
            return null;
        await LookUpAsync(o, ct);
        var van = await db.VanTimes.AsNoTracking().SingleOrDefaultAsync(v => v.HouseholdId == householdId && v.Night == before.Date, ct);
        var lastStay = await db.VanTimes.AsNoTracking().Where(v => v.HouseholdId == householdId && v.OvernightId == o.Id && v.Night < before.Date)
            .OrderByDescending(v => v.Night).FirstOrDefaultAsync(ct);
        var gap = lastStay?.MinutesBeforeReport ?? DefaultVanMinutes;
        return new NowNightDto(before.Date, o.Id, o.Airport, Airports.Find(o.Airport)?.City, o.Hotel.Length > 0 ? o.Hotel : null,
            Has(o), o.Rating, o.Notes, o.HotelPhone, o.ShuttleBy, o.ShuttleName, o.ShuttlePhone, o.Lat, o.Lon, Where(o.Airport),
            after.Report.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), reportUtc, van?.VanUtc, reportUtc.AddMinutes(-gap), lastStay is not null);
    }

    /// <summary>
    /// Tonight's van time (L13), typed after you land: it has to be after the night's release and before the next report.
    /// Null clears it.
    /// </summary>
    public async Task<(bool Found, string? Problem)> SaveVanAsync(Guid householdId, VanRequest req, CancellationToken ct)
    {
        var trips = (await TripsAsync(householdId, ct)).Where(t => !t.Dropped).ToList();
        var trip = trips.FirstOrDefault(t => t.Nights.Any(n => n.Night == req.Night));
        if (trip is null) return (false, null);
        var days = trip.Worked;
        var i = days.ToList().FindIndex(d => d.Date == req.Night);
        if (i < 0 || i + 1 >= days.Count) return (false, null);
        var zone = await HomeZoneAsync(householdId, ct);
        var (releaseUtc, reportUtc) = (WindowUtc(days[i], zone).Release, WindowUtc(days[i + 1], zone).Report);
        var row = await db.VanTimes.SingleOrDefaultAsync(v => v.HouseholdId == householdId && v.Night == req.Night, ct);
        if (req.VanUtc is not { } van)
        {
            if (row is not null) db.VanTimes.Remove(row);
            await db.SaveChangesAsync(ct);
            return (true, null);
        }
        van = DateTime.SpecifyKind(van, DateTimeKind.Utc);
        if (van <= releaseUtc || van >= reportUtc) return (true, "The van has to be after you're released and before your next report.");
        var overnights = await OvernightsByKeyAsync(householdId, trips, ct);
        var n = trip.Nights.First(x => x.Night == req.Night);
        if (!overnights.TryGetValue((n.Airport, Cut(n.Hotel, 60)), out var o)) return (false, null);
        if (row is null)
            db.VanTimes.Add(row = new VanTime { Id = Guid.NewGuid(), HouseholdId = householdId, Night = req.Night, OvernightId = o.Id, CreatedUtc = clock.GetUtcNow().UtcDateTime });
        (row.VanUtc, row.OvernightId, row.MinutesBeforeReport) = (van, o.Id, (int)Math.Round((reportUtc - van).TotalMinutes));
        await db.SaveChangesAsync(ct);
        return (true, null);
    }
}
