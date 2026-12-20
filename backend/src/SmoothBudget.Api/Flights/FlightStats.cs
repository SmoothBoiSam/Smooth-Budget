using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

public sealed record CountDto(string Label, int Count);
public sealed record AirportVisitDto(string Code, string? City, double? Lat, double? Lon, int Visits, DateOnly First, DateOnly Last);
public sealed record RouteDto(string From, string To, int Times, int? Miles);
public sealed record MonthStatDto(int Year, int Month, int Flights, int BlockMinutes, int CreditMinutes, int DutyDays, int DaysAway);
public sealed record FlightRefDto(string Flight, string Origin, string Destination, DateOnly Date, int BlockMinutes, int Miles);
public sealed record DutyRefDto(DateOnly Date, int DutyMinutes, string Code);
/// <param name="Range">"month" (this month), "year" (this year), "12m" (the last 12 months) or "all".</param>
public sealed record StatsDto(
    string Range, DateOnly? From, DateOnly To, int Trips, int Flights, int Deadheads, int BlockMinutes, int CreditMinutes, int DutyDays, int DaysAway,
    int Miles, IReadOnlyList<MonthStatDto> Months, IReadOnlyList<CountDto> Aircraft, IReadOnlyList<CountDto> Tails, IReadOnlyList<AirportVisitDto> Airports,
    IReadOnlyList<CountDto> OvernightCities, IReadOnlyList<CountDto> OvernightHotels, IReadOnlyList<RouteDto> Routes, FlightRefDto? Longest,
    FlightRefDto? Shortest, DutyRefDto? LongestDuty, IReadOnlyList<CountDto> Crew, PersonalTravelDto? Personal = null);
/// <summary>Your personal flights in the range (L13): kept apart from your work stats.</summary>
public sealed record PersonalTravelDto(int Flights, int Miles);

/// <summary>
/// Flights' Stats (plan 5.4, DECISIONS.md 393): worked out from every imported month, counting only what has happened (a
/// leg once it has landed) and leaving out dropped trips. Nothing is typed in, so it's current after every upload. The
/// crew you've flown with most is owner-only, like all crew data.
/// </summary>
public sealed class FlightStatsService(FlightsService flights, AppDbContext db)
{
    public static readonly string[] Ranges = ["month", "year", "12m", "all"];

    public async Task<StatsDto> StatsAsync(Guid householdId, string range, CancellationToken ct)
    {
        var now = await flights.NowLocalAsync(householdId, ct);
        var today = DateOnly.FromDateTime(now);
        DateOnly? from = range switch
        {
            "month" => new DateOnly(today.Year, today.Month, 1),
            "year" => new DateOnly(today.Year, 1, 1),
            "12m" => today.AddMonths(-12).AddDays(1),
            _ => null,
        };
        bool In(DateOnly d) => (from is null || d >= from) && d <= today;
        var trips = (await flights.TripsAsync(householdId, ct)).Where(t => !t.Dropped && t.Pairing.Start <= now).ToList();

        // Each leg that has landed, on its duty day (an arrival before its departure is the next morning).
        bool Landed(DateOnly d, Core.Pay.ScheduleLeg l) =>
            d < today || (d == today && l.Arrival >= l.Departure && now.TimeOfDay >= l.Arrival.ToTimeSpan());
        var legs = trips.SelectMany(t => t.Pairing.Days.SelectMany(d => d.Legs
                .Where(l => l.Flight.Length > 0 && l.Flight.All(char.IsAsciiDigit) && In(d.Date) && Landed(d.Date, l))
                .Select(l => (Trip: t, Day: d, Leg: l, Miles: Airports.Miles(l.Origin, l.Destination)))))
            .ToList();
        // Each leg's plane, by the FAA registry where it was watched; else its own planned type (L13).
        var planes = await flights.PlanesAsync(householdId, ct);
        // A duty day once it's released.
        var days = trips.SelectMany(t => t.Pairing.Days
            .Where(d => d.Legs.Count > 0 && In(d.Date) && (d.Date < today || now.TimeOfDay >= d.Release.ToTimeSpan()))
            .Select(d => (Trip: t, Day: d))).ToList();
        int Credit(IEnumerable<(FlownTrip Trip, Core.Pay.DutyDay Day)> ds) =>
            ds.Sum(x => x.Day.CreditMinutes) + ds.Select(x => x.Trip).Distinct().Where(t => t.End <= now && In(t.LastDay)).Sum(t => t.Pairing.CreditMinutes - t.Pairing.DayCreditSum);
        var away = trips.SelectMany(t => Enumerable.Range(0, t.LastDay.DayNumber - t.FirstDay.DayNumber + 1).Select(i => t.FirstDay.AddDays(i)))
            .Where(In).Distinct().ToList();
        var nights = trips.SelectMany(t => t.Nights).Where(n => In(n.Night)).ToList();

        var months = legs.Select(l => (l.Day.Date.Year, l.Day.Date.Month)).Concat(away.Select(d => (d.Year, d.Month))).Distinct()
            .OrderBy(m => m.Year * 12 + m.Month)
            .Select(m =>
            {
                bool Of(DateOnly d) => d.Year == m.Year && d.Month == m.Month;
                var md = days.Where(x => Of(x.Day.Date)).ToList();
                var ml = legs.Where(x => Of(x.Day.Date)).ToList();
                return new MonthStatDto(m.Year, m.Month, ml.Count, ml.Where(x => !x.Leg.Deadhead).Sum(x => x.Leg.BlockMinutes), Credit(md), md.Count, away.Count(Of));
            }).ToList();

        var flown = legs.Where(x => x.Miles is not null && x.Miles > 0).ToList();
        FlightRefDto Ref((FlownTrip Trip, Core.Pay.DutyDay Day, Core.Pay.ScheduleLeg Leg, int? Miles) x) =>
            new(x.Leg.Flight, x.Leg.Origin, x.Leg.Destination, x.Day.Date, x.Leg.BlockMinutes, x.Miles!.Value);
        var longestDuty = days.OrderByDescending(x => x.Day.DutyMinutes).FirstOrDefault();

        var airports = legs.SelectMany(x => new[] { (Code: x.Leg.Origin.ToUpperInvariant(), x.Day.Date), (Code: x.Leg.Destination.ToUpperInvariant(), x.Day.Date) })
            .GroupBy(a => a.Code)
            .Select(g =>
            {
                var at = Airports.Find(g.Key);
                // A visit is a landing there (or the first takeoff, for where you started).
                var visits = legs.Count(x => x.Leg.Destination.Equals(g.Key, StringComparison.OrdinalIgnoreCase));
                return new AirportVisitDto(g.Key, at?.City, at?.Lat, at?.Lon, Math.Max(visits, 1), g.Min(a => a.Date), g.Max(a => a.Date));
            }).OrderByDescending(a => a.Visits).ThenBy(a => a.Code).ToList();

        var routes = legs.GroupBy(x => string.CompareOrdinal(x.Leg.Origin, x.Leg.Destination) < 0 ? (x.Leg.Origin, x.Leg.Destination) : (x.Leg.Destination, x.Leg.Origin))
            .Select(g => new RouteDto(g.Key.Item1, g.Key.Item2, g.Count(), Airports.Miles(g.Key.Item1, g.Key.Item2)))
            .OrderByDescending(r => r.Times).ThenBy(r => r.From).ToList();

        // Crew (owner-only): the people on the most of these trips.
        var keys = legs.Select(x => (x.Trip.Year, x.Trip.Month, x.Trip.Pairing.Key)).Distinct().ToHashSet();
        var seats = await db.TripCrewSeats.AsNoTracking().Where(s => s.HouseholdId == householdId).ToListAsync(ct);
        var top = seats.Where(s => keys.Contains((s.Year, s.Month, s.PairingKey))).GroupBy(s => s.CrewMemberId)
            .Select(g => (Id: g.Key, Trips: g.Select(s => (s.Year, s.Month, s.PairingKey)).Distinct().Count()))
            .OrderByDescending(x => x.Trips).Take(10).ToList();
        var names = top.Count == 0 ? [] : await flights.NamesAsync(householdId, top.Select(x => x.Id), ct);

        return new StatsDto(range, from, today, legs.Select(x => (x.Trip.Year, x.Trip.Month, x.Trip.Pairing.Key)).Distinct().Count(),
            legs.Count(x => !x.Leg.Deadhead), legs.Count(x => x.Leg.Deadhead), legs.Where(x => !x.Leg.Deadhead).Sum(x => x.Leg.BlockMinutes), Credit(days),
            days.Count, away.Count, legs.Sum(x => x.Miles ?? 0), months,
            Top(legs.Select(x => FlightsService.LegType(x.Day.Date, x.Leg, planes)).OfType<string>()), Top(legs.Select(x => x.Leg.Tail).OfType<string>()), airports,
            Top(nights.Select(n => n.Airport)), Top(nights.Where(n => n.Hotel.Length > 0).Select(n => $"{n.Hotel} · {n.Airport}")),
            routes.Take(10).ToList(),
            flown.Count == 0 ? null : Ref(flown.MaxBy(x => x.Miles)), flown.Count == 0 ? null : Ref(flown.MinBy(x => x.Miles)),
            longestDuty.Trip is null ? null : new DutyRefDto(longestDuty.Day.Date, longestDuty.Day.DutyMinutes, longestDuty.Trip.Pairing.Code),
            top.Where(x => names.ContainsKey(x.Id)).Select(x => new CountDto(names[x.Id], x.Trips)).ToList(), await PersonalAsync(householdId, from, today, ct));
    }

    /// <summary>Personal flights flown in the range (L13): each trip's chosen option, by the day it flew.</summary>
    private async Task<PersonalTravelDto?> PersonalAsync(Guid householdId, DateOnly? from, DateOnly today, CancellationToken ct)
    {
        var flown = (await db.PersonalFlights.AsNoTracking().Where(f => f.HouseholdId == householdId && f.Chosen && f.Date <= today && (from == null || f.Date >= from)).ToListAsync(ct));
        return flown.Count == 0 ? null : new PersonalTravelDto(flown.Count, flown.Sum(f => Airports.Miles(f.Origin, f.Destination) ?? 0));
    }

    private static List<CountDto> Top(IEnumerable<string> values) =>
        values.Where(v => v.Length > 0).GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Select(g => new CountDto(g.Key, g.Count()))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Label).Take(10).ToList();
}
