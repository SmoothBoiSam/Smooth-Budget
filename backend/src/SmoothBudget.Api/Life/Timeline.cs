using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Bills;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Payday;
using SmoothBudget.Api.Shared;
using SmoothBudget.Core.Pay;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Life;

/// <summary>
/// One dated thing on the shared timeline (Smooth Life plan 4.2, DECISIONS.md 332). Times are the household's local time,
/// with no offset. Nothing here is stored: each source works its items out from its own data every time it's asked.
/// </summary>
/// <param name="Source">The sub app it belongs to ("budget"; later "pets", "days", "flights", "quests").</param>
/// <param name="SourceId">Stable within its source, so the same item has the same id each time.</param>
/// <param name="Kind">"trip", "commute", "payday", "bill" or "card", and each sub app's own.</param>
/// <param name="End">When it ends, for things with a length (a trip). Null for a moment or a whole day.</param>
/// <param name="AllDay">A day, not a time: <paramref name="Start"/> is that day's midnight.</param>
/// <param name="Link">The app route that opens it ("#/income").</param>
/// <param name="Color">The sub app's color name, not a hex value, so light and dark can each pick their own.</param>
/// <param name="SharedBy">For something a linked person shares with you (DECISIONS.md 335): their name as you know them.
/// Null: it's yours.</param>
/// <param name="Private">Never shared, whatever the sharing settings (crew notes, later).</param>
/// <param name="Parts">For your own trip (DECISIONS.md 374): its flights, in order, so Days can draw them inside the trip's bar.</param>
public sealed record TimelineItem(
    string Source, string SourceId, string Kind, string Title, DateTime Start, DateTime? End, bool AllDay, string? Detail, string Link, string Color,
    string? SharedBy = null, bool Private = false, IReadOnlyList<TimelinePart>? Parts = null);

/// <summary>One flight inside a trip: its number, where from and to, and its local departure and arrival.</summary>
public sealed record TimelinePart(DateTime Start, DateTime End, string Label, string From, string To, bool Deadhead);

/// <summary>A sub app's dated things, for the timeline (plan 4.2).</summary>
public interface ITimelineSource
{
    Task<IReadOnlyList<TimelineItem>> ItemsAsync(Guid householdId, Guid viewerUserId, DateOnly from, DateOnly to, CancellationToken ct);
}

/// <summary>Merges every source's items for a range, in time order (GET /api/timeline).</summary>
public sealed class TimelineService(IEnumerable<ITimelineSource> sources)
{
    /// <summary>The longest range asked for at once: about three months.</summary>
    public const int MaxDays = 93;

    public async Task<List<TimelineItem>> ItemsAsync(Guid householdId, Guid viewerUserId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var all = new List<TimelineItem>();
        // One at a time: the sources share the request's database context.
        foreach (var s in sources) all.AddRange(await s.ItemsAsync(householdId, viewerUserId, from, to, ct));
        return all
            .Where(i => DateOnly.FromDateTime(i.End ?? i.Start) >= from && DateOnly.FromDateTime(i.Start) <= to)
            .OrderBy(i => i.Start).ThenBy(i => i.AllDay ? 0 : 1).ThenBy(i => i.Title, StringComparer.Ordinal).ToList();
    }
}

/// <summary>
/// Trips from your imported schedules, report to release (dropped ones left out), and the trips of each linked person who
/// shares theirs with you (DECISIONS.md 335). Theirs show only the days and the report and release times: no trip code,
/// route or pay.
/// </summary>
public sealed class TripTimelineSource(AppDbContext db, SmoothBudget.Api.Flights.CommuteService commute) : ITimelineSource
{
    public async Task<IReadOnlyList<TimelineItem>> ItemsAsync(Guid householdId, Guid viewerUserId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var items = new List<TimelineItem>();
        var settings = await db.CommuteSettings.AsNoTracking().SingleOrDefaultAsync(x => x.HouseholdId == householdId, ct);
        var table = settings?.StationId is null ? null : await commute.TimetableAsync(ct);
        foreach (var (year, month, p) in await PairingsAsync(db, householdId, from, to, ct))
        {
            // The commute (L10): a short block before the trip from when you leave home, and the ride home after release.
            if (table is not null && await commute.PlanAsync(householdId, p, ct, settings, table, live: false) is { } c)
            {
                var link = TripLink(year, month, p.Key);
                if (c.Out is { } o && DateTime.ParseExact($"{o.Date:yyyy-MM-dd} {o.LeaveBy}", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) is var leave)
                    items.Add(new TimelineItem("budget", $"commute:{p.Key}", "commute", "Commute", leave, p.Start, false,
                        $"Catch the {o.Train.Departs} {o.Train.Route} at {c.Station}", link, "trip"));
                if (c.Home is { } h && DateTime.ParseExact($"{h.Date:yyyy-MM-dd} {h.Train.Departs}", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) is var ride)
                    items.Add(new TimelineItem("budget", $"commute-home:{p.Key}", "commute", "Commute home", ride,
                        DateTime.ParseExact($"{h.Date:yyyy-MM-dd} {h.Home}", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) is var home && home >= ride ? home : home.AddDays(1), false,
                        $"The {h.Train.Departs} {h.Train.Route} from {h.Train.From}, home about {h.Home}", link, "trip"));
            }
            var legs = p.Days.Sum(d => d.Legs.Count);
            var days = p.Days.Count;
            var route = string.Join("–", p.Days.SelectMany(d => d.Legs).Select(l => l.Origin)
                .Append(p.Days.LastOrDefault()?.Legs.LastOrDefault()?.Destination ?? "").Where(s => s.Length > 0));
            // The bar runs from report to the last flight's arrival (plan 5.2); release stays on the trip's page.
            var flights = Flights(p);
            items.Add(new TimelineItem("budget", $"trip:{p.Key}", "trip", $"Trip {p.Code}", p.Start, flights.Count > 0 ? flights[^1].End : p.End, false,
                $"{days} {(days == 1 ? "day" : "days")} · {legs} {(legs == 1 ? "leg" : "legs")}{(route.Length > 0 ? " · " + route : "")}",
                TripLink(year, month, p.Key), "trip", Parts: flights));
        }
        // Read through the one sharing filter (plan 4.4): only accepted shares, only on links still active.
        foreach (var sharer in await SharingService.SharedWithAsync(db, householdId, "flights", ct))
            foreach (var (_, _, p) in await PairingsAsync(db, sharer.HouseholdId, from, to, ct))
            {
                var days = p.Days.Count;
                items.Add(new TimelineItem("people", $"trip:{sharer.HouseholdId:N}:{p.Key}", "trip", $"{sharer.Name}’s trip", p.Start, p.End, false,
                    $"Away {days} {(days == 1 ? "day" : "days")}", $"#/friends/{sharer.FriendId}", "person", sharer.Name));
            }
        // Personal flights (L13): each trip's chosen option (the one you got on, or the first you added), never in pay.
        var personal = await db.PersonalFlights.AsNoTracking().Where(f => f.HouseholdId == householdId && f.Date >= from.AddDays(-1) && f.Date <= to).ToListAsync(ct);
        foreach (var trip in personal.GroupBy(f => f.TripId))
        {
            var chosen = trip.FirstOrDefault(f => f.Chosen) ?? trip.OrderBy(f => f.Date).ThenBy(f => f.Departure).First();
            foreach (var f in new[] { chosen })
            {
                var start = f.Date.ToDateTime(f.Departure);
                var end = f.Date.ToDateTime(f.Arrival);
                if (end < start) end = end.AddDays(1);
                var standby = trip.Count() > 1 ? $" · standby, {trip.Count()} options" : "";
                items.Add(new TimelineItem("flights", $"personal:{f.Id:N}", "flight", $"Flight {f.Ident}", start, end, false,
                    $"{f.Origin} → {f.Destination}, your own flight{standby}", "#/flights/trips", "trip"));
            }
        }
        return items;
    }

    /// <summary>
    /// A trip's flights with their local times: each leg on its duty day, and an arrival earlier than its departure is the
    /// next morning.
    /// </summary>
    public static List<TimelinePart> Flights(Pairing p) =>
        p.Days.SelectMany(d => d.Legs.Select(l =>
        {
            var start = d.Date.ToDateTime(l.Departure);
            var end = d.Date.ToDateTime(l.Arrival);
            if (end < start) end = end.AddDays(1);
            return new TimelinePart(start, end, l.Flight, l.Origin, l.Destination, l.Deadhead);
        })).OrderBy(f => f.Start).ToList();

    /// <summary>One household's trips that touch the range (a trip can start in the month before it).</summary>
    /// <summary>The trip's page in Flights (DECISIONS.md 390).</summary>
    public static string TripLink(int year, int month, string key) => $"#/flights/trip/{year}-{month:00}/{Uri.EscapeDataString(key)}";

    private static async Task<List<(int Year, int Month, Pairing Pairing)>> PairingsAsync(AppDbContext db, Guid householdId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var first = from.AddMonths(-1);
        var months = await db.ScheduleMonths.AsNoTracking()
            .Where(m => m.HouseholdId == householdId
                        && (m.Year * 12 + m.Month) >= first.Year * 12 + first.Month && (m.Year * 12 + m.Month) <= to.Year * 12 + to.Month)
            .ToListAsync(ct);
        // A trip carried into the next month is in both months' schedules: it's on the calendar once (DECISIONS.md 460).
        return CarryOver.Unique(months.ToDictionary(m => (m.Year, m.Month), PaydayService.Input)).Where(t => !t.Dropped)
            .Select(t => (t.Year, t.Month, t.Pairing)).ToList();
    }
}

/// <summary>Paydays from the pay calendar, with what the check is expected to (or did) bring, for anyone with pay set up.</summary>
public sealed class PaydayTimelineSource(AppDbContext db) : ITimelineSource
{
    public async Task<IReadOnlyList<TimelineItem>> ItemsAsync(Guid householdId, Guid viewerUserId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        // Paydays come from the pay setup, so only once you've imported a schedule or a pay stub (like uploads due).
        var hasPay = await db.ScheduleMonths.AnyAsync(m => m.HouseholdId == householdId, ct) || await db.PayStubs.AnyAsync(s => s.HouseholdId == householdId, ct);
        if (!hasPay) return [];
        var profile = await db.PayProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.HouseholdId == householdId, ct);
        var rules = profile is null ? PayRules.Default : PaydayService.RulesOf(profile);
        var forecasts = await db.PayPeriodForecasts.AsNoTracking().Where(f => f.HouseholdId == householdId && f.PayDate >= from && f.PayDate <= to)
            .ToDictionaryAsync(f => f.PayDate, ct);
        var stubs = await db.PayStubs.AsNoTracking().Where(s => s.HouseholdId == householdId && s.PayDate >= from.AddDays(-3) && s.PayDate <= to.AddDays(3))
            .Select(s => new { s.PayDate, s.NetCents }).ToListAsync(ct);

        var items = new List<TimelineItem>();
        foreach (var p in PayCalendar.From(from, rules).TakeWhile(p => p.PayDate <= to))
        {
            var stub = stubs.FirstOrDefault(s => Math.Abs(s.PayDate.DayNumber - p.PayDate.DayNumber) <= 3);
            forecasts.TryGetValue(p.PayDate, out var f);
            var detail = stub is not null ? $"{PayEngine.Dollars(stub.NetCents)} take-home"
                : f?.ActualNetCents is { } got ? $"{PayEngine.Dollars(got)} landed"
                : f is not null && f.PredictedNetCents > 0 ? $"About {PayEngine.Dollars(f.PredictedNetCents)}"
                : null;
            items.Add(new TimelineItem("budget", $"payday:{p.PayDate:yyyy-MM-dd}", "payday", "Payday", p.PayDate.ToDateTime(TimeOnly.MinValue), null, true,
                detail, "#/income", "budget"));
        }
        return items;
    }
}

/// <summary>Bills and subscriptions due, from their next expected date on, repeating at their own pace.</summary>
public sealed class BillTimelineSource(RecurringService bills) : ITimelineSource
{
    public async Task<IReadOnlyList<TimelineItem>> ItemsAsync(Guid householdId, Guid viewerUserId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var summary = await bills.SummaryAsync(householdId, ct);
        var items = new List<TimelineItem>();
        foreach (var b in summary.Items.Where(b => b.Status is not ("possiblyCanceled" or "canceled") && b.ReplacedBy is null))
            foreach (var day in Dates(b.Frequency, b.NextExpected, b.DueDay, to).Where(d => d >= from))
                items.Add(new TimelineItem("budget", $"bill:{b.Key}:{day:yyyy-MM-dd}", "bill", $"Bill - {b.Name}", day.ToDateTime(TimeOnly.MinValue), null, true,
                    $"{PayEngine.Dollars(b.AmountCents)} due", "#/budget", "budget"));
        return items;
    }

    /// <summary>Each date it's expected, from the next one through <paramref name="to"/>.</summary>
    public static IEnumerable<DateOnly> Dates(string frequency, DateOnly next, int? dueDay, DateOnly to)
    {
        var rule = frequency switch
        {
            "Weekly" => RecurrenceRule.EveryDays(7, next),
            "Biweekly" => RecurrenceRule.EveryDays(14, next),
            "Monthly" => RecurrenceRule.Monthly(dueDay ?? next.Day),
            "Yearly" => RecurrenceRule.Yearly(next.Month, next.Day),
            _ => null, // quarterly: every third month, below
        };
        for (var (d, i) = (next, 0); d <= to && i < 400; i++)
        {
            yield return d;
            d = rule is null ? next.AddMonths(3 * (i + 1)) : Repeat.FixedOnOrAfter(rule, d.AddDays(1));
        }
    }
}

/// <summary>Each card's and loan's payment due day, every month (left-out ones skipped).</summary>
public sealed class CardDueTimelineSource(AppDbContext db) : ITimelineSource
{
    public async Task<IReadOnlyList<TimelineItem>> ItemsAsync(Guid householdId, Guid viewerUserId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var debts = await db.DebtAccounts.AsNoTracking().Where(d => d.HouseholdId == householdId && !d.IsHidden && d.DueDay != null)
            .Select(d => new { d.Id, d.Name, d.DueDay, d.MinimumPaymentCents }).ToListAsync(ct);
        var items = new List<TimelineItem>();
        foreach (var d in debts)
        {
            var rule = RecurrenceRule.Monthly(d.DueDay!.Value);
            for (var day = Repeat.FixedOnOrAfter(rule, from); day <= to; day = Repeat.FixedOnOrAfter(rule, day.AddDays(1)))
                items.Add(new TimelineItem("budget", $"card:{d.Id}:{day:yyyy-MM-dd}", "card", $"{d.Name} payment due", day.ToDateTime(TimeOnly.MinValue), null, true,
                    d.MinimumPaymentCents is { } min && min > 0 ? $"Minimum {PayEngine.Dollars(min)}" : null, "#/more/accounts", "budget"));
        }
        return items;
    }
}

public static class LifeEndpoints
{
    public static void MapLifeEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        // Everything dated between two days (plan 4.2). Without dates: today and the next 13 days.
        g.MapGet("/timeline", async (string? from, string? to, HttpContext ctx, AppDbContext db, TimeProvider clock, TimelineService timeline, CancellationToken ct) =>
        {
            var householdId = ctx.User.HouseholdId();
            var zone = await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct);
            var today = HomeSummaryService.TodayIn(zone, clock);
            if (!TryDay(from, today, out var start) || !TryDay(to, start.AddDays(13), out var end))
                return Results.BadRequest(new { error = "Dates look like 2027-03-11." });
            if (end < start || end.DayNumber - start.DayNumber >= TimelineService.MaxDays)
                return Results.BadRequest(new { error = $"Ask for 1 to {TimelineService.MaxDays} days at a time." });
            return Results.Ok(new { from = start, to = end, today, items = await timeline.ItemsAsync(householdId, ctx.User.UserId(), start, end, ct) });
        });

        // Everything waiting on you, from every sub app (plan 4.3).
        g.MapGet("/tasks", async (HttpContext ctx, TaskListService tasks, CancellationToken ct) =>
            Results.Ok(await tasks.ItemsAsync(ctx.User.HouseholdId(), ctx.User.UserId(), ct)));
    }

    private static bool TryDay(string? text, DateOnly fallback, out DateOnly day)
    {
        if (string.IsNullOrEmpty(text)) { day = fallback; return true; }
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
    }

    /// <summary>The signed-in person's id (the timeline and tasks will filter by it once things can be shared, L1b).</summary>
    public static Guid UserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
}
