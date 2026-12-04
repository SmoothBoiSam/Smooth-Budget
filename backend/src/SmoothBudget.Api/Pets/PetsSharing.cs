using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Shared;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Pets;

/// <summary>Who shares a pet you see, and what you can do with it (DECISIONS.md 367).</summary>
/// <param name="Level">"see" (its care, log and growth) or "care" (you can also log its care and cover it while they're away).</param>
/// <param name="ShareId">On a pet: its share, to stop seeing it.</param>
public sealed record PetOwnerDto(Guid FriendId, string Name, string Level, Guid? ShareId = null);

/// <summary>One of your pet's shares with a connection.</summary>
/// <param name="Status">"requested" (waiting for them), "accepted" or "declined".</param>
public sealed record PetShareDto(Guid FriendId, string Name, string Level, string Status);

/// <summary>A linked person you can share a pet with.</summary>
public sealed record ConnectionDto(Guid FriendId, string Name);

/// <summary>A pet someone wants to share with you, waiting for your yes or no.</summary>
public sealed record PetShareRequestDto(Guid ShareId, Guid FriendId, string From, Guid PetId, string PetName, string Species, string Level);

/// <summary>
/// Before a trip (plan 5.1, DECISIONS.md 369): a routine that falls due while you're away and can't wait until you're
/// back, with who could cover it.
/// </summary>
/// <param name="From">The first day of the time away it falls in.</param>
/// <param name="To">Its last day.</param>
/// <param name="Days">The days it falls due then.</param>
/// <param name="Carers">Connections who can care for every pet it's for.</param>
/// <param name="AssignedTo">Who's covering it, when it's assigned.</param>
public sealed record AwayItemDto(
    Guid RoutineId, string Name, IReadOnlyList<string> PetNames, DateOnly From, DateOnly To, IReadOnlyList<DateOnly> Days, IReadOnlyList<ConnectionDto> Carers,
    Guid? AssignmentId, string? AssignedTo);

/// <param name="Level">"see", "care", or null to stop sharing.</param>
public sealed record PetShareRequest(Guid FriendId, string? Level);

public sealed record PetShareAnswerRequest(bool Accept);

public sealed record AssignRequest(Guid RoutineId, DateOnly From, DateOnly To, Guid FriendId);

/// <summary>
/// Sharing a pet with a connection, and care they cover while you're away (Smooth Life plan 4.4 and 5.1, DECISIONS.md
/// 367-369). Each pet is shared on its own, as a request the other side accepts. Everything a connection sees is read
/// through <see cref="SharingService.SharedWithAsync"/>, the one filter.
/// </summary>
public sealed partial class PetsService
{
    public const string PetsApp = "pets";
    /// <summary>How far ahead the before-a-trip list looks.</summary>
    public const int AwayDays = 14;
    public const int MaxAssignDays = 60;

    private sealed record Conn(Guid FriendId, string Name, Guid HouseholdId, Guid LinkId);

    private sealed record ActiveAssignment(Guid Id, Guid RoutineId, DateOnly From, DateOnly To, Guid ToHouseholdId);

    /// <summary>A sharer's pets as you see them: planned on their home days, with their log.</summary>
    private sealed record SharedBlock(SharedFrom From, List<PetDto> Pets, List<(CareRoutine Routine, RoutineDto Dto)> Routines, List<LogDto> Log);

    /// <summary>Your linked people, on links still active.</summary>
    private async Task<List<Conn>> ConnectionsAsync(Guid householdId, CancellationToken ct) =>
        (await (from f in db.Friends.AsNoTracking()
                where f.HouseholdId == householdId && f.LinkId != null
                join l in db.HouseholdLinks on f.LinkId equals l.Id
                where l.EndedUtc == null
                select new { f.Id, f.Name, LinkId = l.Id, l.HouseholdAId, l.HouseholdBId }).ToListAsync(ct))
        .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        .Select(x => new Conn(x.Id, x.Name, x.HouseholdAId == householdId ? x.HouseholdBId : x.HouseholdAId, x.LinkId))
        .ToList();

    /// <summary>Who can care for which of <paramref name="owner"/>'s pets: accepted "Can care" shares on active links.</summary>
    private async Task<HashSet<(Guid To, Guid Pet)>> CareSharesAsync(Guid owner, CancellationToken ct)
    {
        var rows = await (from s in db.ConnectionShares.AsNoTracking()
                          where s.HouseholdId == owner && s.App == PetsApp && s.Status == ShareStatus.Accepted && s.Level == "care"
                          join l in db.HouseholdLinks on s.LinkId equals l.Id
                          where l.EndedUtc == null
                          select new { s.ToHouseholdId, s.ItemId }).ToListAsync(ct);
        return rows.Select(r => (r.ToHouseholdId, Id: Guid.TryParse(r.ItemId, out var id) ? id : Guid.Empty))
            .Where(r => r.Id != Guid.Empty).Select(r => (r.ToHouseholdId, r.Id)).ToHashSet();
    }

    /// <summary>A connection can cover a routine only if they can care for every pet it's for.</summary>
    private static bool CanCover(CareRoutine r, Guid to, HashSet<(Guid To, Guid Pet)> care) => r.PetIds.Count > 0 && r.PetIds.All(p => care.Contains((to, p)));

    /// <summary>Assignments still in effect: not long gone, and to someone who can still care for every pet.</summary>
    private async Task<List<ActiveAssignment>> AssignmentsAsync(Guid owner, IReadOnlyList<CareRoutine> routines, HashSet<(Guid To, Guid Pet)> care, DateOnly today,
        CancellationToken ct)
    {
        var since = today.AddDays(-MaxAssignDays);
        var rows = await db.CareAssignments.AsNoTracking().Where(a => a.HouseholdId == owner && a.To >= since).ToListAsync(ct);
        return rows.Where(a => routines.FirstOrDefault(r => r.Id == a.RoutineId) is { } r && CanCover(r, a.ToHouseholdId, care))
            .Select(a => new ActiveAssignment(a.Id, a.RoutineId, a.From, a.To, a.ToHouseholdId)).ToList();
    }

    /// <summary>Your pets' shares, by pet.</summary>
    private async Task<Dictionary<Guid, List<PetShareDto>>> OwnSharesAsync(Guid owner, List<Conn> conns, CancellationToken ct)
    {
        var byLink = conns.ToDictionary(c => c.LinkId);
        var links = byLink.Keys.ToList();
        var rows = await db.ConnectionShares.AsNoTracking().Where(s => s.HouseholdId == owner && s.App == PetsApp && links.Contains(s.LinkId)).ToListAsync(ct);
        return rows.Where(s => Guid.TryParse(s.ItemId, out _))
            .GroupBy(s => Guid.Parse(s.ItemId!))
            .ToDictionary(g => g.Key, g => g.Select(s => new PetShareDto(byLink[s.LinkId].FriendId, byLink[s.LinkId].Name, s.Level ?? "see",
                s.Status.ToString().ToLowerInvariant())).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>Pets people want to share with you, waiting for your answer.</summary>
    private async Task<List<PetShareRequestDto>> PetRequestsAsync(Guid viewer, CancellationToken ct)
    {
        var requests = (await SharingService.RequestsForAsync(db, viewer, ct)).Where(r => r.App == PetsApp && Guid.TryParse(r.From.ItemId, out _)).ToList();
        var ids = requests.Select(r => Guid.Parse(r.From.ItemId!)).ToList();
        var pets = await db.Pets.AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        return requests
            .SelectMany(r => pets.Where(p => p.Id == Guid.Parse(r.From.ItemId!) && p.HouseholdId == r.From.HouseholdId)
                .Select(p => new PetShareRequestDto(r.From.ShareId, r.From.FriendId, r.From.Name, p.Id, p.Name, p.Species, r.From.Level ?? "see")))
            .ToList();
    }

    /// <summary>
    /// Every pet shared with you, grouped by who shares it: planned on their home days, with their log. Only the shared
    /// pets, the routines for them (naming only them) and their log entries come across.
    /// </summary>
    private async Task<List<SharedBlock>> SharedAsync(Guid viewer, Guid viewerUserId, CancellationToken ct)
    {
        var blocks = new List<SharedBlock>();
        foreach (var group in (await SharingService.SharedWithAsync(db, viewer, PetsApp, ct)).GroupBy(s => s.HouseholdId))
        {
            var from = group.First();
            var byPet = group.Where(s => Guid.TryParse(s.ItemId, out _)).GroupBy(s => Guid.Parse(s.ItemId!)).ToDictionary(g => g.Key, g => g.First());
            var levels = byPet.ToDictionary(x => x.Key, x => x.Value.Level == "care" ? "care" : "see");
            var owner = await db.Households.AsNoTracking().SingleAsync(h => h.Id == from.HouseholdId, ct);
            var today = HomeSummaryService.TodayIn(owner.TimeZoneId, clock);
            var all = await RoutinesAsync(owner.Id, ct);
            var pets = (await PetDtosAsync(owner.Id, today, all, ct)).Where(p => levels.ContainsKey(p.Id))
                .Select(p => p with { Owner = new PetOwnerDto(from.FriendId, from.Name, levels[p.Id], byPet[p.Id].ShareId) }).ToList();
            if (pets.Count == 0) continue;
            var ids = pets.Select(p => p.Id).ToHashSet();
            var routines = all.Where(r => r.PetIds.Any(ids.Contains)).ToList();
            var assigned = await AssignmentsAsync(owner.Id, routines, await CareSharesAsync(owner.Id, ct), today, ct);
            var planned = (await PlanAsync(owner, today, routines, pets, assigned, to => to == viewer ? (null, true) : ("someone else", false), null, ct))
                .Select(x => (x.Routine, x.Dto with
                {
                    PetIds = x.Dto.PetIds.Where(ids.Contains).ToList(),
                    Owner = new PetOwnerDto(from.FriendId, from.Name, x.Routine.PetIds.All(p => levels.GetValueOrDefault(p) == "care") ? "care" : "see"),
                }))
                .ToList();
            var routineIds = routines.Select(r => r.Id).ToList();
            var log = (await db.CareLogs.AsNoTracking()
                    .Where(l => l.HouseholdId == owner.Id && ((l.PetId != null && ids.Contains(l.PetId.Value)) || (l.PetId == null && l.RoutineId != null && routineIds.Contains(l.RoutineId.Value))))
                    .OrderByDescending(l => l.On).ThenByDescending(l => l.CreatedUtc).Take(LogShown)
                    .ToListAsync(ct))
                .Select(l => new LogDto(l.Id, l.RoutineId, l.PetId, l.Kind, l.On, l.Outcome, l.ByUserId == viewerUserId, l.Prey, l.LengthInches, l.WeightGrams, l.Notes,
                    l.ByUserId == viewerUserId || l.ByUserId is null ? null : l.ByName ?? from.Name))
                .ToList();
            blocks.Add(new SharedBlock(from, pets, planned, log));
        }
        return blocks;
    }

    /// <summary>
    /// Care others share with you that's yours to do (for the task list and the timeline): every routine assigned to you,
    /// and the pets you can see.
    /// </summary>
    public async Task<(List<PlannedRoutine> Assigned, List<PetDto> Pets)> SharedWithYouAsync(Guid viewer, Guid viewerUserId, CancellationToken ct)
    {
        var blocks = await SharedAsync(viewer, viewerUserId, ct);
        var assigned = blocks.SelectMany(b => b.Routines.Where(x => x.Dto.Next.AssignedToYou)
                .Select(x => new PlannedRoutine(x.Routine, x.Dto.Next, b.Pets.Where(p => x.Dto.PetIds.Contains(p.Id)).Select(p => p.Name).ToList(), b.From.Name)))
            .ToList();
        return (assigned, blocks.SelectMany(b => b.Pets).ToList());
    }

    /// <summary>
    /// Before a trip (plan 5.1, DECISIONS.md 369): each routine that falls due on a day you're away in the next
    /// <see cref="AwayDays"/> days and can't be moved to a day you're home inside its leeway, with who could cover it.
    /// </summary>
    private List<AwayItemDto> Away(List<(CareRoutine Routine, RoutineDto Dto)> planned, IReadOnlyList<PetDto> pets, DateOnly today, Func<DateOnly, DayStatus> home,
        List<Conn> conns, HashSet<(Guid To, Guid Pet)> care, IReadOnlyList<ActiveAssignment> assigned)
    {
        var end = today.AddDays(AwayDays - 1);
        DayStatus Ahead(DateOnly d) => d < today ? DayStatus.Away : home(d);
        var names = pets.ToDictionary(p => p.Id, p => p.Name);
        var items = new List<AwayItemDto>();
        foreach (var (r, dto) in planned)
        {
            var rule = Rule(WithGuide(r, pets).Routine);
            var occurrences = new List<PlannedDate>();
            if (rule.IsFixed)
                for (var ideal = Repeat.Ideal(rule, dto.LastDone, today); ideal <= end; ideal = Repeat.FixedOnOrAfter(rule, ideal.AddDays(1)))
                    occurrences.Add(Repeat.Plan(ideal, rule.FlexEarly, rule.FlexLate, Ahead));
            else
                occurrences.Add(Repeat.Plan(dto.Next.Ideal, dto.Next.Retry ? 0 : rule.FlexEarly, rule.FlexLate, Ahead));
            var days = occurrences.Where(p => p.Ideal >= today && p.Ideal <= end && p.Fit is PlanFit.Outside or PlanFit.NoHomeDay).Select(p => p.Ideal).ToList();
            foreach (var run in days.GroupBy(d => Stretch(d, home)))
            {
                var on = run.ToList();
                var a = assigned.FirstOrDefault(x => x.RoutineId == r.Id && on.All(d => x.From <= d && d <= x.To));
                items.Add(new AwayItemDto(r.Id, r.Name, r.PetIds.Where(names.ContainsKey).Select(id => names[id]).ToList(), run.Key.From, run.Key.To, on,
                    conns.Where(c => CanCover(r, c.HouseholdId, care)).Select(c => new ConnectionDto(c.FriendId, c.Name)).ToList(),
                    a?.Id, a is null ? null : conns.FirstOrDefault(c => c.HouseholdId == a.ToHouseholdId)?.Name ?? "a connection"));
            }
        }
        return items.OrderBy(i => i.Days[0]).ThenBy(i => i.Name).ToList();
    }

    /// <summary>The run of days away (not home) around <paramref name="day"/>, up to a month either way.</summary>
    private static (DateOnly From, DateOnly To) Stretch(DateOnly day, Func<DateOnly, DayStatus> home)
    {
        var from = day;
        var to = day;
        for (var k = 0; k < 30 && home(from.AddDays(-1)) != DayStatus.Home; k++) from = from.AddDays(-1);
        for (var k = 0; k < 30 && home(to.AddDays(1)) != DayStatus.Home; k++) to = to.AddDays(1);
        return (from, to);
    }

    // ---- Changes ----

    /// <summary>
    /// Shares a pet with a connection, changes how much, or stops (null). A new share, or going from Can see to Can care,
    /// is a request they accept first: Can care means they may get tasks.
    /// </summary>
    /// <returns>Null when saved; "" when there's no such pet; otherwise what's wrong.</returns>
    public async Task<string?> SharePetAsync(Guid owner, Guid petId, PetShareRequest req, CancellationToken ct)
    {
        if (!await db.Pets.AnyAsync(p => p.Id == petId && p.HouseholdId == owner, ct)) return "";
        if (req.Level is not (null or "see" or "care")) return "Pick Can see or Can care.";
        var conn = (await ConnectionsAsync(owner, ct)).FirstOrDefault(c => c.FriendId == req.FriendId);
        if (conn is null) return "Pick someone with a linked account.";
        var item = petId.ToString();
        var row = await db.ConnectionShares.SingleOrDefaultAsync(s => s.LinkId == conn.LinkId && s.HouseholdId == owner && s.App == PetsApp && s.ItemId == item, ct);
        if (req.Level is null)
        {
            if (row is not null) db.ConnectionShares.Remove(row);
        }
        else if (row is null)
            db.ConnectionShares.Add(new ConnectionShare
            {
                Id = Guid.NewGuid(), LinkId = conn.LinkId, HouseholdId = owner, ToHouseholdId = conn.HouseholdId, App = PetsApp, ItemId = item, Level = req.Level,
                Status = ShareStatus.Requested, CreatedUtc = clock.GetUtcNow().UtcDateTime,
            });
        else
        {
            var more = req.Level == "care" && row.Level != "care";
            row.Level = req.Level;
            if (more || row.Status == ShareStatus.Declined)
            {
                row.Status = ShareStatus.Requested;
                row.AnsweredUtc = null;
            }
        }
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Accepts or declines a pet shared with you. Declining one you'd accepted stops seeing it.</summary>
    /// <returns>Null when saved; "" when there's no such share.</returns>
    public async Task<string?> AnswerPetShareAsync(Guid viewer, Guid shareId, bool accept, CancellationToken ct)
    {
        var row = await db.ConnectionShares.SingleOrDefaultAsync(s => s.Id == shareId && s.ToHouseholdId == viewer && s.App == PetsApp, ct);
        if (row is null || !await db.HouseholdLinks.AnyAsync(l => l.Id == row.LinkId && l.EndedUtc == null, ct)) return "";
        row.Status = accept ? ShareStatus.Accepted : ShareStatus.Declined;
        row.AnsweredUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Has a connection cover a routine every time it falls due over some days away (DECISIONS.md 369).</summary>
    /// <returns>Null when saved; "" when there's no such routine; otherwise what's wrong.</returns>
    public async Task<string?> AssignAsync(Guid owner, AssignRequest req, CancellationToken ct)
    {
        var routine = await db.CareRoutines.AsNoTracking().SingleOrDefaultAsync(r => r.Id == req.RoutineId && r.HouseholdId == owner, ct);
        if (routine is null) return "";
        var conn = (await ConnectionsAsync(owner, ct)).FirstOrDefault(c => c.FriendId == req.FriendId);
        if (conn is null) return "Pick someone with a linked account.";
        if (!CanCover(routine, conn.HouseholdId, await CareSharesAsync(owner, ct)))
            return $"{conn.Name} can’t care for every pet this is for. Share them with {conn.Name} as Can care first.";
        var today = await TodayAsync(owner, ct);
        if (req.To < req.From || req.To.DayNumber - req.From.DayNumber >= MaxAssignDays) return $"Pick up to {MaxAssignDays} days.";
        if (req.To < today) return "Those days have gone by.";
        // One person at a time: this replaces any assignment of the routine on these days.
        await db.CareAssignments.Where(a => a.HouseholdId == owner && a.RoutineId == routine.Id && a.From <= req.To && a.To >= req.From).ExecuteDeleteAsync(ct);
        db.CareAssignments.Add(new CareAssignment
        {
            Id = Guid.NewGuid(), HouseholdId = owner, RoutineId = routine.Id, From = req.From, To = req.To, ToHouseholdId = conn.HouseholdId,
            CreatedUtc = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync(ct);
        return null;
    }

    public async Task<bool> UnassignAsync(Guid owner, Guid id, CancellationToken ct) =>
        await db.CareAssignments.Where(a => a.Id == id && a.HouseholdId == owner).ExecuteDeleteAsync(ct) > 0;

    /// <summary>
    /// Where a log entry for another household's pet or routine goes (DECISIONS.md 368): the owner's household, when
    /// they share every pet it's about with you as Can care. Your name is kept as they know you.
    /// </summary>
    /// <returns>The owner and your name to them; or what's wrong.</returns>
    private async Task<(Guid? Owner, string? ByName, string? Problem)> CareForAsync(Guid viewer, Guid owner, IReadOnlyCollection<Guid> petIds, CancellationToken ct)
    {
        var rows = await (from s in db.ConnectionShares.AsNoTracking()
                          where s.HouseholdId == owner && s.ToHouseholdId == viewer && s.App == PetsApp && s.Status == ShareStatus.Accepted
                          join l in db.HouseholdLinks on s.LinkId equals l.Id
                          where l.EndedUtc == null
                          join f in db.Friends on s.LinkId equals f.LinkId
                          where f.HouseholdId == owner
                          select new { s.ItemId, s.Level, f.Name }).ToListAsync(ct);
        var seen = rows.Where(r => Guid.TryParse(r.ItemId, out var id) && petIds.Contains(id)).ToList();
        if (seen.Count == 0) return (null, null, "That pet isn’t yours.");
        if (!petIds.All(p => seen.Any(r => r.ItemId == p.ToString() && r.Level == "care"))) return (null, null, "You can see that pet, but not log its care.");
        return (owner, seen[0].Name, null);
    }
}
