using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Life;
using SmoothBudget.Api.Shared;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Days;

/// <summary>An event as its page shows it.</summary>
public sealed record EventDto(
    Guid Id, string Title, DateTime Start, DateTime End, bool AllDay, string? Place, string? Notes, string Repeat, DateOnly? RepeatUntil, bool Away,
    bool Private);

/// <summary>A new or changed event. An all-day one uses only the days of <see cref="Start"/> and <see cref="End"/>.</summary>
public sealed record EventRequest(
    string? Title, DateTime Start, DateTime End, bool AllDay, string? Place, string? Notes, string? Repeat, DateOnly? RepeatUntil, bool Away, bool Private);

/// <summary>
/// Smooth Days' own events (Smooth Life plan 5.2, DECISIONS.md 370–372). Days stores only these: everything else on the
/// calendar comes from the timeline (plan 4.2), worked out fresh from each sub app's data.
/// </summary>
public sealed class DaysService(AppDbContext db, TimeProvider clock)
{
    /// <summary>The repeats an event can have, and how many days apart each one starts at least.</summary>
    public static readonly IReadOnlyDictionary<string, int> Repeats = new Dictionary<string, int>
    {
        ["none"] = int.MaxValue, ["daily"] = 1, ["weekly"] = 7, ["biweekly"] = 14, ["monthly"] = 28, ["yearly"] = 365,
    };

    /// <summary>The longest one event lasts.</summary>
    public const int MaxDays = 60;

    /// <summary>How many repeats are worked out at most for one range (a daily event over the timeline's longest range fits).</summary>
    private const int MaxOccurrences = 400;

    public async Task<EventDto?> GetAsync(Guid householdId, Guid id, CancellationToken ct) =>
        await db.CalendarEvents.AsNoTracking().Where(e => e.HouseholdId == householdId && e.Id == id).Select(e => Dto(e)).SingleOrDefaultAsync(ct);

    public async Task<(EventDto? Event, string? Problem)> AddAsync(Guid householdId, Guid userId, EventRequest req, CancellationToken ct)
    {
        var e = new CalendarEvent { Id = Guid.NewGuid(), HouseholdId = householdId, CreatedByUserId = userId, Title = "", CreatedUtc = clock.GetUtcNow().UtcDateTime };
        if (Apply(e, req) is { } problem) return (null, problem);
        db.CalendarEvents.Add(e);
        await db.SaveChangesAsync(ct);
        return (Dto(e), null);
    }

    /// <summary>Changes the event, every repeat of it (DECISIONS.md 371). Null problem and null event: not found.</summary>
    public async Task<(EventDto? Event, string? Problem)> UpdateAsync(Guid householdId, Guid id, EventRequest req, CancellationToken ct)
    {
        var e = await db.CalendarEvents.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (e is null) return (null, null);
        if (Apply(e, req) is { } problem) return (null, problem);
        await db.SaveChangesAsync(ct);
        return (Dto(e), null);
    }

    public async Task<bool> DeleteAsync(Guid householdId, Guid id, CancellationToken ct) =>
        await db.CalendarEvents.Where(x => x.HouseholdId == householdId && x.Id == id).ExecuteDeleteAsync(ct) > 0;

    private static EventDto Dto(CalendarEvent e) => new(e.Id, e.Title, e.Start, e.End, e.AllDay, e.Place, e.Notes, e.Repeat, e.RepeatUntil, e.Away, e.Private);

    /// <summary>Checks the request and copies it onto the event; the problem to show, or null.</summary>
    private static string? Apply(CalendarEvent e, EventRequest req)
    {
        var title = req.Title?.Trim() ?? "";
        if (title.Length == 0) return "Give it a name.";
        if (title.Length > 80) return "Keep the name to 80 characters.";
        var place = Clean(req.Place);
        if (place?.Length > 120) return "Keep the place to 120 characters.";
        var notes = Clean(req.Notes);
        if (notes?.Length > 1000) return "Keep the notes to 1,000 characters.";
        var repeat = req.Repeat ?? "none";
        if (!Repeats.TryGetValue(repeat, out var gap)) return "Pick how it repeats.";

        // All day: whole days, the last one included. Otherwise to the minute.
        var start = req.AllDay ? req.Start.Date : Minute(req.Start);
        var end = req.AllDay ? req.End.Date : Minute(req.End);
        if (end < start) return req.AllDay ? "It can’t end before the day it starts." : "It can’t end before it starts.";
        var (firstDay, lastDay) = DaysOf(start, end, req.AllDay);
        var days = lastDay.DayNumber - firstDay.DayNumber + 1;
        if (days > MaxDays) return $"Keep one event to {MaxDays} days.";
        if (repeat != "none" && days > gap) return "It lasts longer than the time between its repeats.";
        if (repeat != "none" && req.RepeatUntil is { } until && until < DateOnly.FromDateTime(start)) return "Stop repeating on or after the first day.";

        e.Title = title;
        e.Start = DateTime.SpecifyKind(start, DateTimeKind.Unspecified);
        e.End = DateTime.SpecifyKind(end, DateTimeKind.Unspecified);
        e.AllDay = req.AllDay;
        e.Place = place;
        e.Notes = notes;
        e.Repeat = repeat;
        e.RepeatUntil = repeat == "none" ? null : req.RepeatUntil;
        e.Away = req.Away;
        e.Private = req.Private;
        return null;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static DateTime Minute(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0);

    /// <summary>The days an event covers, first and last (an event ending at midnight doesn't cover the next day).</summary>
    public static (DateOnly First, DateOnly Last) DaysOf(DateTime start, DateTime end, bool allDay)
    {
        var first = DateOnly.FromDateTime(start);
        var last = allDay ? DateOnly.FromDateTime(end) : DateOnly.FromDateTime(end > start ? end.AddTicks(-1) : start);
        return (first, last);
    }

    /// <summary>
    /// Each time the event happens that touches <paramref name="from"/> to <paramref name="to"/>, as its start and end
    /// (DECISIONS.md 371): its repeats start on the rule's days from the first day on, and each lasts as long as the first.
    /// </summary>
    public static IEnumerable<(DateTime Start, DateTime End)> Occurrences(CalendarEvent e, DateOnly from, DateOnly to)
    {
        var first = DateOnly.FromDateTime(e.Start);
        var length = e.End - e.Start;
        var (_, last) = DaysOf(e.Start, e.End, e.AllDay);
        var span = last.DayNumber - first.DayNumber; // extra days after the first
        var rule = e.Repeat switch
        {
            "daily" => RecurrenceRule.EveryDays(1, first),
            "weekly" => RecurrenceRule.EveryDays(7, first),
            "biweekly" => RecurrenceRule.EveryDays(14, first),
            "monthly" => RecurrenceRule.Monthly(first.Day),
            "yearly" => RecurrenceRule.Yearly(first.Month, first.Day),
            _ => null,
        };
        if (rule is null)
        {
            if (first <= to && last >= from) yield return (e.Start, e.End);
            yield break;
        }
        var search = from.AddDays(-span);
        var day = Repeat.FixedOnOrAfter(rule, search > first ? search : first);
        for (var n = 0; n < MaxOccurrences && day <= to && (e.RepeatUntil is not { } until || day <= until); n++)
        {
            var start = day.ToDateTime(TimeOnly.FromDateTime(e.Start));
            yield return (start, start + length);
            day = Repeat.FixedOnOrAfter(rule, day.AddDays(1));
        }
    }

    /// <summary>
    /// The days you're away from Days events marked Away, for planning pet care around them as around trips
    /// (plan 5.2, DECISIONS.md 372).
    /// </summary>
    public static async Task<List<(DateOnly From, DateOnly To)>> AwayDaysAsync(AppDbContext db, Guid householdId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var events = await db.CalendarEvents.AsNoTracking().Where(e => e.HouseholdId == householdId && e.Away).ToListAsync(ct);
        return events.SelectMany(e => Occurrences(e, from, to).Select(o => DaysOf(o.Start, o.End, e.AllDay))).ToList();
    }
}

/// <summary>
/// Your Days events on the timeline, and the events of each linked person who shares their calendar with you (never the
/// ones they mark private).
/// </summary>
public sealed class EventTimelineSource(AppDbContext db) : ITimelineSource
{
    public async Task<IReadOnlyList<TimelineItem>> ItemsAsync(Guid householdId, Guid viewerUserId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var items = new List<TimelineItem>();
        foreach (var e in await db.CalendarEvents.AsNoTracking().Where(e => e.HouseholdId == householdId).ToListAsync(ct))
            foreach (var (start, end) in DaysService.Occurrences(e, from, to))
                items.Add(Item(e, start, end, "days", $"event:{e.Id}:{start:yyyy-MM-dd}", $"#/days/event/{e.Id}", "days", null,
                    e.Away ? "away" : "event", e.Away ? string.Join(" · ", new[] { "Away", e.Place }.OfType<string>()) : e.Place));
        foreach (var sharer in await SharingService.SharedWithAsync(db, householdId, "days", ct))
            foreach (var e in await db.CalendarEvents.AsNoTracking().Where(e => e.HouseholdId == sharer.HouseholdId && !e.Private).ToListAsync(ct))
                foreach (var (start, end) in DaysService.Occurrences(e, from, to))
                    items.Add(Item(e, start, end, "people", $"event:{sharer.HouseholdId:N}:{e.Id}:{start:yyyy-MM-dd}", $"#/friends/{sharer.FriendId}", "person",
                        sharer.Name, "event", e.Place));
        return items;
    }

    /// <summary>
    /// A one-day all-day event has no end on the timeline; a longer one ends on its last day's midnight, like a trip's
    /// days.
    /// </summary>
    private static TimelineItem Item(CalendarEvent e, DateTime start, DateTime end, string source, string id, string link, string color, string? by,
        string kind, string? detail)
    {
        DateTime? until = e.AllDay ? (end.Date > start.Date ? end.Date : null) : end;
        return new TimelineItem(source, id, kind, e.Title, start, until, e.AllDay, detail, link, color, by);
    }
}

public static class DaysEndpoints
{
    public static void MapDaysEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/days").RequireAuthorization();

        g.MapGet("/events/{id:guid}", async (Guid id, HttpContext ctx, DaysService days, CancellationToken ct) =>
            await days.GetAsync(ctx.User.HouseholdId(), id, ct) is { } e ? Results.Ok(e) : Results.NotFound());

        g.MapPost("/events", async (EventRequest req, HttpContext ctx, DaysService days, CancellationToken ct) =>
            Answer(await days.AddAsync(ctx.User.HouseholdId(), ctx.User.UserId(), req, ct)));

        g.MapPut("/events/{id:guid}", async (Guid id, EventRequest req, HttpContext ctx, DaysService days, CancellationToken ct) =>
            Answer(await days.UpdateAsync(ctx.User.HouseholdId(), id, req, ct)));

        g.MapDelete("/events/{id:guid}", async (Guid id, HttpContext ctx, DaysService days, CancellationToken ct) =>
            await days.DeleteAsync(ctx.User.HouseholdId(), id, ct) ? Results.NoContent() : Results.NotFound());
    }

    private static IResult Answer((EventDto? Event, string? Problem) r) =>
        r.Problem is not null ? Results.Problem(r.Problem, statusCode: StatusCodes.Status400BadRequest)
        : r.Event is not null ? Results.Ok(r.Event)
        : Results.NotFound();
}
