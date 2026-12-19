using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;

namespace SmoothBudget.Api.Shared;

/// <summary>Something one linked account can share with the other, one row on a person's sharing page.</summary>
/// <param name="App">The key stored on <see cref="ConnectionShare.App"/>.</param>
/// <param name="Label">The row's name ("Your trips").</param>
/// <param name="About">What the other person sees, and what they never see.</param>
/// <param name="Theirs">How it reads from their side ("their trips").</param>
public sealed record ShareableApp(string App, string Label, string About, string Theirs);

/// <summary>A share that reached you: who it's from (as you know them), and the share itself.</summary>
public sealed record SharedFrom(Guid HouseholdId, Guid FriendId, string Name, Guid ShareId, string? ItemId, string? Level);

/// <summary>One row of a person's sharing page: what you share with them, and what they share with you.</summary>
/// <param name="Mine">Your share with them: null (off), "requested" (waiting for them), "accepted" or "declined".</param>
/// <param name="Theirs">Their share with you: null (off), "requested" (waiting for you), "accepted" or "declined".</param>
public sealed record SharingRowDto(string App, string Label, string About, string TheirsLabel, string? Mine, string? Theirs);

/// <summary>A person's sharing page. Money is always shared with a linked person the way it was before (DECISIONS.md 205).</summary>
public sealed record PersonSharingDto(bool Linked, IReadOnlyList<SharingRowDto> Apps);

public sealed record ShareOnRequest(bool On);
public sealed record ShareAnswerRequest(bool Accept);

/// <summary>
/// Sharing between linked accounts (Smooth Life plan 4.4, DECISIONS.md 335). Each side turns on only what it shares; the
/// other side sees a request and accepts or declines it; nothing shows until it's accepted. Unlinking deletes every share
/// between the two. <see cref="SharedWithAsync"/> is the one filter every timeline and task source uses to read what
/// others share, so there's one place to get it right.
/// </summary>
public sealed class SharingService(AppDbContext db, TimeProvider clock)
{
    /// <summary>
    /// What can be shared today. Budget's money sharing isn't here: it works as it always has for a linked person. Each
    /// later sub app adds its row (Days, Pets, Quests) when it's built.
    /// </summary>
    public static readonly IReadOnlyList<ShareableApp> Apps =
    [
        new("flights", "Your trips", "Your trip days, with report and release times. Never pay, crew or notes.", "their trips"),
        new("flightslive", "Your flights", "Your flight numbers, cities and times, so they can follow your flights live. Never pay, crew, hotels or notes.", "their flights"),
        new("days", "Your calendar", "Your events in Days, with their times and places. Never the ones you mark private.", "their calendar"),
    ];

    public static ShareableApp? Find(string app) => Apps.FirstOrDefault(a => a.App == app);

    /// <summary>
    /// The one filter (plan 4.4): every accepted share of <paramref name="app"/> made with <paramref name="viewer"/> on a
    /// link that's still active, with the sharer named as the viewer knows them.
    /// </summary>
    public static async Task<List<SharedFrom>> SharedWithAsync(AppDbContext db, Guid viewer, string app, CancellationToken ct) =>
        await (from s in db.ConnectionShares.AsNoTracking()
               where s.ToHouseholdId == viewer && s.App == app && s.Status == ShareStatus.Accepted
               join l in db.HouseholdLinks on s.LinkId equals l.Id
               where l.EndedUtc == null
               join f in db.Friends on s.LinkId equals f.LinkId
               where f.HouseholdId == viewer
               select new SharedFrom(s.HouseholdId, f.Id, f.Name, s.Id, s.ItemId, s.Level)).ToListAsync(ct);

    /// <summary>Shares waiting for <paramref name="viewer"/> to accept or decline, on links still active.</summary>
    public static async Task<List<(SharedFrom From, string App)>> RequestsForAsync(AppDbContext db, Guid viewer, CancellationToken ct) =>
        (await (from s in db.ConnectionShares.AsNoTracking()
                where s.ToHouseholdId == viewer && s.Status == ShareStatus.Requested
                join l in db.HouseholdLinks on s.LinkId equals l.Id
                where l.EndedUtc == null
                join f in db.Friends on s.LinkId equals f.LinkId
                where f.HouseholdId == viewer
                select new { From = new SharedFrom(s.HouseholdId, f.Id, f.Name, s.Id, s.ItemId, s.Level), s.App }).ToListAsync(ct))
        .Select(x => (x.From, x.App)).ToList();

    public async Task<PersonSharingDto?> GetAsync(Guid householdId, Guid friendId, CancellationToken ct)
    {
        var friend = await db.Friends.AsNoTracking().SingleOrDefaultAsync(f => f.Id == friendId && f.HouseholdId == householdId, ct);
        if (friend is null) return null;
        var shares = friend.LinkId is { } linkId
            ? await db.ConnectionShares.AsNoTracking().Where(s => s.LinkId == linkId && s.ItemId == null).ToListAsync(ct)
            : [];
        string? Status(Func<ConnectionShare, bool> side, string app) =>
            shares.FirstOrDefault(s => s.App == app && side(s)) is { } s ? s.Status.ToString().ToLowerInvariant() : null;
        return new PersonSharingDto(friend.LinkId is not null, Apps.Select(a => new SharingRowDto(a.App, a.Label, a.About, a.Theirs,
            Status(s => s.HouseholdId == householdId, a.App), Status(s => s.ToHouseholdId == householdId, a.App))).ToList());
    }

    /// <summary>
    /// Turns your share of <paramref name="app"/> with this person on (a request they answer; asking again after a no
    /// asks again) or off (gone at once, from their side too).
    /// </summary>
    public async Task<SharedResult> SetMineAsync(Guid householdId, Guid friendId, string app, bool on, CancellationToken ct)
    {
        if (Find(app) is null) return SharedResult.Missing;
        var (link, problem) = await LinkAsync(householdId, friendId, ct);
        if (link is null) return problem!;
        var row = await db.ConnectionShares.SingleOrDefaultAsync(s => s.LinkId == link.Id && s.HouseholdId == householdId && s.App == app && s.ItemId == null, ct);
        if (!on)
        {
            if (row is not null) db.ConnectionShares.Remove(row);
        }
        else if (row is null)
            db.ConnectionShares.Add(new ConnectionShare
            {
                Id = Guid.NewGuid(), LinkId = link.Id, HouseholdId = householdId, ToHouseholdId = Other(link, householdId), App = app,
                Status = ShareStatus.Requested, CreatedUtc = clock.GetUtcNow().UtcDateTime,
            });
        else if (row.Status == ShareStatus.Declined)
        {
            row.Status = ShareStatus.Requested;
            row.AnsweredUtc = null;
        }
        await db.SaveChangesAsync(ct);
        return SharedResult.Ok;
    }

    /// <summary>Accepts or declines what this person shares with you. Declining something you'd accepted hides it again.</summary>
    public async Task<SharedResult> AnswerAsync(Guid householdId, Guid friendId, string app, bool accept, CancellationToken ct)
    {
        if (Find(app) is null) return SharedResult.Missing;
        var (link, problem) = await LinkAsync(householdId, friendId, ct);
        if (link is null) return problem!;
        var row = await db.ConnectionShares.SingleOrDefaultAsync(s => s.LinkId == link.Id && s.ToHouseholdId == householdId && s.App == app && s.ItemId == null, ct);
        if (row is null) return SharedResult.No("They aren't sharing that with you.");
        row.Status = accept ? ShareStatus.Accepted : ShareStatus.Declined;
        row.AnsweredUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return SharedResult.Ok;
    }

    /// <summary>Every share between two accounts, both ways: called when they unlink (plan 4.4: unlinking stops everything).</summary>
    public static Task DeleteForLinkAsync(AppDbContext db, Guid linkId, CancellationToken ct) =>
        db.ConnectionShares.Where(s => s.LinkId == linkId).ExecuteDeleteAsync(ct);

    private async Task<(HouseholdLink? Link, SharedResult? Problem)> LinkAsync(Guid householdId, Guid friendId, CancellationToken ct)
    {
        var friend = await db.Friends.AsNoTracking().SingleOrDefaultAsync(f => f.Id == friendId && f.HouseholdId == householdId, ct);
        if (friend is null) return (null, SharedResult.Missing);
        var link = friend.LinkId is { } id ? await db.HouseholdLinks.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id && l.EndedUtc == null, ct) : null;
        return link is null ? (null, SharedResult.No($"{friend.Name} doesn't have a linked account, so there's nothing to share with them yet.")) : (link, null);
    }

    private static Guid Other(HouseholdLink link, Guid me) => link.HouseholdAId == me ? link.HouseholdBId : link.HouseholdAId;
}
