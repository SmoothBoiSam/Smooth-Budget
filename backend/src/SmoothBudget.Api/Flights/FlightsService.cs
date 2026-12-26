using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Payday;
using SmoothBudget.Core.Flights;
using SmoothBudget.Core.Pay;
using SmoothBudget.Core.Security;

namespace SmoothBudget.Api.Flights;

/// <param name="Location">"Denver, CO" (L13).</param>
public sealed record AirportDto(string Code, double? Lat, double? Lon, string? City, string? Location = null);
public sealed record LegDto(
    int Seq, string Flight, string Origin, string Destination, string Departure, string Arrival, int BlockMinutes, bool Deadhead,
    string? Tail, int? TurnMinutes, string? Aircraft, int? Miles, LegFlownDto? Flown = null, DateTime? DepartureUtc = null, DateTime? ArrivalUtc = null);
/// <param name="Night">The night it starts; a 24+ hour overnight runs on to the next report (DECISIONS.md 439).</param>
/// <param name="VanUtc">The van time you typed for it.</param>
public sealed record OvernightRefDto(Guid Id, string Airport, string? City, string? Hotel, int? LayoverMinutes, DateOnly? Night = null, DateTime? VanUtc = null);
public sealed record TripDayDto(
    DateOnly Date, string Report, string Release, int DutyMinutes, int BlockMinutes, int CreditMinutes, IReadOnlyList<LegDto> Legs, OvernightRefDto? Overnight,
    bool HotelDay = false, DateTime? ReportUtc = null, DateTime? ReleaseUtc = null);
/// <param name="Review">Your review of them on this trip.</param>
/// <param name="Past">Your latest review of them from an earlier trip (L6): "You flew with them in March".</param>
public sealed record TripCrewDto(Guid Id, string Name, string Position, string Legs, int TripsTogether, CrewReviewDto? Review = null, CrewReviewDto? Past = null);
/// <param name="AfterTaxCents">The trip's pay after taxes (DECISIONS.md 405).</param>
/// <param name="FlatNetPercent">Set when there's no withholding model from your pay stubs yet: after taxes is this percent of the total.</param>
/// <param name="Live">Worked out from what flew (L13): ScheduledTotalCents is what it was before.</param>
public sealed record TripPayDto(long CreditCents, long OvertimeCents, long BoardingCents, long PerDiemCents, long TotalCents, int TafbMinutes, long PerDiemCentsPerHour,
    long AfterTaxCents = 0, int? FlatNetPercent = null, bool Live = false, long ScheduledTotalCents = 0, long HoldingCents = 0, int CreditMinutes = 0);
/// <param name="Status">"upcoming", "now" or "done", from the household's clock.</param>
/// <param name="Aircraft">The fleet codes you work on it, in the order they first come (L13 My Trips); deadheads left out.</param>
public sealed record TripSummaryDto(
    int Year, int Month, string Key, string Code, DateTime Report, DateTime End, DateOnly FirstDay, DateOnly LastDay, int Days, int Legs,
    IReadOnlyList<string> Overnights, int CreditMinutes, string Status, bool Dropped, IReadOnlyList<string>? Aircraft = null);
/// <summary>
/// A friend's trip as their "trips" share shows it (L13 Friends Trips): its days, report and release. Never pay, crew or
/// notes, and not its pairing: the key is the trip's first day.
/// </summary>
/// <param name="Legs">Their flights, when they also share "Your flights" (L13): numbers, cities, times and the live status.</param>
/// <param name="Overnight">Where they're staying tonight, as a city, while they're on a layover (with "Your flights").</param>
public sealed record FriendTripDto(string Key, DateOnly FirstDay, DateOnly LastDay, DateTime Report, DateTime End, int Days, string Status,
    IReadOnlyList<FriendLegDto>? Legs = null, string? Overnight = null);
/// <summary>
/// One of a friend's flights (L13): its number, cities and times, local at each airport, and what their own live flight
/// data says ("before", "out", "air", "landed", "in"), with the delay and the expected landing.
/// </summary>
/// <param name="Carrier">The airline it's sold as, for its code ("UA5813").</param>
/// <param name="Id">Their watched leg, for its card and page (DECISIONS.md 465), when their live data follows it.</param>
public sealed record FriendLegDto(DateOnly Date, string Flight, string Origin, string Destination, string Departure, string Arrival, bool Deadhead,
    string? Phase, int? DelayMinutes, string? ExpectedIn, bool Cancelled, string Carrier = "UA", Guid? Id = null);
/// <summary>Someone who shares their trips with you, and their trips from today on. Flights: they share those too; Following: you get a push when each lands.</summary>
/// <param name="Solo">Their flights that aren't part of a work trip (personal flights), with "Your flights" shared (DECISIONS.md 455).</param>
public sealed record FriendTripsDto(Guid FriendId, string Name, IReadOnlyList<FriendTripDto> Trips, bool Flights = false, bool Following = false,
    IReadOnlyList<FriendLegDto>? Solo = null);
public sealed record TripDto(
    TripSummaryDto Trip, int BlockMinutes, int TafbMinutes, IReadOnlyList<TripDayDto> Days, IReadOnlyList<TripCrewDto> Crew, TripPayDto? Pay,
    IReadOnlyList<AirportDto> Airports);
public sealed record TripMonthDto(int Year, int Month, IReadOnlyList<TripSummaryDto> Trips);
public sealed record FlightsHomeDto(
    bool HasSchedule, TripSummaryDto? Now, TripDayDto? Today, TripSummaryDto? Next, int? MinutesToReport, string? LeaveBy, int? LeaveMinutes,
    int Overnights, int Crew, CommutePlanDto? Commute = null);
public sealed record FlightSettingsRequest(int? LeaveMinutes);
public sealed record FollowRequest(bool On);
public sealed record TripAircraftRequest(string? Type);
/// <param name="Tags">From your latest review of them.</param>
/// <param name="Rating">Your latest rating of them.</param>
public sealed record CrewListItemDto(Guid Id, string Name, string Positions, int Trips, DateOnly? Last, DateOnly? Next, IReadOnlyList<string> Tags, int? Rating);
public sealed record CrewTripDto(int Year, int Month, string Key, string Code, DateOnly FirstDay, DateOnly LastDay, string Position, string Legs, CrewReviewDto? Review);
public sealed record CrewDetailDto(Guid Id, string Name, IReadOnlyList<CrewTripDto> Trips);
public sealed record OvernightListItemDto(Guid Id, string Airport, string? City, string? Hotel, int Nights, DateOnly? Last, DateOnly? Next, int Places);
public sealed record PlaceDto(Guid Id, string Name, string? Notes, double? Lat, double? Lon);
/// <summary>A hotel's page (DECISIONS.md 462): every field is optional; the choices are as on <see cref="Overnight"/>.</summary>
public sealed record OvernightDto(
    Guid Id, string Airport, string? City, string? Hotel, int? Rating, string? HotelPhone, string? Breakfast, string? BreakfastTimes, int? BreakfastRating,
    string? ShuttleBy, string? ShuttleName, string? ShuttlePhone, string? Microwave, string? MicrowaveWhere, string? Fridge, string? Gym, string? GymEquipment, string? Pool, string? Notes, double? Lat, double? Lon,
    AirportDto Where, IReadOnlyList<PlaceDto> Places);
/// <summary>The whole hotel as you keep it: a field left out or null is cleared.</summary>
public sealed record OvernightRequest(
    int? Rating = null, string? HotelPhone = null, string? Breakfast = null, string? BreakfastTimes = null, int? BreakfastRating = null,
    string? ShuttleBy = null, string? ShuttleName = null, string? ShuttlePhone = null,
    string? Microwave = null, string? MicrowaveWhere = null, string? Fridge = null, string? Gym = null, string? GymEquipment = null, string? Pool = null,
    string? Notes = null, double? Lat = null, double? Lon = null);
public sealed record PinRequest(double? Lat, double? Lon);
public sealed record PlaceRequest(string? Name, string? Notes, double? Lat, double? Lon);

/// <summary>A trip from an imported month, with whether you dropped it.</summary>
public sealed record FlownTrip(int Year, int Month, Pairing Pairing, bool Dropped)
{
    public DateOnly FirstDay => Pairing.Days[0].Date;
    public DateOnly LastDay => Pairing.Days[^1].Date;
    public DateTime End => Pairing.Days[^1].Date.ToDateTime(Pairing.Days[^1].Release) is var e && e > Pairing.Start ? e : Pairing.End;

    /// <summary>The days you work: a day at the hotel on a 24+ hour overnight is left out (DECISIONS.md 439).</summary>
    public IReadOnlyList<DutyDay> Worked => Pairing.Days.Where(d => !d.IsHotelDay).ToList();

    /// <summary>
    /// Each overnight: the day's last arrival airport and the hotel printed after it (every worked day but the last). A 24+
    /// hour overnight is one, from that release to the next report, with the hotel day's hotel when the first has none.
    /// </summary>
    public IEnumerable<(DateOnly Night, string Airport, string Hotel, int? Layover)> Nights
    {
        get
        {
            var days = Pairing.Days;
            for (var i = 0; i < days.Count - 1; i++)
            {
                var d = days[i];
                if (d.IsHotelDay || d.Legs.Count == 0) continue;
                var (hotel, layover) = (d.Hotel ?? "", d.LayoverMinutes);
                for (var j = i + 1; j < days.Count - 1 && days[j].IsHotelDay; j++)
                {
                    if (hotel.Length == 0) hotel = days[j].Hotel ?? "";
                    layover = layover is { } l && days[j].LayoverMinutes is { } next ? l + days[j].DutyMinutes + next : null;
                }
                yield return (d.Date, d.Legs[^1].Destination.ToUpperInvariant(), hotel, layover);
            }
        }
    }
}

/// <summary>
/// Smooth Flights (plan 5.4, L5; DECISIONS.md 390–393): your trips from the imported schedules, each trip's days, legs,
/// overnights, crew and pay; the crew you've flown with (owner-only, names decrypted only here); overnight pages kept
/// across trips; and the Flights settings.
/// </summary>
public sealed partial class FlightsService(AppDbContext db, TimeProvider clock, SecretBox secrets, PaydayService pay, CommuteService commute, HotelLookupClient hotels,
    ILogger<FlightsService> log)
{
    public static readonly string[] BreakfastValues = ["free", "paid", "none"];
    public static readonly string[] MicrowaveValues = ["room", "hotel", "none"];
    public static readonly string[] HasValues = ["yes", "none"];
    public static readonly string[] FridgeValues = ["room", "none"];
    public static readonly string[] ShuttleValues = ["hotel", "third"];

    public async Task<List<FlownTrip>> TripsAsync(Guid householdId, CancellationToken ct)
    {
        var months = await db.ScheduleMonths.AsNoTracking().Where(m => m.HouseholdId == householdId).ToListAsync(ct);
        // A trip across the end of a month is in both months' schedules: it's listed once (DECISIONS.md 460).
        return CarryOver.Unique(months.ToDictionary(m => (m.Year, m.Month), PaydayService.Input)).Where(t => t.Pairing.Days.Count > 0)
            .Select(t => new FlownTrip(t.Year, t.Month, t.Pairing, t.Dropped)).ToList();
    }

    public async Task<DateTime> NowLocalAsync(Guid householdId, CancellationToken ct)
    {
        var tz = await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct);
        var zone = ScheduleCsvParser.FindZone(tz) ?? TimeZoneInfo.Utc;
        return TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, zone);
    }

    /// <param name="planes">Each watched leg's plane type from the FAA registry (L13), by day, flight and origin.</param>
    public static TripSummaryDto Summary(FlownTrip t, DateTime now, IReadOnlyDictionary<(DateOnly, string, string), string>? planes = null) => new(
        t.Year, t.Month, t.Pairing.Key, t.Pairing.Code, t.Pairing.Start, t.End, t.FirstDay, t.LastDay, t.Pairing.Days.Count,
        t.Pairing.Days.Sum(d => d.Legs.Count(l => l.Flight.All(char.IsAsciiDigit))), t.Nights.Select(n => n.Airport).ToList(), t.Pairing.CreditMinutes,
        now < t.Pairing.Start ? "upcoming" : now <= t.End ? "now" : "done", t.Dropped,
        t.Pairing.Days.SelectMany(d => d.Legs.Where(l => !l.Deadhead).Select(l => LegType(d.Date, l, planes))).OfType<string>().Distinct().ToList());

    /// <summary>
    /// A schedule leg's type (L13, DECISIONS.md 437): its plane's, from the FAA registry once the tail is known; else its own
    /// planned type (your choice for the trip, or the CSV's); never the text export's fleet code, which means something else.
    /// </summary>
    public static string? LegType(DateOnly date, ScheduleLeg l, IReadOnlyDictionary<(DateOnly, string, string), string>? planes) =>
        planes?.GetValueOrDefault((date, l.Flight, l.Origin.ToUpperInvariant())) ?? (l.OwnType ? Known(FlightCodes.AircraftName(l.Aircraft)) : null);

    /// <summary>A type the app can show as 200, 550, 700, 900 or 175: a vague one ("CRJ") counts as not known.</summary>
    public static string? Known(string? type) => type is "CRJ200" or "CRJ550" or "CRJ700" or "CRJ900" or "E175" or "E170" ? type : null;

    /// <summary>Each of your watched legs whose plane the FAA registry has given a type (L13).</summary>
    public async Task<Dictionary<(DateOnly, string, string), string>> PlanesAsync(Guid householdId, CancellationToken ct) =>
        (await db.LegWatches.AsNoTracking().Where(w => w.HouseholdId == householdId && !w.Personal && w.Watch == null && w.TailType != null)
            .Select(w => new { w.Date, w.Flight, w.Origin, w.TailType }).ToListAsync(ct))
        .DistinctBy(w => (w.Date, w.Flight, w.Origin)).ToDictionary(w => (w.Date, w.Flight, w.Origin), w => w.TailType!);

    /// <summary>
    /// Friends Trips (L13): everyone who shares their trips with you, by name, each with their trips that haven't ended yet,
    /// read through the one sharing filter. Status is from the friend's own clock.
    /// </summary>
    public async Task<List<FriendTripsDto>> FriendsTripsAsync(Guid householdId, CancellationToken ct)
    {
        var result = new List<FriendTripsDto>();
        var withFlights = (await Shared.SharingService.SharedWithAsync(db, householdId, "flightslive", ct)).Select(s => s.HouseholdId).ToHashSet();
        var following = (await db.FriendFollows.AsNoTracking().Where(f => f.HouseholdId == householdId).Select(f => f.FriendId).ToListAsync(ct)).ToHashSet();
        foreach (var sharer in (await Shared.SharingService.SharedWithAsync(db, householdId, "flights", ct)).DistinctBy(s => s.HouseholdId))
        {
            var now = await NowLocalAsync(sharer.HouseholdId, ct);
            var flights = withFlights.Contains(sharer.HouseholdId);
            var list = (await TripsAsync(sharer.HouseholdId, ct)).Where(t => !t.Dropped && t.End >= now).ToList();
            // Their own live flight data, read where they have it: following a friend costs no flight-data calls.
            var watches = flights && list.Count > 0
                ? await db.LegWatches.AsNoTracking().Where(w => w.HouseholdId == sharer.HouseholdId && !w.Personal && w.Watch == null && w.Date >= list[0].FirstDay).ToListAsync(ct) : [];
            var zone = flights ? await HomeZoneAsync(sharer.HouseholdId, ct) : TimeZoneInfo.Utc;
            var nowUtc = clock.GetUtcNow().UtcDateTime;
            var trips = list.Select((t, i) =>
            {
                List<FriendLegDto>? legs = null;
                string? overnight = null;
                if (flights)
                {
                    legs = t.Pairing.Days.SelectMany(d => d.Legs.Select(l =>
                    {
                        var w = watches.FirstOrDefault(x => x.Date == d.Date && x.Flight == l.Flight && x.Origin == l.Origin.ToUpperInvariant());
                        var live = w is null ? null : FlightLiveService.Dto(w, null, zone);
                        return new FriendLegDto(d.Date, l.Flight, l.Origin.ToUpperInvariant(), l.Destination.ToUpperInvariant(),
                            l.Departure.ToString("HH:mm", CultureInfo.InvariantCulture), l.Arrival.ToString("HH:mm", CultureInfo.InvariantCulture), l.Deadhead,
                            live?.Phase, live?.DelayMinutes, live?.ActualIn ?? live?.ExpectedIn, live?.Cancelled ?? false, live?.Carrier ?? FlightCodes.CarrierOf(l.Flight), w?.Id);
                    })).ToList();
                    // On a layover: the city they're in tonight (never the hotel).
                    if (t.Pairing.Days.LastOrDefault(d => WindowUtc(d, zone).Release < nowUtc) is { } before && t.Pairing.Days.Any(d => WindowUtc(d, zone).Report > nowUtc)
                        && t.Nights.FirstOrDefault(n => n.Night == before.Date) is { Airport: not null } n)
                        overnight = Airports.Find(n.Airport)?.City ?? n.Airport;
                }
                return new FriendTripDto($"{t.FirstDay:yyyyMMdd}-{i}", t.FirstDay, t.LastDay, t.Pairing.Start, t.End, t.Pairing.Days.Count,
                    now < t.Pairing.Start ? "upcoming" : "now", legs, overnight);
            }).ToList();
            List<FriendLegDto>? solo = null;
            if (flights)
            {
                var today = DateOnly.FromDateTime(now);
                var mine = await db.PersonalFlights.AsNoTracking().Where(f => f.HouseholdId == sharer.HouseholdId && f.Chosen && f.Date >= today.AddDays(-1)).ToListAsync(ct);
                var rows = mine.Count == 0 ? [] : await db.LegWatches.AsNoTracking()
                    .Where(w => w.HouseholdId == sharer.HouseholdId && w.Personal && w.Date >= today.AddDays(-1)).ToListAsync(ct);
                solo = mine.OrderBy(f => f.Date).ThenBy(f => f.Departure).Select(f =>
                {
                    var w = rows.FirstOrDefault(x => x.Date == f.Date && x.Flight == f.Ident && x.Origin == f.Origin);
                    var live = w is null ? null : FlightLiveService.Dto(w, null, zone);
                    return new FriendLegDto(f.Date, f.Ident, f.Origin, f.Destination, f.Departure.ToString("HH:mm", CultureInfo.InvariantCulture),
                        f.Arrival.ToString("HH:mm", CultureInfo.InvariantCulture), true, live?.Phase, live?.DelayMinutes, live?.ActualIn ?? live?.ExpectedIn, live?.Cancelled ?? false,
                        live?.Carrier ?? FlightCodes.CarrierOf(f.Ident), w?.Id);
                })
                // Yesterday's only while it's still flying.
                .Where(l => l.Date >= today || l.Phase is "out" or "air" or "landed").ToList();
            }
            result.Add(new FriendTripsDto(sharer.FriendId, sharer.Name, trips, flights, following.Contains(sharer.FriendId), solo));
        }
        return result.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Follows a friend's flights (L13): a push when each one lands, while they share their flights with you.</summary>
    public async Task<bool> FollowAsync(Guid householdId, Guid friendId, bool on, CancellationToken ct)
    {
        if (!await db.Friends.AnyAsync(f => f.Id == friendId && f.HouseholdId == householdId, ct)) return false;
        var row = await db.FriendFollows.SingleOrDefaultAsync(f => f.HouseholdId == householdId && f.FriendId == friendId, ct);
        if (on && row is null)
            db.FriendFollows.Add(new FriendFollow { Id = Guid.NewGuid(), HouseholdId = householdId, FriendId = friendId, CreatedUtc = clock.GetUtcNow().UtcDateTime });
        else if (!on && row is not null)
            db.FriendFollows.Remove(row);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // ---------------------------------------------------------------- home

    public async Task<FlightsHomeDto> HomeAsync(Guid householdId, CancellationToken ct)
    {
        var trips = (await TripsAsync(householdId, ct)).Where(t => !t.Dropped).ToList();
        var now = await NowLocalAsync(householdId, ct);
        var settings = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(s => s.HouseholdId == householdId, ct);
        var current = trips.FirstOrDefault(t => t.Pairing.Start <= now && now <= t.End);
        var next = trips.FirstOrDefault(t => t.Pairing.Start > now);
        var overnights = await OvernightsByKeyAsync(householdId, trips, ct);
        TripDayDto? today = null;
        if (current is not null && current.Pairing.Days.FirstOrDefault(d => d.Date == DateOnly.FromDateTime(now)) is { } day)
            today = Day(current, day, overnights, await FlownAsync(householdId, day.Date, day.Date, ct), await HomeZoneAsync(householdId, ct));
        int? minutes = next is null ? null : (int)Math.Ceiling((next.Pairing.Start - now).TotalMinutes);
        // With a station set, the train decides when to leave (L10); otherwise your minutes before report.
        var plan = next is null ? null : await commute.PlanAsync(householdId, next.Pairing, ct);
        string? leaveBy = plan?.Out?.LeaveBy
            ?? (next is not null && settings?.LeaveMinutes is { } lm ? next.Pairing.Start.AddMinutes(-lm).ToString("HH:mm", CultureInfo.InvariantCulture) : null);
        var crew = await db.CrewMembers.CountAsync(c => c.HouseholdId == householdId, ct);
        var planes = await PlanesAsync(householdId, ct);
        return new FlightsHomeDto(trips.Count > 0, current is null ? null : Summary(current, now, planes), today, next is null ? null : Summary(next, now, planes), minutes, leaveBy,
            settings?.LeaveMinutes, overnights.Count, crew, plan);
    }

    public async Task<string?> SaveSettingsAsync(Guid householdId, FlightSettingsRequest req, CancellationToken ct)
    {
        if (req.LeaveMinutes is < 0 or > 600) return "Pick from 0 to 600 minutes before report.";
        var s = await db.FlightSettings.SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        if (s is null) db.FlightSettings.Add(s = new FlightSettings { HouseholdId = householdId });
        s.LeaveMinutes = req.LeaveMinutes;
        s.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return null;
    }

    // ---------------------------------------------------------------- trips

    public async Task<List<TripMonthDto>> MonthsAsync(Guid householdId, CancellationToken ct)
    {
        var now = await NowLocalAsync(householdId, ct);
        var planes = await PlanesAsync(householdId, ct);
        return (await TripsAsync(householdId, ct)).GroupBy(t => (t.Year, t.Month)).OrderByDescending(g => g.Key.Year * 12 + g.Key.Month)
            .Select(g => new TripMonthDto(g.Key.Year, g.Key.Month, g.Select(t => Summary(t, now, planes)).ToList())).ToList();
    }

    public async Task<TripDto?> TripAsync(Guid householdId, int year, int month, string key, CancellationToken ct)
    {
        var trips = await TripsAsync(householdId, ct);
        var t = trips.FirstOrDefault(x => x.Year == year && x.Month == month && x.Pairing.Key == key);
        if (t is null) return null;
        var now = await NowLocalAsync(householdId, ct);
        var overnights = await OvernightsByKeyAsync(householdId, trips, ct);
        var flown = await FlownAsync(householdId, t.FirstDay, t.LastDay, ct);
        // The van times you typed for its overnights (L13).
        var vans = await db.VanTimes.AsNoTracking().Where(v => v.HouseholdId == householdId && v.Night >= t.FirstDay && v.Night <= t.LastDay)
            .ToDictionaryAsync(v => v.Night, v => DateTime.SpecifyKind(v.VanUtc, DateTimeKind.Utc), ct);
        var home = await HomeZoneAsync(householdId, ct);
        var days = t.Pairing.Days.Select(d => Day(t, d, overnights, flown, home, vans)).ToList();

        var c = await pay.ContextAsync(householdId, ct);
        var overtime = c.Months.TryGetValue((year, month), out var m) && m.OvertimeKeys.Contains(key);
        // Live (L13): the trip as it flew, from the pay context, with its holding; the schedule's for comparison.
        var scheduled = PayEngine.Trip(t.Pairing, overtime, c.InputOn(t.FirstDay), c.Rules);
        var livePairing = m?.Schedule.Pairings.FirstOrDefault(p => p.Key == key) ?? t.Pairing;
        var holdingMinutes = m?.HoldingByDay?.Where(h => h.Key >= t.FirstDay && h.Key <= t.LastDay).Sum(h => h.Value) ?? 0;
        var tp = PayEngine.Trip(livePairing, overtime, c.InputOn(t.FirstDay), c.Rules) with { HoldingCents = LivePay.Holding(holdingMinutes, c.Rules) };

        var airports = t.Pairing.Days.SelectMany(d => d.Legs).SelectMany(l => new[] { l.Origin, l.Destination })
            .Select(a => a.ToUpperInvariant()).Distinct().Select(Where).ToList();
        return new TripDto(Summary(t, now, await PlanesAsync(householdId, ct)), t.Pairing.BlockMinutes, t.Pairing.TafbMinutes, days, await CrewOnAsync(householdId, t, trips, ct),
            new TripPayDto(tp.CreditCents, tp.OvertimeCents, tp.BoardingCents, tp.PerDiemCents, tp.TotalCents, livePairing.TafbMinutes, c.Rules.PerDiemCentsPerHour,
                PayEngine.AfterTax(tp, c.Rules.Lines, c.Model, c.Stubs.Select(x => x.Stub).MaxBy(x => x.PayDate), c.Profile.FlatNetPercent),
                c.Model is null ? c.Profile.FlatNetPercent : null, tp.TotalCents != scheduled.TotalCents, scheduled.TotalCents, tp.HoldingCents, livePairing.CreditMinutes),
            airports);
    }

    public static AirportDto Where(string code) => Airports.Find(code) is { } a ? new(a.Code, a.Lat, a.Lon, a.City, a.Location) : new(code.ToUpperInvariant(), null, null, null);

    /// <summary>For a trip's legs (L7): the plane and the times as flown, where live flight data followed them.</summary>
    private async Task<Dictionary<(DateOnly, string, string), LegFlownDto>> FlownAsync(Guid householdId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = await db.LegWatches.AsNoTracking().Where(w => w.HouseholdId == householdId && w.Watch == null && w.Date >= from && w.Date <= to).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var home = ScheduleCsvParser.FindZone(await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct)) ?? TimeZoneInfo.Utc;
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        var carriers = await db.CarrierOverrides.AsNoTracking().Where(c => c.HouseholdId == householdId).ToDictionaryAsync(c => c.Flight, c => c.Carrier, ct);
        return rows.ToDictionary(w => (w.Date, w.Flight, w.Origin), w =>
        {
            var d = FlightLiveService.Dto(w, s, home, carriers.GetValueOrDefault(w.Flight));
            return new LegFlownDto(w.Id, d.Tail, d.TailFrom, d.ActualOut, d.ActualIn, d.Ron?.State, d.Aircraft, d.ActualOn, d.Carrier);
        });
    }

    private static TripDayDto Day(FlownTrip t, DutyDay d, Dictionary<(string, string), Overnight> overnights, Dictionary<(DateOnly, string, string), LegFlownDto> flown,
        TimeZoneInfo home, Dictionary<DateOnly, DateTime>? vans = null)
    {
        var legs = d.Legs.Select(l =>
        {
            // Each time is local where it happens: the departure at the origin, the arrival where it lands.
            var dep = At(d.Date, l.Departure, l.Origin, home);
            var arr = At(d.Date, l.Arrival, l.Destination, home);
            if (arr < dep) arr = At(d.Date.AddDays(1), l.Arrival, l.Destination, home);
            if (dep < At(d.Date, d.Report, d.Legs[0].Origin, home)) (dep, arr) = (dep.AddDays(1), arr.AddDays(1));
            return new LegDto(l.Seq, l.Flight, l.Origin, l.Destination, l.Departure.ToString("HH:mm", CultureInfo.InvariantCulture),
                l.Arrival.ToString("HH:mm", CultureInfo.InvariantCulture), l.BlockMinutes, l.Deadhead, l.Tail, l.TurnMinutes, l.OwnType ? Known(FlightCodes.AircraftName(l.Aircraft)) : null,
                l.Origin == l.Destination ? null : Airports.Miles(l.Origin, l.Destination),
                flown.GetValueOrDefault((d.Date, l.Flight, l.Origin.ToUpperInvariant())), dep, arr);
        }).ToList();
        var (reportUtc, releaseUtc) = WindowUtc(d, home);
        OvernightRefDto? night = null;
        if (t.Nights.FirstOrDefault(n => n.Night == d.Date) is { Airport: not null } n && overnights.TryGetValue((n.Airport, Cut(n.Hotel, 60)), out var o))
            night = new OvernightRefDto(o.Id, n.Airport, Airports.Find(n.Airport)?.City, n.Hotel.Length > 0 ? n.Hotel : null, n.Layover, n.Night,
                vans is not null && vans.TryGetValue(n.Night, out var van) ? van : null);
        return new TripDayDto(d.Date, d.Report.ToString("HH:mm", CultureInfo.InvariantCulture), d.Release.ToString("HH:mm", CultureInfo.InvariantCulture),
            d.DutyMinutes, d.BlockMinutes, d.CreditMinutes, legs, night, d.IsHotelDay, reportUtc, releaseUtc);
    }

    // ---------------------------------------------------------------- crew (owner-only, DECISIONS.md 390)

    /// <summary>
    /// Saves a month's crew from its import (plan D1): the month's seats are replaced, and each name is matched to someone
    /// you've flown with before by its keyed hash, or added, sealed. Nothing here is logged.
    /// </summary>
    /// <summary>
    /// Sets the aircraft for every leg you work on a trip (L13), as that leg's own planned type, until its planes are known
    /// from the FAA registry: saved in the month's schedule, so a new text export keeps it, and a later CSV for the month
    /// replaces it. Its legs' live rows take the type now.
    /// </summary>
    /// <returns>Null when the trip isn't found; false when the type isn't one you can set.</returns>
    public async Task<bool?> SetTripAircraftAsync(Guid householdId, int year, int month, string key, string? type, CancellationToken ct)
    {
        type = FlightCodes.AircraftName(type);
        if (type is null || !FlightCodes.AircraftTypes.Contains(type)) return false;
        var m = await db.ScheduleMonths.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Year == year && x.Month == month, ct);
        if (m is null) return null;
        var parsed = PaydayService.Input(m).Schedule;
        if (parsed.Pairings.FirstOrDefault(p => p.Key == key) is not { } pairing) return null;
        var set = pairing with
        {
            Days = pairing.Days.Select(d => d with { Legs = d.Legs.Select(l => l.Deadhead ? l : l with { Aircraft = type, OwnType = true }).ToList() }).ToList(),
        };
        m.Json = System.Text.Json.JsonSerializer.Serialize(parsed with { Pairings = parsed.Pairings.Select(p => p.Key == key ? set : p).ToList() }, PaydayService.Json);
        var legs = set.Days.SelectMany(d => d.Legs.Select(l => (d.Date, Leg: l))).ToList();
        var (first, last) = (set.Days[0].Date, set.Days[^1].Date);
        foreach (var w in await db.LegWatches.Where(w => w.HouseholdId == householdId && !w.Personal && w.Watch == null && w.Date >= first && w.Date <= last).ToListAsync(ct))
            if (legs.Any(x => x.Date == w.Date && !x.Leg.Deadhead && x.Leg.Flight == w.Flight && x.Leg.Origin.Equals(w.Origin, StringComparison.OrdinalIgnoreCase)))
                w.ScheduleAircraft = type;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task SaveCrewAsync(Guid householdId, ParsedSchedule parsed, CancellationToken ct)
    {
        await db.TripCrewSeats.Where(s => s.HouseholdId == householdId && s.Year == parsed.Year && s.Month == parsed.Month).ExecuteDeleteAsync(ct);
        if (parsed.Crew.Count == 0) return;
        var members = await db.CrewMembers.Where(c => c.HouseholdId == householdId).ToListAsync(ct);
        var byKey = members.ToDictionary(c => c.NameKey);
        // A name merged into someone else (L6) means them.
        foreach (var a in await db.CrewAliases.AsNoTracking().Where(a => a.HouseholdId == householdId).ToListAsync(ct))
            if (members.FirstOrDefault(m => m.Id == a.CrewMemberId) is { } same) byKey.TryAdd(a.NameKey, same);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var trip in parsed.Crew.Where(c => parsed.Pairings.Any(p => p.Key == c.PairingKey)))
            foreach (var person in trip.Seats.GroupBy(s => CrewNames.Normal(s.Name)))
            {
                var nameKey = secrets.Fingerprint(person.Key);
                if (!byKey.TryGetValue(nameKey, out var member))
                {
                    member = new CrewMember { Id = Guid.NewGuid(), HouseholdId = householdId, NameEncrypted = secrets.Encrypt(person.First().Name), NameKey = nameKey, CreatedUtc = now };
                    db.CrewMembers.Add(member);
                    byKey[nameKey] = member;
                }
                foreach (var seat in person.GroupBy(s => s.Position))
                    db.TripCrewSeats.Add(new TripCrewSeat
                    {
                        Id = Guid.NewGuid(), HouseholdId = householdId, Year = parsed.Year, Month = parsed.Month, PairingKey = trip.PairingKey,
                        CrewMemberId = member.Id, Position = seat.Key, Legs = string.Join(',', seat.Select(s => s.LegSeq).Distinct().Order()),
                    });
            }
        await db.SaveChangesAsync(ct);
    }

    public Task ForgetCrewAsync(Guid householdId, int year, int month, CancellationToken ct) =>
        db.TripCrewSeats.Where(s => s.HouseholdId == householdId && s.Year == year && s.Month == month).ExecuteDeleteAsync(ct);

    internal async Task<Dictionary<Guid, string>> NamesAsync(Guid householdId, IEnumerable<Guid>? only, CancellationToken ct)
    {
        var q = db.CrewMembers.AsNoTracking().Where(c => c.HouseholdId == householdId);
        if (only is not null)
        {
            var ids = only.ToList();
            q = q.Where(c => ids.Contains(c.Id));
        }
        return (await q.ToListAsync(ct)).ToDictionary(c => c.Id, c => secrets.Decrypt(c.NameEncrypted));
    }

    /// <summary>Who's on a trip, each with your review from this trip and your latest from an earlier one.</summary>
    internal async Task<List<TripCrewDto>> CrewOnAsync(Guid householdId, FlownTrip trip, IReadOnlyList<FlownTrip> trips, CancellationToken ct)
    {
        var (year, month, key) = (trip.Year, trip.Month, trip.Pairing.Key);
        var seats = await db.TripCrewSeats.AsNoTracking().Where(s => s.HouseholdId == householdId && s.Year == year && s.Month == month && s.PairingKey == key).ToListAsync(ct);
        if (seats.Count == 0) return [];
        var ids = seats.Select(s => s.CrewMemberId).Distinct().ToList();
        var names = await NamesAsync(householdId, ids, ct);
        var together = await db.TripCrewSeats.AsNoTracking().Where(s => s.HouseholdId == householdId && ids.Contains(s.CrewMemberId))
            .Select(s => new { s.CrewMemberId, s.Year, s.Month, s.PairingKey }).Distinct().GroupBy(s => s.CrewMemberId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var reviews = await ReviewsAsync(householdId, ids, trips, ct);
        CrewReviewDto? Mine(Guid id) => reviews.FirstOrDefault(r => r.MemberId == id && r.Review.Year == year && r.Review.Month == month && r.Review.Key == key)?.Review;
        CrewReviewDto? Past(Guid id) => reviews.Where(r => r.MemberId == id && !r.Review.Skipped && r.Order < trip.FirstDay).MaxBy(r => r.Order)?.Review;
        return seats.OrderBy(s => PositionOrder(s.Position)).ThenBy(s => s.Legs)
            .Select(s => new TripCrewDto(s.CrewMemberId, names.GetValueOrDefault(s.CrewMemberId, "?"), s.Position, s.Legs, together.GetValueOrDefault(s.CrewMemberId),
                Mine(s.CrewMemberId), Past(s.CrewMemberId))).ToList();
    }

    /// <summary>A review, opened, with whose it is and the day its trip started (for ordering).</summary>
    internal sealed record OpenReview(Guid MemberId, CrewReviewDto Review, DateOnly Order);

    /// <summary>Your reviews of these people (all, when null), opened. A trip no longer in your schedules keeps its review, ordered by its month.</summary>
    internal async Task<List<OpenReview>> ReviewsAsync(Guid householdId, IEnumerable<Guid>? only, IReadOnlyList<FlownTrip> trips, CancellationToken ct)
    {
        var q = db.CrewReviews.AsNoTracking().Where(r => r.HouseholdId == householdId);
        if (only is not null)
        {
            var ids = only.ToList();
            q = q.Where(r => ids.Contains(r.CrewMemberId));
        }
        var byKey = trips.ToDictionary(t => (t.Year, t.Month, t.Pairing.Key));
        return (await q.ToListAsync(ct)).Select(r =>
        {
            var t = byKey.GetValueOrDefault((r.Year, r.Month, r.PairingKey));
            return new OpenReview(r.CrewMemberId, Open(r, t), t?.FirstDay ?? new DateOnly(r.Year, r.Month, 1));
        }).ToList();
    }

    internal CrewReviewDto Open(CrewReview r, FlownTrip? t)
    {
        var content = r.ContentEncrypted is { } sealedText ? CrewReviewService.Unseal(secrets.Decrypt(sealedText)) : new ReviewContent([], null);
        return new CrewReviewDto(r.Year, r.Month, r.PairingKey, t?.Pairing.Code ?? r.PairingKey.Split(' ')[0], t?.FirstDay, content.Tags, content.Notes, r.Rating, r.Skipped);
    }

    public static int PositionOrder(string p) => p switch { "CA" => 0, "FO" => 1, "FA" => 2, "FF" => 3, _ => 4 };

    public async Task<List<CrewListItemDto>> CrewAsync(Guid householdId, CancellationToken ct)
    {
        var trips = (await TripsAsync(householdId, ct)).ToDictionary(t => (t.Year, t.Month, t.Pairing.Key));
        var seats = await db.TripCrewSeats.AsNoTracking().Where(s => s.HouseholdId == householdId).ToListAsync(ct);
        var names = await NamesAsync(householdId, null, ct);
        var today = DateOnly.FromDateTime(await NowLocalAsync(householdId, ct));
        var reviews = (await ReviewsAsync(householdId, null, trips.Values.ToList(), ct)).Where(r => !r.Review.Skipped).ToLookup(r => r.MemberId);
        return seats.GroupBy(s => s.CrewMemberId).Where(g => names.ContainsKey(g.Key)).Select(g =>
        {
            var latest = reviews[g.Key].OrderByDescending(r => r.Order).ToList();
            var days = g.Select(s => trips.GetValueOrDefault((s.Year, s.Month, s.PairingKey))).Where(t => t is not null).Select(t => t!).DistinctBy(t => (t.Year, t.Month, t.Pairing.Key)).ToList();
            return new CrewListItemDto(g.Key, names[g.Key], string.Join(", ", g.Select(s => s.Position).Distinct().OrderBy(PositionOrder)), days.Count,
                days.Where(t => t.FirstDay <= today).Select(t => (DateOnly?)t.LastDay).Max(), days.Where(t => t.FirstDay > today).Select(t => (DateOnly?)t.FirstDay).Min(),
                latest.FirstOrDefault(r => r.Review.Tags.Count > 0)?.Review.Tags ?? [], latest.FirstOrDefault(r => r.Review.Rating is not null)?.Review.Rating);
        }).OrderByDescending(c => c.Trips).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<CrewDetailDto?> CrewMemberAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var names = await NamesAsync(householdId, [id], ct);
        if (!names.TryGetValue(id, out var name)) return null;
        var all = await TripsAsync(householdId, ct);
        var trips = all.ToDictionary(t => (t.Year, t.Month, t.Pairing.Key));
        var seats = await db.TripCrewSeats.AsNoTracking().Where(s => s.HouseholdId == householdId && s.CrewMemberId == id).ToListAsync(ct);
        var reviews = await ReviewsAsync(householdId, [id], all, ct);
        var list = seats.Select(s => (s, t: trips.GetValueOrDefault((s.Year, s.Month, s.PairingKey)))).Where(x => x.t is not null)
            .DistinctBy(x => (x.s.Year, x.s.Month, x.s.PairingKey))
            .Select(x => new CrewTripDto(x.s.Year, x.s.Month, x.s.PairingKey, x.t!.Pairing.Code, x.t.FirstDay, x.t.LastDay, x.s.Position, x.s.Legs,
                reviews.FirstOrDefault(r => r.Review.Year == x.s.Year && r.Review.Month == x.s.Month && r.Review.Key == x.s.PairingKey)?.Review))
            .OrderByDescending(x => x.FirstDay).ToList();
        return new CrewDetailDto(id, name, list);
    }

    // ---------------------------------------------------------------- overnights (DECISIONS.md 391)

    /// <summary>Every overnight in your schedules has its page: one per airport and hotel, made the first time it shows up.</summary>
    public async Task<Dictionary<(string, string), Overnight>> OvernightsByKeyAsync(Guid householdId, IReadOnlyList<FlownTrip> trips, CancellationToken ct)
    {
        var existing = await db.Overnights.Where(o => o.HouseholdId == householdId).ToListAsync(ct);
        var map = existing.ToDictionary(o => (o.Airport, o.Hotel));
        var added = false;
        foreach (var (airport, hotel) in trips.Where(t => !t.Dropped).SelectMany(t => t.Nights).Select(n => (n.Airport, Hotel: Cut(n.Hotel, 60))).Distinct())
        {
            if (map.ContainsKey((airport, hotel))) continue;
            var o = new Overnight { Id = Guid.NewGuid(), HouseholdId = householdId, Airport = Cut(airport, 4), Hotel = hotel, UpdatedUtc = clock.GetUtcNow().UtcDateTime };
            db.Overnights.Add(o);
            map[(airport, hotel)] = o;
            added = true;
        }
        if (added) await db.SaveChangesAsync(ct);
        return map;
    }

    private static string Cut(string s, int n) => s.Length <= n ? s : s[..n];

    /// <summary>
    /// The hotel's spot, gym and pool from OpenStreetMap (L13), the first time an overnight is shown: once, found or not.
    /// What you've set stays; only an empty spot, gym or pool is filled.
    /// </summary>
    private async Task LookUpAsync(Overnight o, CancellationToken ct)
    {
        if (o.LookedUpUtc is not null || o.Hotel.Length == 0 || Airports.Find(o.Airport) is not { } airport) return;
        o.LookedUpUtc = clock.GetUtcNow().UtcDateTime;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(8));
            if (await hotels.FindAsync(o.Hotel, airport.Lat, airport.Lon, limit.Token) is { } found)
            {
                if (o.Lat is null) (o.Lat, o.Lon) = (found.Lat, found.Lon);
                if (o.Gym is null && found.Amenities.Contains("gym")) o.Gym = "yes";
                if (o.Pool is null && found.Amenities.Contains("pool")) o.Pool = "yes";
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.LogInformation("A hotel lookup didn't answer: {Error}", ex.GetType().Name);
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<OvernightListItemDto>> OvernightsAsync(Guid householdId, CancellationToken ct)
    {
        var trips = await TripsAsync(householdId, ct);
        var map = await OvernightsByKeyAsync(householdId, trips, ct);
        var today = DateOnly.FromDateTime(await NowLocalAsync(householdId, ct));
        var places = await db.OvernightPlaces.AsNoTracking().Where(p => p.HouseholdId == householdId).GroupBy(p => p.OvernightId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var nights = trips.Where(t => !t.Dropped).SelectMany(t => t.Nights).ToList();
        return map.Values.Select(o => Item(o, nights, today, places.GetValueOrDefault(o.Id)))
            .OrderByDescending(o => o.Next is not null).ThenBy(o => o.Next).ThenByDescending(o => o.Last).ThenBy(o => o.Airport).ToList();
    }

    private static OvernightListItemDto Item(Overnight o, IEnumerable<(DateOnly Night, string Airport, string Hotel, int? Layover)> nights, DateOnly today, int places)
    {
        var here = nights.Where(n => n.Airport == o.Airport && Cut(n.Hotel, 60) == o.Hotel).Select(n => n.Night).ToList();
        return new OvernightListItemDto(o.Id, o.Airport, Airports.Find(o.Airport)?.City, o.Hotel.Length > 0 ? o.Hotel : null, here.Count(d => d < today),
            here.Where(d => d < today).Select(d => (DateOnly?)d).Max(), here.Where(d => d >= today).Select(d => (DateOnly?)d).Min(), places);
    }

    public async Task<OvernightDto?> OvernightAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var trips = await TripsAsync(householdId, ct);
        var map = await OvernightsByKeyAsync(householdId, trips, ct);
        var o = map.Values.FirstOrDefault(x => x.Id == id);
        if (o is null) return null;
        await LookUpAsync(o, ct);
        var places = await db.OvernightPlaces.AsNoTracking().Where(p => p.HouseholdId == householdId && p.OvernightId == id).OrderBy(p => p.CreatedUtc).ToListAsync(ct);
        return new OvernightDto(o.Id, o.Airport, Airports.Find(o.Airport)?.City, o.Hotel.Length > 0 ? o.Hotel : null, o.Rating, o.HotelPhone, o.Breakfast,
            o.BreakfastTimes, o.BreakfastRating, o.ShuttleBy, o.ShuttleName, o.ShuttlePhone, o.Microwave, o.MicrowaveWhere, o.Fridge, o.Gym, o.GymEquipment, o.Pool, o.Notes, o.Lat, o.Lon, Where(o.Airport),
            places.Select(Place).ToList());
    }

    /// <summary>What the hotel has, short, for the overnight on Flights' home: "Free breakfast", "Gym", "Microwave in room".</summary>
    public static List<string> Has(Overnight o)
    {
        var list = new List<string>();
        if (o.Breakfast is "free" or "paid")
            list.Add((o.Breakfast == "free" ? "Free breakfast" : "Paid breakfast") + (o.BreakfastTimes is { } times ? $" {times}" : ""));
        if (o.Microwave == "room") list.Add("Microwave in room");
        else if (o.Microwave == "hotel") list.Add(o.MicrowaveWhere is { } where ? $"Microwave: {where}" : "Microwave in hotel");
        if (o.Fridge == "room") list.Add("Fridge in room");
        if (o.Gym == "yes") list.Add("Gym");
        if (o.Pool == "yes") list.Add("Pool");
        return list;
    }

    private static PlaceDto Place(OvernightPlace p) => new(p.Id, p.Name, p.Notes, p.Lat, p.Lon);

    private static string? Spot(double? lat, double? lon) =>
        (lat is null) != (lon is null) ? "Give both a latitude and a longitude, or neither."
        : lat is < -90 or > 90 || lon is < -180 or > 180 ? "That spot isn't on the map."
        : null;

    private static string? Text(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();

    public async Task<(bool Found, string? Problem)> UpdateOvernightAsync(Guid householdId, Guid id, OvernightRequest req, CancellationToken ct)
    {
        var o = await db.Overnights.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (o is null) return (false, null);
        if (Spot(req.Lat, req.Lon) is { } bad) return (true, bad);
        if (req.Rating is < 1 or > 5 || req.BreakfastRating is < 1 or > 5) return (true, "Rate it from 1 to 5 stars.");
        static bool Bad(string? v, string[] allowed) => v is not null && !allowed.Contains(v);
        if (Bad(req.Breakfast, BreakfastValues) || Bad(req.ShuttleBy, ShuttleValues) || Bad(req.Microwave, MicrowaveValues) || Bad(req.Fridge, FridgeValues) || Bad(req.Gym, HasValues) || Bad(req.Pool, HasValues))
            return (true, "That choice isn't one of the options.");
        o.Rating = req.Rating;
        // A detail only goes with its choice: no breakfast has no times or rating, a hotel-run shuttle no company, no gym no equipment.
        o.HotelPhone = Text(req.HotelPhone, 30);
        var breakfast = req.Breakfast is "free" or "paid";
        (o.Breakfast, o.BreakfastTimes, o.BreakfastRating) = (req.Breakfast, breakfast ? Text(req.BreakfastTimes, 60) : null, breakfast ? req.BreakfastRating : null);
        o.ShuttleBy = req.ShuttleBy;
        (o.ShuttleName, o.ShuttlePhone) = req.ShuttleBy == "third" ? (Text(req.ShuttleName, 60), Text(req.ShuttlePhone, 30)) : (null, null);
        (o.Microwave, o.MicrowaveWhere) = (req.Microwave, req.Microwave == "hotel" ? Text(req.MicrowaveWhere, 100) : null);
        o.Fridge = req.Fridge;
        (o.Gym, o.GymEquipment) = (req.Gym, req.Gym == "yes" ? Text(req.GymEquipment, 300) : null);
        o.Pool = req.Pool;
        o.Notes = Text(req.Notes, 2000);
        (o.Lat, o.Lon) = (req.Lat, req.Lon);
        o.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    /// <summary>Pins the hotel where you are (DECISIONS.md 455): only its spot on the map changes.</summary>
    public async Task<(bool Found, string? Problem)> PinOvernightAsync(Guid householdId, Guid id, PinRequest req, CancellationToken ct)
    {
        var o = await db.Overnights.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (o is null) return (false, null);
        if (req.Lat is null || req.Lon is null || Spot(req.Lat, req.Lon) is not null) return (true, "That location can't be used.");
        (o.Lat, o.Lon) = (Math.Round(req.Lat.Value, 5), Math.Round(req.Lon.Value, 5));
        o.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    private static string? Check(PlaceRequest req) =>
        string.IsNullOrWhiteSpace(req.Name) ? "Give the place a name."
        : Spot(req.Lat, req.Lon);

    public async Task<(PlaceDto? Place, string? Problem)> AddPlaceAsync(Guid householdId, Guid overnightId, PlaceRequest req, CancellationToken ct)
    {
        if (!await db.Overnights.AnyAsync(o => o.HouseholdId == householdId && o.Id == overnightId, ct)) return (null, null);
        if (Check(req) is { } bad) return (null, bad);
        var p = new OvernightPlace
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, OvernightId = overnightId, Name = Text(req.Name, 80)!, Kind = "other", Notes = Text(req.Notes, 1000),
            Lat = req.Lat, Lon = req.Lon, CreatedUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.OvernightPlaces.Add(p);
        await db.SaveChangesAsync(ct);
        return (Place(p), null);
    }

    public async Task<(PlaceDto? Place, string? Problem)> UpdatePlaceAsync(Guid householdId, Guid id, PlaceRequest req, CancellationToken ct)
    {
        var p = await db.OvernightPlaces.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (p is null) return (null, null);
        if (Check(req) is { } bad) return (null, bad);
        (p.Name, p.Notes, p.Lat, p.Lon) = (Text(req.Name, 80)!, Text(req.Notes, 1000), req.Lat, req.Lon);
        await db.SaveChangesAsync(ct);
        return (Place(p), null);
    }

    public async Task<bool> DeletePlaceAsync(Guid householdId, Guid id, CancellationToken ct) =>
        await db.OvernightPlaces.Where(x => x.HouseholdId == householdId && x.Id == id).ExecuteDeleteAsync(ct) > 0;
}
