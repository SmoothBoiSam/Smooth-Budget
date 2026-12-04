using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Life;
using SmoothBudget.Api.Seeding;

namespace SmoothBudget.Api.Days;

/// <summary>Whether your feed is on, since when, and when a calendar app last read it.</summary>
public sealed record FeedStatusDto(bool On, DateTime? CreatedUtc, DateTime? LastReadUtc);

/// <summary>A new feed link. It's shown this once: only its hash is kept.</summary>
public sealed record FeedLinkDto(string Url, DateTime CreatedUtc);

/// <summary>
/// The private calendar feed (Smooth Life plan 5.2, DECISIONS.md 376): an iCalendar file at a secret address that Apple
/// or Google Calendar subscribes to, so Smooth Life's dates show next to everything else. Read-only; a new link stops the
/// old one at once.
/// </summary>
public sealed class CalendarFeedService(AppDbContext db, TimelineService timeline, TimeProvider clock)
{
    /// <summary>How far back and ahead the feed reaches.</summary>
    public const int DaysBack = 30, DaysAhead = 180;

    public async Task<FeedStatusDto> StatusAsync(Guid userId, CancellationToken ct) =>
        await db.CalendarFeeds.AsNoTracking().Where(f => f.UserId == userId).Select(f => new FeedStatusDto(true, f.CreatedUtc, f.LastReadUtc)).SingleOrDefaultAsync(ct)
        ?? new FeedStatusDto(false, null, null);

    /// <summary>Makes a new link, replacing any you had. Returns the token, to be put in the address once.</summary>
    public async Task<(string Token, DateTime CreatedUtc)> NewAsync(Guid householdId, Guid userId, CancellationToken ct)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var now = clock.GetUtcNow().UtcDateTime;
        await db.CalendarFeeds.Where(f => f.UserId == userId).ExecuteDeleteAsync(ct);
        db.CalendarFeeds.Add(new CalendarFeed { Id = Guid.NewGuid(), HouseholdId = householdId, UserId = userId, TokenHash = Hash(token), CreatedUtc = now });
        await db.SaveChangesAsync(ct);
        return (token, now);
    }

    public async Task OffAsync(Guid userId, CancellationToken ct) => await db.CalendarFeeds.Where(f => f.UserId == userId).ExecuteDeleteAsync(ct);

    /// <summary>The feed for a token, or null when there's no such feed (a reset or turned-off link).</summary>
    public async Task<string?> IcsAsync(string token, string baseUrl, CancellationToken ct)
    {
        var feed = await db.CalendarFeeds.SingleOrDefaultAsync(f => f.TokenHash == Hash(token), ct);
        if (feed is null) return null;
        var zoneId = await db.Households.Where(h => h.Id == feed.HouseholdId).Select(h => h.TimeZoneId).SingleAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var today = HomeSummaryService.TodayIn(zoneId, clock);
        var items = await timeline.ItemsAsync(feed.HouseholdId, feed.UserId, today.AddDays(-DaysBack), today.AddDays(DaysAhead), ct);
        feed.LastReadUtc = now;
        await db.SaveChangesAsync(ct);
        // Only your own things: what others share with you stays in Smooth Life, not in another company's calendar.
        return Ics(items.Where(i => i.SharedBy is null), TimeZoneInfo.FindSystemTimeZoneById(zoneId), baseUrl, now);
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Timeline items as an iCalendar file (RFC 5545): whole days as dates, times in UTC.</summary>
    public static string Ics(IEnumerable<TimelineItem> items, TimeZoneInfo zone, string baseUrl, DateTime nowUtc)
    {
        var sb = new StringBuilder();
        void Line(string text) => Fold(sb, text);
        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//Smooth Life//Days//EN");
        Line("CALSCALE:GREGORIAN");
        Line("METHOD:PUBLISH");
        Line("X-WR-CALNAME:Smooth Life");
        Line("X-PUBLISHED-TTL:PT1H");
        Line("REFRESH-INTERVAL;VALUE=DURATION:PT1H");
        var stamp = nowUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        foreach (var i in items)
        {
            Line("BEGIN:VEVENT");
            Line($"UID:{Uid(i)}@smoothlife");
            Line($"DTSTAMP:{stamp}");
            if (i.AllDay)
            {
                Line($"DTSTART;VALUE=DATE:{i.Start:yyyyMMdd}");
                Line($"DTEND;VALUE=DATE:{(i.End ?? i.Start).Date.AddDays(1):yyyyMMdd}"); // the day after the last: iCalendar's end is exclusive
            }
            else
            {
                Line($"DTSTART:{Utc(i.Start, zone)}");
                Line($"DTEND:{Utc(i.End ?? i.Start, zone)}");
            }
            Line($"SUMMARY:{Escape(i.Title)}");
            var notes = new List<string>();
            if (i.Detail is { Length: > 0 } detail && i.Kind != "event") notes.Add(detail);
            foreach (var p in i.Parts ?? [])
                notes.Add($"{(p.Deadhead ? "DH " : "")}{p.Label} {p.From} → {p.To} {Time(p.Start)} – {Time(p.End)}");
            if (notes.Count > 0) Line($"DESCRIPTION:{Escape(string.Join("\n", notes))}");
            if (i.Kind == "event" && i.Detail is { Length: > 0 } place) Line($"LOCATION:{Escape(place)}");
            Line($"URL:{baseUrl}/{i.Link}");
            Line("END:VEVENT");
        }
        Line("END:VCALENDAR");
        return sb.ToString();
    }

    private static string Time(DateTime t) => t.ToString("h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>A stable id from the item's source and id: the same thing keeps its place in the phone's calendar.</summary>
    private static string Uid(TimelineItem i) => $"{i.Source}-{i.SourceId}".Replace(':', '-');

    /// <summary>A local time as UTC. A time skipped by the clocks going forward counts from the hour after.</summary>
    private static string Utc(DateTime local, TimeZoneInfo zone)
    {
        var t = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(t)) t = t.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(t, zone).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\\n").Replace("\n", "\\n");

    /// <summary>Writes a line ended with CRLF, folded at 75 bytes without splitting a character (RFC 5545 3.1).</summary>
    private static void Fold(StringBuilder sb, string line)
    {
        var bytes = 0;
        var first = true;
        foreach (var rune in line.EnumerateRunes())
        {
            var n = rune.Utf8SequenceLength;
            if (bytes + n > (first ? 75 : 74))
            {
                sb.Append("\r\n ");
                bytes = 0;
                first = false;
            }
            sb.Append(rune.ToString());
            bytes += n;
        }
        sb.Append("\r\n");
    }
}

public static class CalendarFeedEndpoints
{
    public static void MapCalendarFeedEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/days/feed").RequireAuthorization();

        g.MapGet("", async (HttpContext ctx, CalendarFeedService feeds, CancellationToken ct) => Results.Ok(await feeds.StatusAsync(ctx.User.UserId(), ct)));

        // A new link (it replaces the old one): shown once. Off in the demo, like other things that reach outside the app.
        g.MapPost("", async (HttpContext ctx, CalendarFeedService feeds, CancellationToken ct) =>
        {
            var (token, created) = await feeds.NewAsync(ctx.User.HouseholdId(), ctx.User.UserId(), ct);
            return Results.Ok(new FeedLinkDto($"{BaseUrl(ctx.Request)}/api/days/feed/{token}.ics", created));
        }).NotInDemo();

        g.MapDelete("", async (HttpContext ctx, CalendarFeedService feeds, CancellationToken ct) =>
        {
            await feeds.OffAsync(ctx.User.UserId(), ct);
            return Results.NoContent();
        }).NotInDemo();

        // The feed itself, for a calendar app: no sign-in, the secret address is the key.
        app.MapGet("/api/days/feed/{file}", async (string file, HttpContext ctx, CalendarFeedService feeds, CancellationToken ct) =>
        {
            if (!file.EndsWith(".ics", StringComparison.Ordinal)) return Results.NotFound();
            var ics = await feeds.IcsAsync(file[..^4], BaseUrl(ctx.Request), ct);
            if (ics is null) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "private, max-age=900";
            return Results.Text(ics, "text/calendar; charset=utf-8");
        }).AllowAnonymous();
    }

    private static string BaseUrl(HttpRequest r) => $"{r.Scheme}://{r.Host}";
}
