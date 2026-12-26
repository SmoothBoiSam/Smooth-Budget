using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

/// <param name="Carrier">The airline's code, two or three letters ("UA" or "UAL").</param>
public sealed record FlightSearchRequest(string? Carrier, string? Number, DateOnly Date);
public sealed record FoundFlightDto(Guid Id, string Flight, string Origin, string Destination, DateOnly Date, string Departure, string Arrival);
public sealed record FlightSearchDto(IReadOnlyList<FoundFlightDto> Flights, string? Problem = null);
/// <param name="Action">"add" (to your flights), "remove" (from them), "track" or "untrack".</param>
public sealed record WatchRequest(string? Action);
/// <summary>The flight a plane is on now, else its next one (Where's This Plane).</summary>
public sealed record PlaneFlightDto(Guid? Id, string? Problem = null);

/// <summary>
/// Flight Search (DECISIONS.md 455): any airline's flight by its code, number and date, from the paid flight data. Each
/// flight found becomes a row like your own legs, marked "search", so its page has the same live times, map and ride
/// graph. Kept a day unless you track it (until a day after it lands) or add it to your flights (a personal flight).
/// Flights you look up or track wait while the month's flight data is 80% used, like personal flights.
/// </summary>
public sealed partial class FlightSearchService(AppDbContext db, TimeProvider clock, AeroApiClient api, FlightDataOptions options, FlightWatchService watch)
{
    [GeneratedRegex("^[A-Z][A-Z0-9]{1,2}$")]
    private static partial Regex CarrierShape();

    [GeneratedRegex("^[0-9]{1,4}[A-Z]?$")]
    private static partial Regex NumberShape();

    public async Task<FlightSearchDto> SearchAsync(Guid householdId, FlightSearchRequest req, CancellationToken ct)
    {
        var carrier = (req.Carrier ?? "").Trim().ToUpperInvariant();
        var number = (req.Number ?? "").Trim().ToUpperInvariant().TrimStart('0');
        if (!CarrierShape().IsMatch(carrier)) return new([], "Enter the airline's code, like UA or UAL.");
        if (!NumberShape().IsMatch(number)) return new([], "Enter the flight number, like 1234.");
        if (!options.IsConfigured) return new([], "Live flight data is off, so flights can't be looked up.");
        var home = await watch.HomeZoneAsync(householdId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(FlightWatchService.Local(now, home));
        if (req.Date < today.AddDays(-10) || req.Date > today.AddDays(2))
            return new([], "Flight data covers about 10 days back to 2 days ahead. For a later flight, add it by hand.");
        var start = Max(req.Date.ToDateTime(TimeOnly.MinValue).AddHours(-14), now.AddDays(-10));
        var end = Min(req.Date.ToDateTime(TimeOnly.MinValue).AddHours(38), now + FlightWatchService.Visible);
        var list = await api.FlightsAsync(db, carrier + number, "designator", start, end, ct);
        if (list is null) return new([], "Flight data didn't answer. Try again in a minute.");
        var found = list.Where(f => f.ScheduledOut is not null && f.Origin is not null && f.Destination is not null
                && DateOnly.FromDateTime(FlightWatchService.Local(FlightWatchService.U(f.ScheduledOut)!.Value, FlightWatchService.Zone(f.Origin.Timezone, home))) == req.Date)
            .OrderBy(f => f.ScheduledOut).ToList();
        if (found.Count == 0) return new([], $"No {carrier}{number} found on {req.Date.ToString("ddd, MMM d", CultureInfo.InvariantCulture)}.");
        var rows = new List<FoundFlightDto>();
        foreach (var f in found) rows.Add(Found(await RowAsync(householdId, f, home, now, ct)));
        return new(rows);
    }

    /// <summary>The flight a leg's plane is on now, else its next one, else the one it last flew (from its tail number).</summary>
    public async Task<PlaneFlightDto?> PlaneAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var w = await db.LegWatches.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (w is null) return null;
        if (FlightWatchService.Tail(w).Tail is not { } tail) return new(null, "This flight's plane isn't known yet.");
        if (!options.IsConfigured) return new(null, "Live flight data is off.");
        var now = clock.GetUtcNow().UtcDateTime;
        var list = await api.FlightsAsync(db, tail, "registration", now.AddHours(-12), now.AddHours(24), ct);
        if (list is null) return new(null, "Flight data didn't answer. Try again in a minute.");
        var flights = list.Where(f => f.Origin is not null && f.Destination is not null && f.ScheduledOut is not null && !f.Cancelled).ToList();
        var pick = flights.FirstOrDefault(f => f.ActualOut is not null && f.ActualIn is null)
                   ?? flights.Where(f => f.ActualOut is null && FlightWatchService.U(f.ScheduledOut) > now.AddHours(-2)).MinBy(f => f.ScheduledOut)
                   ?? flights.Where(f => f.ActualIn is not null).MaxBy(f => f.ActualIn);
        if (pick is null) return new(null, $"Flight data has no flights for {tail} today.");
        if (pick.FaFlightId is { } fa && fa == w.FaFlightId) return new(w.Id);
        return new((await RowAsync(householdId, pick, await watch.HomeZoneAsync(householdId, ct), now, ct)).Id);
    }

    /// <summary>Add a looked-up flight to your flights, take it out again, or track it.</summary>
    public async Task<(bool Found, string? Problem)> WatchAsync(Guid householdId, Guid id, string? action, CancellationToken ct)
    {
        var w = await db.LegWatches.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (w is null) return (false, null);
        var now = clock.GetUtcNow().UtcDateTime;
        switch (action, w.Watch)
        {
            case ("track", "search"):
                w.Watch = "track";
                w.NextCheckUtc = now;
                break;
            case ("untrack", "track"):
                (w.Watch, w.SearchedUtc) = ("search", now);
                break;
            case ("add", "search" or "track"):
                // A personal flight now (DECISIONS.md 433): in your flights and your flight stats, never in pay.
                var pid = Guid.NewGuid();
                db.PersonalFlights.Add(new PersonalFlight
                {
                    Id = pid, HouseholdId = householdId, TripId = pid, Date = w.Date, Ident = w.Flight, Origin = w.Origin,
                    Destination = w.Destination, Departure = w.Departure, Arrival = w.Arrival, Chosen = true, CreatedUtc = now,
                });
                (w.Watch, w.Personal, w.Seq) = ("added", true, 100);
                break;
            // Yours: taken out. One added from search stays as a flight you looked up; one added by hand goes with its page.
            case ("remove", "added" or null) when w.Personal:
                db.PersonalFlights.RemoveRange(await db.PersonalFlights
                    .Where(f => f.HouseholdId == householdId && f.Date == w.Date && f.Ident == w.Flight && f.Origin == w.Origin).ToListAsync(ct));
                if (w.Watch is null) db.LegWatches.Remove(w);
                else (w.Watch, w.Personal, w.SearchedUtc) = ("search", false, now);
                break;
            default:
                return (true, "That can't be done to this flight.");
        }
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    /// <summary>The flights you track, soonest first.</summary>
    public async Task<List<LegLiveDto>> TrackedAsync(Guid householdId, CancellationToken ct)
    {
        var home = await watch.HomeZoneAsync(householdId, ct);
        var s = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        return (await db.LegWatches.AsNoTracking().Where(w => w.HouseholdId == householdId && w.Watch == "track").ToListAsync(ct))
            .OrderBy(w => FlightWatchService.DepartureUtc(w, home))
            .Select(w => FlightLiveService.Dto(w, s, home, FlightCodes.CarrierOf(w.Flight))).ToList();
    }

    /// <summary>The flight's row: the one you already have for it (your own leg, one you added or track), else a new "search" one.</summary>
    private async Task<LegWatch> RowAsync(Guid householdId, FaFlight f, TimeZoneInfo home, DateTime now, CancellationToken ct)
    {
        var fromZone = FlightWatchService.Zone(f.Origin!.Timezone, home);
        var toZone = FlightWatchService.Zone(f.Destination!.Timezone, home);
        var outUtc = FlightWatchService.U(f.ScheduledOut)!.Value;
        var inUtc = FlightWatchService.U(f.ScheduledIn) ?? outUtc.AddHours(2);
        var dep = FlightWatchService.Local(outUtc, fromZone);
        var flight = Cut(f.IdentIata ?? f.Ident ?? "", 12);
        var (origin, date) = (Cut(f.Origin.Short.ToUpperInvariant(), 4), DateOnly.FromDateTime(dep));
        var w = await db.LegWatches.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Date == date && x.Flight == flight && x.Origin == origin, ct)
                ?? (f.FaFlightId is { } fa ? await db.LegWatches.FirstOrDefaultAsync(x => x.HouseholdId == householdId && x.FaFlightId == fa, ct) : null);
        if (w is not null)
        {
            if (w.Watch == "search") w.SearchedUtc = now;
            await db.SaveChangesAsync(ct);
            return w;
        }
        w = new LegWatch
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, Date = date, Seq = 200, Flight = flight, Ident = flight, Origin = origin,
            Destination = Cut(f.Destination.Short.ToUpperInvariant(), 4), Departure = TimeOnly.FromDateTime(dep),
            Arrival = TimeOnly.FromDateTime(FlightWatchService.Local(inUtc, toZone)), Deadhead = true, ReportUtc = outUtc.AddHours(-1),
            BlockMinutes = (int)Math.Round((inUtc - outUtc).TotalMinutes) is > 0 and var b ? b : null, Watch = "search", SearchedUtc = now, CheckedUtc = now,
        };
        await watch.ApplyAsync(w, f, home, now, ct);
        w.NextCheckUtc = FlightWatchService.NextCheck(w, now, FlightWatchService.DepartureUtc(w, home), false);
        db.LegWatches.Add(w);
        await db.SaveChangesAsync(ct);
        return w;
    }

    private static FoundFlightDto Found(LegWatch w) => new(w.Id, w.Flight, w.Origin, w.Destination, w.Date,
        w.Departure.ToString("HH:mm", CultureInfo.InvariantCulture), w.Arrival.ToString("HH:mm", CultureInfo.InvariantCulture));

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;
    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
}
