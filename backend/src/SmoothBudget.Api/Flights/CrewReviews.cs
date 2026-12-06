using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Life;
using SmoothBudget.Core.Security;

namespace SmoothBudget.Api.Flights;

/// <param name="FirstDay">The trip's first day, while its schedule is still uploaded.</param>
public sealed record CrewReviewDto(int Year, int Month, string Key, string Code, DateOnly? FirstDay, IReadOnlyList<string> Tags, string? Notes, int? Rating, bool Skipped);
public sealed record CrewReviewRequest(int Year, int Month, string? Key, Guid CrewMemberId, IReadOnlyList<string>? Tags, string? Notes, int? Rating, bool Skipped);
public sealed record TripRefRequest(int Year, int Month, string? Key);
/// <param name="People">Everyone on the trip once (by their first seat), with your review and your latest from before.</param>
/// <param name="Done">How many of them you've reviewed or skipped.</param>
public sealed record CrewReviewPageDto(TripSummaryDto Trip, IReadOnlyList<TripCrewDto> People, int Done, IReadOnlyList<string> QuickTags);
public sealed record CrewMergeRequest(Guid OtherId);

/// <summary>What's sealed in a review: its tags and notes.</summary>
public sealed record ReviewContent(IReadOnlyList<string> Tags, string? Notes);

/// <summary>
/// Crew review (plan 5.4, L6; DECISIONS.md 394–395): after a trip, a task to review who you flew with, with quick tags,
/// notes and an optional private rating for each, or a skip. Tags and notes are sealed; everything is owner-only and
/// never logged. Two entries for the same person can be merged, and later schedules match the merged name.
/// </summary>
public sealed class CrewReviewService(AppDbContext db, TimeProvider clock, SecretBox secrets, FlightsService flights)
{
    /// <summary>A finished trip asks for its review for this many days; after that it can still be reviewed from its page.</summary>
    public const int AskDays = 30;
    public const int MaxTags = 8;
    public const int MaxTagLength = 40;
    public const int MaxNotes = 2000;

    public static readonly string[] QuickTags =
        ["Great to fly with", "Fun", "Helpful", "By the book", "Laid back", "Quiet", "Likes the window", "Has kids", "Has pets", "Commutes"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ReviewContent Unseal(string json) =>
        JsonSerializer.Deserialize<ReviewContent>(json, Json) is { } c ? c with { Tags = c.Tags ?? [] } : new ReviewContent([], null);

    public async Task<CrewReviewPageDto?> PageAsync(Guid householdId, int year, int month, string key, CancellationToken ct)
    {
        var trips = await flights.TripsAsync(householdId, ct);
        var trip = trips.FirstOrDefault(t => t.Year == year && t.Month == month && t.Pairing.Key == key);
        if (trip is null) return null;
        var people = (await flights.CrewOnAsync(householdId, trip, trips, ct)).DistinctBy(c => c.Id).ToList();
        return new CrewReviewPageDto(FlightsService.Summary(trip, await flights.NowLocalAsync(householdId, ct)), people, people.Count(p => p.Review is not null), QuickTags);
    }

    /// <summary>Saves (or, when it's empty, clears) your review of someone on a trip they were on.</summary>
    public async Task<(bool Found, string? Problem, CrewReviewDto? Review)> SaveAsync(Guid householdId, CrewReviewRequest req, CancellationToken ct)
    {
        var key = req.Key ?? "";
        var seated = await db.TripCrewSeats.AnyAsync(s => s.HouseholdId == householdId && s.Year == req.Year && s.Month == req.Month && s.PairingKey == key
            && s.CrewMemberId == req.CrewMemberId, ct);
        if (!seated) return (false, null, null);

        var tags = (req.Tags ?? []).Select(t => string.Join(' ', (t ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            .Where(t => t.Length > 0).DistinctBy(t => t.ToUpperInvariant()).ToList();
        if (tags.Count > MaxTags) return (true, $"Pick up to {MaxTags} tags.", null);
        if (tags.Any(t => t.Length > MaxTagLength)) return (true, $"Keep each tag under {MaxTagLength} characters.", null);
        var notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim();
        if (notes?.Length > MaxNotes) return (true, $"Keep notes under {MaxNotes} characters.", null);
        if (req.Rating is < 1 or > 5) return (true, "A rating is 1 to 5 stars.", null);

        var row = await db.CrewReviews.SingleOrDefaultAsync(r => r.HouseholdId == householdId && r.Year == req.Year && r.Month == req.Month
            && r.PairingKey == key && r.CrewMemberId == req.CrewMemberId, ct);
        var empty = !req.Skipped && tags.Count == 0 && notes is null && req.Rating is null;
        if (empty)
        {
            if (row is not null)
            {
                db.CrewReviews.Remove(row);
                await db.SaveChangesAsync(ct);
            }
            return (true, null, null);
        }
        if (row is null)
            db.CrewReviews.Add(row = new CrewReview { Id = Guid.NewGuid(), HouseholdId = householdId, Year = req.Year, Month = req.Month, PairingKey = key, CrewMemberId = req.CrewMemberId });
        // A skip keeps nothing else.
        row.Skipped = req.Skipped;
        row.Rating = req.Skipped ? null : req.Rating;
        row.ContentEncrypted = req.Skipped || (tags.Count == 0 && notes is null) ? null : secrets.Encrypt(JsonSerializer.Serialize(new ReviewContent(tags, notes), Json));
        row.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        var trip = (await flights.TripsAsync(householdId, ct)).FirstOrDefault(t => t.Year == req.Year && t.Month == req.Month && t.Pairing.Key == key);
        return (true, null, flights.Open(row, trip));
    }

    /// <summary>Skips everyone on the trip you haven't reviewed, which finishes its task.</summary>
    public async Task<bool> SkipRestAsync(Guid householdId, TripRefRequest req, CancellationToken ct)
    {
        var key = req.Key ?? "";
        var ids = await db.TripCrewSeats.Where(s => s.HouseholdId == householdId && s.Year == req.Year && s.Month == req.Month && s.PairingKey == key)
            .Select(s => s.CrewMemberId).Distinct().ToListAsync(ct);
        if (ids.Count == 0) return false;
        var done = await db.CrewReviews.Where(r => r.HouseholdId == householdId && r.Year == req.Year && r.Month == req.Month && r.PairingKey == key)
            .Select(r => r.CrewMemberId).ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var id in ids.Except(done))
            db.CrewReviews.Add(new CrewReview { Id = Guid.NewGuid(), HouseholdId = householdId, Year = req.Year, Month = req.Month, PairingKey = key, CrewMemberId = id, Skipped = true, UpdatedUtc = now });
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Merges another entry into this one (the same person under two names): their trips and reviews move here, and their
    /// name becomes another name for this person, so later schedules match it. Where both have a review of one trip, a
    /// written one beats a skip, and then this one's wins.
    /// </summary>
    public async Task<(bool Found, string? Problem)> MergeAsync(Guid householdId, Guid id, Guid otherId, CancellationToken ct)
    {
        if (id == otherId) return (true, "Pick someone else to merge.");
        var keep = await db.CrewMembers.SingleOrDefaultAsync(c => c.HouseholdId == householdId && c.Id == id, ct);
        var other = await db.CrewMembers.SingleOrDefaultAsync(c => c.HouseholdId == householdId && c.Id == otherId, ct);
        if (keep is null || other is null) return (false, null);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var seats = await db.TripCrewSeats.Where(s => s.HouseholdId == householdId && (s.CrewMemberId == id || s.CrewMemberId == otherId)).ToListAsync(ct);
        foreach (var s in seats.Where(s => s.CrewMemberId == otherId))
        {
            if (seats.FirstOrDefault(k => k.CrewMemberId == id && k.Year == s.Year && k.Month == s.Month && k.PairingKey == s.PairingKey && k.Position == s.Position) is { } same)
            {
                same.Legs = string.Join(',', same.Legs.Split(',').Concat(s.Legs.Split(',')).Where(x => x.Length > 0).Distinct().OrderBy(x => int.TryParse(x, out var n) ? n : 0));
                db.TripCrewSeats.Remove(s);
            }
            else s.CrewMemberId = id;
        }
        var reviews = await db.CrewReviews.Where(r => r.HouseholdId == householdId && (r.CrewMemberId == id || r.CrewMemberId == otherId)).ToListAsync(ct);
        foreach (var r in reviews.Where(r => r.CrewMemberId == otherId))
        {
            if (reviews.FirstOrDefault(k => k.CrewMemberId == id && k.Year == r.Year && k.Month == r.Month && k.PairingKey == r.PairingKey) is { } same)
            {
                if (same.Skipped && !r.Skipped) (same.ContentEncrypted, same.Rating, same.Skipped, same.UpdatedUtc) = (r.ContentEncrypted, r.Rating, false, r.UpdatedUtc);
                db.CrewReviews.Remove(r);
            }
            else r.CrewMemberId = id;
        }
        foreach (var a in await db.CrewAliases.Where(a => a.HouseholdId == householdId && a.CrewMemberId == otherId).ToListAsync(ct))
            a.CrewMemberId = id;
        await db.SaveChangesAsync(ct);

        db.CrewMembers.Remove(other);
        await db.SaveChangesAsync(ct);
        db.CrewAliases.Add(new CrewAlias { Id = Guid.NewGuid(), HouseholdId = householdId, CrewMemberId = id, NameKey = other.NameKey });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (true, null);
    }

    /// <summary>"Review your crew from D121": each trip with crew that ended in the last 30 days and still has someone to review.</summary>
    public async Task<List<TaskItem>> TasksAsync(Guid householdId, CancellationToken ct)
    {
        var now = await flights.NowLocalAsync(householdId, ct);
        var ended = (await flights.TripsAsync(householdId, ct)).Where(t => !t.Dropped && t.End < now && t.End >= now.AddDays(-AskDays)).ToList();
        if (ended.Count == 0) return [];
        var months = ended.Select(t => t.Year * 100 + t.Month).Distinct().ToList();
        var seats = await db.TripCrewSeats.AsNoTracking().Where(s => s.HouseholdId == householdId && months.Contains(s.Year * 100 + s.Month))
            .Select(s => new { s.Year, s.Month, s.PairingKey, s.CrewMemberId }).Distinct().ToListAsync(ct);
        var reviewed = await db.CrewReviews.AsNoTracking().Where(r => r.HouseholdId == householdId && months.Contains(r.Year * 100 + r.Month))
            .Select(r => new { r.Year, r.Month, r.PairingKey, r.CrewMemberId }).ToListAsync(ct);
        var items = new List<TaskItem>();
        foreach (var t in ended)
        {
            var people = seats.Where(s => s.Year == t.Year && s.Month == t.Month && s.PairingKey == t.Pairing.Key).Select(s => s.CrewMemberId).ToHashSet();
            if (people.Count == 0) continue;
            var done = reviewed.Count(r => r.Year == t.Year && r.Month == t.Month && r.PairingKey == t.Pairing.Key && people.Contains(r.CrewMemberId));
            if (done >= people.Count) continue;
            var days = t.FirstDay == t.LastDay ? Day(t.FirstDay) : $"{Day(t.FirstDay)} – {Day(t.LastDay)}";
            var detail = done == 0 ? $"{days} · {people.Count} {(people.Count == 1 ? "person" : "people")}" : $"{days} · {people.Count - done} left";
            items.Add(new TaskItem("flights", $"crew:{t.Year}-{t.Month:00}:{t.Pairing.Key}", $"Review your crew from {t.Pairing.Code}", detail,
                t.LastDay.AddDays(1), "todo", new TaskProgress(done, people.Count), ReviewLink(t.Year, t.Month, t.Pairing.Key), false));
        }
        return items;
    }

    private static string Day(DateOnly d) => d.ToString("ddd, MMM d", CultureInfo.InvariantCulture);

    public static string ReviewLink(int year, int month, string key) => $"#/flights/review/{year}-{month:00}/{Uri.EscapeDataString(key)}";
}

/// <summary>Flights' tasks on Home and in Quests (plan 5.4): a crew review after each trip. It's done when everyone is reviewed or skipped.</summary>
public sealed class CrewReviewTaskSource(CrewReviewService reviews) : ITaskSource
{
    public async Task<IReadOnlyList<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct) => await reviews.TasksAsync(householdId, ct);
}
