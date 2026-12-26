using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

/// <summary>A friend's card in the Now section (DECISIONS.md 465): their trip happening now, or one of their own flights.</summary>
/// <param name="Kind">"trip" or "flight".</param>
/// <param name="State">"flight", "overnight", "summary", or "trip" (their trips shared without their flights: no detail).</param>
/// <param name="Leg">The flight they're on or the next one, from their own live data, with their friend id for its page.</param>
/// <param name="NextFlightUtc">On an overnight: when their next flight leaves.</param>
public sealed record FriendNowDto(Guid FriendId, string Name, string Kind, string State, DateOnly FirstDay, DateOnly LastDay, string? Aircraft,
    IReadOnlyList<TripStepDto> Steps, LegLiveDto? Leg, string? OvernightCity, DateTime? NextFlightUtc, string? NextFlight, FriendDoneDto? Done, DateTime? EndUtc);

/// <summary>A friend's trip just finished: what it came to, never their pay.</summary>
public sealed record FriendDoneDto(int Flights, int BlockMinutes, int TafbMinutes, int Nights);

/// <summary>The Now section's other cards (DECISIONS.md 465): your own flights, your friends' trips and flights, and the flights you track.</summary>
public sealed record NowCardsDto(IReadOnlyList<LegLiveDto> Flights, IReadOnlyList<FriendNowDto> Friends, IReadOnlyList<LegLiveDto> Tracked);

public sealed partial class FlightsService
{
    /// <summary>
    /// Whether a flight's card shows now: from 3 hours before it leaves (sooner once the plane coming in for it is in the
    /// air) until 6 hours after it's in at the gate.
    /// </summary>
    public static bool Showing(LegWatch w, TimeZoneInfo home, DateTime nowUtc)
    {
        var dep = FlightWatchService.DepartureUtc(w, home);
        var start = dep.AddHours(-FlightSoonHours);
        if (w.InboundActualOffUtc is { } off && off < start && w.InboundActualInUtc is null && off > dep.AddHours(-12)) start = off;
        var end = (w.Cancelled ? dep : FlightWatchService.ArrivalUtc(w, home)).AddHours(FlightDoneHours);
        return nowUtc >= start && nowUtc <= end;
    }

    public async Task<NowCardsDto> NowCardsAsync(Guid householdId, CancellationToken ct)
    {
        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var zone = await HomeZoneAsync(householdId, ct);
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        var carriers = await CarriersAsync(householdId, ct);
        var near = DateOnly.FromDateTime(nowUtc).AddDays(-2);
        var rows = await db.LegWatches.AsNoTracking()
            .Where(w => w.HouseholdId == householdId && w.Date >= near && (w.Personal && w.Watch != "search" && w.Watch != "track" || w.Watch == "track")).ToListAsync(ct);
        List<LegLiveDto> Cards(IEnumerable<LegWatch> list) => list.Where(w => Showing(w, zone, nowUtc)).OrderBy(w => FlightWatchService.DepartureUtc(w, zone))
            .Select(w => FlightLiveService.Dto(w, s, zone, carriers.GetValueOrDefault(w.Flight))).ToList();
        return new NowCardsDto(Cards(rows.Where(w => w.Personal && w.Watch != "track")), await FriendCardsAsync(householdId, nowUtc, ct), Cards(rows.Where(w => w.Watch == "track")));
    }

    /// <summary>
    /// Friends' cards (DECISIONS.md 465), through the one sharing filter: each trip happening now (their flights, overnights and
    /// a summary for 12 hours after their last flight is in; no commute, never pay), then their own flights. Their trip number
    /// isn't shared, so a card is titled by their name.
    /// </summary>
    private async Task<List<FriendNowDto>> FriendCardsAsync(Guid householdId, DateTime nowUtc, CancellationToken ct)
    {
        var cards = new List<FriendNowDto>();
        var flightsFrom = (await Shared.SharingService.SharedWithAsync(db, householdId, "flightslive", ct)).Select(x => x.HouseholdId).ToHashSet();
        var sharers = (await Shared.SharingService.SharedWithAsync(db, householdId, "flights", ct)).DistinctBy(x => x.HouseholdId)
            .Concat((await Shared.SharingService.SharedWithAsync(db, householdId, "flightslive", ct)).DistinctBy(x => x.HouseholdId))
            .DistinctBy(x => x.HouseholdId).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var solo = new List<FriendNowDto>();
        foreach (var f in sharers)
        {
            var zone = await HomeZoneAsync(f.HouseholdId, ct);
            var live = flightsFrom.Contains(f.HouseholdId);
            var carriers = await CarriersAsync(f.HouseholdId, ct);
            var trips = (await TripsAsync(f.HouseholdId, ct)).Where(t => !t.Dropped && t.Worked.Count > 0).ToList();
            var tripsShared = (await Shared.SharingService.SharedWithAsync(db, householdId, "flights", ct)).Any(x => x.HouseholdId == f.HouseholdId);
            if (tripsShared)
            {
                var planes = await PlanesAsync(f.HouseholdId, ct);
                foreach (var t in trips)
                {
                    var report = WindowUtc(t.Worked[0], zone).Report;
                    var lastRelease = WindowUtc(t.Worked[^1], zone).Release;
                    if (nowUtc < report || nowUtc > lastRelease.AddHours(FriendDoneHours + 6)) continue;
                    var aircraft = Summary(t, await NowLocalAsync(f.HouseholdId, ct), planes).Aircraft?.FirstOrDefault();
                    if (!live)
                    {
                        if (nowUtc <= lastRelease)
                            cards.Add(new FriendNowDto(f.FriendId, f.Name, "trip", "trip", t.FirstDay, t.LastDay, aircraft, [], null, null, null, null, null, lastRelease));
                        continue;
                    }
                    var days = Times(t, zone, await WatchesAsync(f.HouseholdId, t, ct));
                    var x = new TripWindow(t, days, report, report, days.Skip(1).Select(d => d.ReportUtc).ToList(), days[^1].LastInUtc, null);
                    var steps = Steps(x, nowUtc, carriers, commutes: false);
                    var card = FriendState(f, t, x, nowUtc, zone, aircraft, steps, carriers);
                    if (card is not null) cards.Add(card);
                }
            }
            if (!live) continue;
            // Their own flights (personal), while each one's card shows.
            var near = DateOnly.FromDateTime(nowUtc).AddDays(-2);
            var mine = await db.LegWatches.AsNoTracking().Where(w => w.HouseholdId == f.HouseholdId && w.Personal && w.Watch != "search" && w.Watch != "track" && w.Date >= near)
                .ToListAsync(ct);
            solo.AddRange(mine.Where(w => Showing(w, zone, nowUtc)).OrderBy(w => FlightWatchService.DepartureUtc(w, zone)).Select(w =>
                new FriendNowDto(f.FriendId, f.Name, "flight", "flight", w.Date, w.Date, w.AircraftType, [], FriendLeg(w, zone, carriers), null, null, null, null, null)));
        }
        return [.. cards, .. solo];
    }

    /// <summary>A friend's leg as its card shows it: their live data, without their RON checklist.</summary>
    private static LegLiveDto FriendLeg(LegWatch w, TimeZoneInfo zone, Dictionary<string, string> carriers) =>
        FlightLiveService.Dto(w, null, zone, carriers.GetValueOrDefault(w.Flight)) with { Ron = null, Watch = null };

    private static FriendNowDto? FriendState(Shared.SharedFrom f, FlownTrip t, TripWindow x, DateTime nowUtc, TimeZoneInfo zone, string? aircraft,
        List<TripStepDto> steps, Dictionary<string, string> carriers)
    {
        var days = x.Days;
        var end = days[^1].LastInUtc;
        FriendNowDto Card(string state, LegLiveDto? leg = null, string? city = null, DateTime? nextUtc = null, string? next = null, FriendDoneDto? done = null) =>
            new(f.FriendId, f.Name, "trip", state, t.FirstDay, t.LastDay, aircraft, steps, leg, city, nextUtc, next, done, end);
        for (var i = 0; i < days.Count; i++)
        {
            var d = days[i];
            if (nowUtc >= d.ReportUtc && nowUtc <= d.LastInUtc)
            {
                var leg = d.Legs.FirstOrDefault(l => !l.Done(nowUtc)) ?? d.Legs.LastOrDefault();
                return Card("flight", leg?.Watch is { } w ? FriendLeg(w, zone, carriers) : null);
            }
            if (i < days.Count - 1 && nowUtc > d.LastInUtc && nowUtc < days[i + 1].ReportUtc)
            {
                var airport = t.Nights.FirstOrDefault(n => n.Night == d.Day.Date).Airport ?? d.Legs.LastOrDefault()?.Leg.Destination.ToUpperInvariant() ?? "";
                var first = days[i + 1].Legs.FirstOrDefault();
                return Card("overnight", city: Airports.Find(airport)?.City ?? airport, nextUtc: first?.StartUtc,
                    next: first is null ? null : FlightCodes.Code(first.Leg.Flight, carriers.GetValueOrDefault(first.Leg.Flight) ?? first.Watch?.SoldAs));
            }
        }
        if (nowUtc > end && nowUtc <= end.AddHours(FriendDoneHours))
            return Card("summary", done: new FriendDoneDto(t.Pairing.Days.Sum(d => d.Legs.Count(l => !l.Deadhead)), t.Pairing.BlockMinutes, t.Pairing.TafbMinutes, t.Nights.Count()));
        return null;
    }

    /// <summary>The household that shares its flights with you as this friend, or null when they don't.</summary>
    public async Task<Guid?> FlightsSharerAsync(Guid householdId, Guid friendId, CancellationToken ct) =>
        (await Shared.SharingService.SharedWithAsync(db, householdId, "flightslive", ct)).FirstOrDefault(x => x.FriendId == friendId)?.HouseholdId;
}
