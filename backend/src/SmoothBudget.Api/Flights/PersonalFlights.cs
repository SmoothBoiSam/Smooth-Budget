using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

/// <param name="LegId">Its live row, the flight page a tap opens.</param>
public sealed record PersonalFlightDto(
    Guid Id, DateOnly Date, string Ident, string Origin, string Destination, string Departure, string Arrival, string? Note, int? Miles, Guid LegId);
public sealed record PersonalFlightRequest(DateOnly Date, string? Ident, string? Origin, string? Destination, string? Departure, string? Arrival, string? Note);
/// <summary>What the flight data service has for a flight number on a day: where and when, local at each end.</summary>
public sealed record FlightLookupDto(string Origin, string Destination, string Departure, string Arrival);

/// <summary>
/// Personal flights (L13, DECISIONS.md 433, 467): flights you take for yourself, by number and date, each one on its own.
/// Each has a live row from the day it's added, so a tap opens its flight page; it's watched live as a passenger leg only
/// in the days before it, while the month's flight data is under 80% used, so your own flights come first. Shown in
/// Flights and Days; never in pay or work stats.
/// </summary>
public sealed partial class PersonalFlightsService(
    AppDbContext db, TimeProvider clock, AeroApiClient api, FlightDataOptions options, FlightDataMeter meter, FlightWatchService watch)
{
    [GeneratedRegex("^([A-Z]{2}|[A-Z][0-9]|[0-9][A-Z])[0-9]{1,4}$")]
    private static partial Regex IdentShape();

    /// <summary>"UA 1234" or "ua1234" as "UA1234"; null when it isn't a flight number.</summary>
    public static string? Ident(string? s)
    {
        var t = (s ?? "").Replace(" ", "").ToUpperInvariant();
        return IdentShape().IsMatch(t) ? t : null;
    }

    private static PersonalFlightDto Dto(PersonalFlight f, Guid legId) => new(f.Id, f.Date, f.Ident, f.Origin, f.Destination,
        f.Departure.ToString("HH:mm", CultureInfo.InvariantCulture), f.Arrival.ToString("HH:mm", CultureInfo.InvariantCulture), f.Note,
        f.Origin == f.Destination ? null : Airports.Miles(f.Origin, f.Destination), legId);

    /// <summary>Your personal flights from 30 days ago on, soonest first.</summary>
    public async Task<List<PersonalFlightDto>> ListAsync(Guid householdId, DateOnly today, CancellationToken ct)
    {
        var from = today.AddDays(-30);
        var rows = await db.PersonalFlights.AsNoTracking().Where(f => f.HouseholdId == householdId && f.Date >= from)
            .OrderBy(f => f.Date).ThenBy(f => f.Departure).ToListAsync(ct);
        var legs = await LegsAsync(householdId, rows, ct);
        return rows.Select(f => Dto(f, legs[f.Id])).ToList();
    }

    /// <summary>
    /// Each flight's live row (by its day, number and airport), made when it has none, so its flight page opens before the
    /// days it's watched. A row made early isn't asked about until the watch reaches its day.
    /// </summary>
    private async Task<Dictionary<Guid, Guid>> LegsAsync(Guid householdId, List<PersonalFlight> flights, CancellationToken ct)
    {
        var result = new Dictionary<Guid, Guid>();
        if (flights.Count == 0) return result;
        var (first, last) = (flights.Min(f => f.Date), flights.Max(f => f.Date));
        var have = await db.LegWatches.Where(w => w.HouseholdId == householdId && w.Date >= first && w.Date <= last).ToListAsync(ct);
        var home = await watch.HomeZoneAsync(householdId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var f in flights)
        {
            var w = have.FirstOrDefault(e => e.Date == f.Date && e.Flight == f.Ident && e.Origin == f.Origin);
            if (w is null)
            {
                w = new LegWatch
                {
                    Id = Guid.NewGuid(), HouseholdId = householdId, Date = f.Date, Seq = 100, Flight = f.Ident, Ident = f.Ident, Personal = true,
                    Origin = f.Origin, Destination = f.Destination, Departure = f.Departure, Arrival = f.Arrival, Deadhead = true,
                    ReportUtc = FlightsService.At(f.Date, f.Departure, f.Origin, home).AddHours(-1), NextCheckUtc = now,
                };
                db.LegWatches.Add(w);
                have.Add(w);
            }
            result[f.Id] = w.Id;
        }
        await db.SaveChangesAsync(ct);
        return result;
    }

    public async Task<(PersonalFlightDto? Flight, string? Problem)> AddAsync(Guid householdId, PersonalFlightRequest req, CancellationToken ct)
    {
        if (Ident(req.Ident) is not { } ident) return (null, "Type the flight number with its airline, like UA1234.");
        var (origin, destination) = (req.Origin?.Trim().ToUpperInvariant() ?? "", req.Destination?.Trim().ToUpperInvariant() ?? "");
        if (origin.Length is < 3 or > 4 || destination.Length is < 3 or > 4 || origin == destination) return (null, "Give the airports it flies from and to, like DEN and LAX.");
        if (!TimeOnly.TryParse(req.Departure, CultureInfo.InvariantCulture, out var dep) || !TimeOnly.TryParse(req.Arrival, CultureInfo.InvariantCulture, out var arr))
            return (null, "Give the departure and arrival times, local at each airport.");
        var id = Guid.NewGuid();
        // TripId and Chosen are left from standby options (removed, DECISIONS.md 467): each flight is its own now.
        var f = new PersonalFlight
        {
            Id = id, HouseholdId = householdId, TripId = id, Date = req.Date, Ident = ident, Origin = origin, Destination = destination,
            Departure = dep, Arrival = arr, Chosen = true, Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim()[..Math.Min(200, req.Note.Trim().Length)],
            CreatedUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.PersonalFlights.Add(f);
        await db.SaveChangesAsync(ct);
        return (Dto(f, (await LegsAsync(householdId, [f], ct))[f.Id]), null);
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
