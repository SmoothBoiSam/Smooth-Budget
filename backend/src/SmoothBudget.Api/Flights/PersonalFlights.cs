using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

public sealed record PersonalFlightDto(
    Guid Id, Guid TripId, DateOnly Date, string Ident, string Origin, string Destination, string Departure, string Arrival, bool Chosen, string? Note, int? Miles);
/// <summary>One personal trip: its flight, or for standby every option with the one you got on chosen.</summary>
public sealed record PersonalTripDto(Guid TripId, DateOnly Date, IReadOnlyList<PersonalFlightDto> Options);
/// <param name="TripId">Another option for this trip (standby); null starts a new trip.</param>
public sealed record PersonalFlightRequest(DateOnly Date, string? Ident, string? Origin, string? Destination, string? Departure, string? Arrival, Guid? TripId, string? Note);
/// <summary>What the flight data service has for a flight number on a day: where and when, local at each end.</summary>
public sealed record FlightLookupDto(string Origin, string Destination, string Departure, string Arrival);

/// <summary>
/// Personal flights (L13, DECISIONS.md 433): flights you take for yourself, by number and date. Non-rev standby keeps
/// several options for one trip, with the one you got on chosen. The chosen one (or the first while none is) is watched live
/// as a passenger leg, only while the month's flight data is under 80% used, so your own flights come first. Shown in
/// Flights and Days; never in pay or work stats.
/// </summary>
public sealed partial class PersonalFlightsService(AppDbContext db, TimeProvider clock, AeroApiClient api, FlightDataOptions options, FlightDataMeter meter)
{
    [GeneratedRegex("^([A-Z]{2}|[A-Z][0-9]|[0-9][A-Z])[0-9]{1,4}$")]
    private static partial Regex IdentShape();

    /// <summary>"UA 1234" or "ua1234" as "UA1234"; null when it isn't a flight number.</summary>
    public static string? Ident(string? s)
    {
        var t = (s ?? "").Replace(" ", "").ToUpperInvariant();
        return IdentShape().IsMatch(t) ? t : null;
    }

    private static PersonalFlightDto Dto(PersonalFlight f) => new(f.Id, f.TripId, f.Date, f.Ident, f.Origin, f.Destination,
        f.Departure.ToString("HH:mm", CultureInfo.InvariantCulture), f.Arrival.ToString("HH:mm", CultureInfo.InvariantCulture), f.Chosen, f.Note,
        f.Origin == f.Destination ? null : Airports.Miles(f.Origin, f.Destination));

    /// <summary>Your personal trips from 30 days ago on, soonest first.</summary>
    public async Task<List<PersonalTripDto>> ListAsync(Guid householdId, DateOnly today, CancellationToken ct)
    {
        var from = today.AddDays(-30);
        var rows = await db.PersonalFlights.AsNoTracking().Where(f => f.HouseholdId == householdId && f.Date >= from).ToListAsync(ct);
        return rows.GroupBy(f => f.TripId)
            .Select(g => new PersonalTripDto(g.Key, g.Min(f => f.Date), g.OrderBy(f => f.Date).ThenBy(f => f.Departure).Select(Dto).ToList()))
            .OrderBy(t => t.Date).ToList();
    }

    public async Task<(PersonalFlightDto? Flight, string? Problem)> AddAsync(Guid householdId, PersonalFlightRequest req, CancellationToken ct)
    {
        if (Ident(req.Ident) is not { } ident) return (null, "Type the flight number with its airline, like UA1234.");
        var (origin, destination) = (req.Origin?.Trim().ToUpperInvariant() ?? "", req.Destination?.Trim().ToUpperInvariant() ?? "");
        if (origin.Length is < 3 or > 4 || destination.Length is < 3 or > 4 || origin == destination) return (null, "Give the airports it flies from and to, like DEN and LAX.");
        if (!TimeOnly.TryParse(req.Departure, CultureInfo.InvariantCulture, out var dep) || !TimeOnly.TryParse(req.Arrival, CultureInfo.InvariantCulture, out var arr))
            return (null, "Give the departure and arrival times, local at each airport.");
        var trip = req.TripId ?? Guid.NewGuid();
        var options = await db.PersonalFlights.CountAsync(f => f.HouseholdId == householdId && f.TripId == trip, ct);
        if (req.TripId is not null && options == 0) return (null, null);
        if (options >= 8) return (null, "That's plenty of options for one trip.");
        var f = new PersonalFlight
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, TripId = trip, Date = req.Date, Ident = ident, Origin = origin, Destination = destination,
            Departure = dep, Arrival = arr, Chosen = options == 0, Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim()[..Math.Min(200, req.Note.Trim().Length)],
            CreatedUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.PersonalFlights.Add(f);
        await db.SaveChangesAsync(ct);
        return (Dto(f), null);
    }

    /// <summary>The standby option you got on: chosen, and the trip's others not.</summary>
    public async Task<bool> ChooseAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var f = await db.PersonalFlights.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (f is null) return false;
        await db.PersonalFlights.Where(x => x.HouseholdId == householdId && x.TripId == f.TripId).ExecuteUpdateAsync(x => x.SetProperty(p => p.Chosen, p => p.Id == id), ct);
        return true;
    }

    public async Task<bool> DeleteAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var f = await db.PersonalFlights.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (f is null) return false;
        db.PersonalFlights.Remove(f);
        // Its live row goes with it, flown or not, so it's nowhere in your next legs.
        db.LegWatches.RemoveRange(await db.LegWatches.Where(w => w.HouseholdId == householdId && w.Personal && w.Date == f.Date && w.Flight == f.Ident && w.Origin == f.Origin)
            .ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        // The chosen one gone: the trip's next option is the one now.
        if (f.Chosen && await db.PersonalFlights.Where(x => x.HouseholdId == householdId && x.TripId == f.TripId).OrderBy(x => x.Date).ThenBy(x => x.Departure).FirstOrDefaultAsync(ct) is { } next)
        {
            next.Chosen = true;
            await db.SaveChangesAsync(ct);
        }
        return true;
    }

    /// <summary>
    /// Fills in a flight number's airports and times from the flight data service, one call, counted against the month's
    /// budget. Empty when the service is off, the budget is used or it doesn't know the flight.
    /// </summary>
    public async Task<List<FlightLookupDto>> LookupAsync(string? identText, DateOnly date, CancellationToken ct)
    {
        if (Ident(identText) is not { } ident || !options.IsConfigured || (await meter.UsedAsync(db, ct)).Capped) return [];
        var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-12);
        var list = await api.FlightsAsync(db, ident, "designator", start, start.AddHours(48), ct) ?? [];
        var result = new List<FlightLookupDto>();
        foreach (var f in list.Where(f => f.Origin is not null && f.Destination is not null && f.ScheduledOut is not null && f.ScheduledIn is not null))
        {
            var dep = FlightWatchService.Local(DateTime.SpecifyKind(f.ScheduledOut!.Value.ToUniversalTime(), DateTimeKind.Utc), FlightWatchService.Zone(f.Origin!.Timezone, TimeZoneInfo.Utc));
            if (DateOnly.FromDateTime(dep) != date) continue;
            var arr = FlightWatchService.Local(DateTime.SpecifyKind(f.ScheduledIn!.Value.ToUniversalTime(), DateTimeKind.Utc), FlightWatchService.Zone(f.Destination!.Timezone, TimeZoneInfo.Utc));
            result.Add(new FlightLookupDto(f.Origin.Short, f.Destination!.Short, dep.ToString("HH:mm", CultureInfo.InvariantCulture), arr.ToString("HH:mm", CultureInfo.InvariantCulture)));
        }
        return result.DistinctBy(x => (x.Origin, x.Destination, x.Departure)).ToList();
    }
}
