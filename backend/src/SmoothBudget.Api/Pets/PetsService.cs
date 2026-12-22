using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Payday;
using SmoothBudget.Core.Pets;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Pets;

/// <summary>A starting point for a routine (plan 5.1): its name, schedule and flex, all editable once it's made.</summary>
/// <param name="For">The kind of pet it suits ("cat", "snake") or "any", so the picker can lead with the right ones.</param>
public sealed record CareTemplate(string Key, string Name, string For, RepeatKind Repeat, int Every, int Day, int Month, int FlexEarly, int FlexLate);

/// <param name="WeightGrams">The latest weight logged, and when.</param>
/// <param name="NoHandleDays">Days not to handle him after a feed, as you set it (null: <paramref name="NoHandleDefault"/>).</param>
/// <param name="NoHandleUntil">The day he can be handled again after his last feed, while that's still to come (DECISIONS.md 364).</param>
/// <param name="LastPrey">What he was last fed.</param>
/// <param name="Lengths">Each shed's length in inches, oldest first, for the growth charts (DECISIONS.md 366).</param>
/// <param name="Sheds">Every shed day, oldest first.</param>
/// <param name="Weights">Every weight in grams, oldest first.</param>
/// <param name="Guide">His feeding guide, smallest first (DECISIONS.md 365).</param>
/// <param name="Feeding">The guide's row for him now, when there is one.</param>
/// <param name="Owner">For a pet shared with you: who shares it, and how (DECISIONS.md 367). Null: yours.</param>
/// <param name="Shares">For your pet: who you share it with.</param>
public sealed record PetDto(
    Guid Id, string Name, string Species, DateOnly? Birthday, string? Notes, decimal? WeightGrams, DateOnly? WeighedOn, DateOnly? LastShed,
    int? NoHandleDays = null, int NoHandleDefault = 0, DateOnly? NoHandleUntil = null, DateOnly? LastFed = null, string? LastPrey = null,
    IReadOnlyList<PointDto>? Lengths = null, IReadOnlyList<DateOnly>? Sheds = null, IReadOnlyList<PointDto>? Weights = null,
    IReadOnlyList<GuideRow>? Guide = null, FeedingNowDto? Feeding = null, PetOwnerDto? Owner = null, IReadOnlyList<PetShareDto>? Shares = null);

public sealed record PointDto(DateOnly On, decimal Value);

/// <summary>The feeding guide's row for a pet now (DECISIONS.md 365).</summary>
/// <param name="ByHand">You picked it; otherwise it's the one his age and size fit.</param>
/// <param name="MoveUp">"Time to move up?": the row's prey, when it's bigger than what he was last fed.</param>
public sealed record FeedingNowDto(Guid RowId, bool ByHand, string Prey, string? PreyWeight, int EveryFrom, int EveryTo, string? MoveUp);

/// <summary>When a routine is next planned (plan 4.1.1).</summary>
/// <param name="Ideal">The day it would be done with no trips in the way.</param>
/// <param name="Planned">The home day picked for it. Null: no home day anywhere near.</param>
/// <param name="DaysOutside">How far outside its flex window the plan had to go (negative: early).</param>
/// <param name="Label">"Due today", "2 days overdue".</param>
/// <param name="Retry">It was refused last time, so this is another try a few days on.</param>
/// <param name="AssignedTo">A connection covering it while you're away (DECISIONS.md 369): it's theirs, on its ideal day.</param>
/// <param name="AssignedToYou">On a pet shared with you: it's yours to do.</param>
/// <param name="Missed">It was planned for this day, which went by without it being done, so it moved to the next open day
/// (DECISIONS.md 401).</param>
public sealed record CarePlan(
    DateOnly Ideal, DateOnly? Planned, DateOnly WindowStart, DateOnly WindowEnd, PlanFit Fit, int DaysOutside, int DaysUntil, string Label, bool Retry,
    string? AssignedTo = null, bool AssignedToYou = false, Guid? AssignmentId = null, DateOnly? Missed = null);

/// <param name="FromGuide">For a feed: how often the pet's feeding guide says, which is used instead of the schedule (DECISIONS.md 365).</param>
/// <param name="Owner">For a routine of a pet shared with you: who shares it, and whether you can log it ("care").</param>
public sealed record RoutineDto(
    Guid Id, string Name, string Template, RepeatKind Repeat, int Every, DateOnly? Anchor, IReadOnlyList<int> Weekdays, int Day, int Month,
    int FlexEarly, int FlexLate, IReadOnlyList<Guid> PetIds, DateOnly? LastDone, DateOnly? LastRefused, CarePlan Next, string? FromGuide = null, PetOwnerDto? Owner = null);

/// <param name="By">Who logged it when it wasn't you or your household: a connection (DECISIONS.md 368).</param>
public sealed record LogDto(
    Guid Id, Guid? RoutineId, Guid? PetId, string Kind, DateOnly On, string Outcome, bool ByYou, string? Prey, decimal? LengthInches, decimal? WeightGrams,
    string? Notes, string? By = null);

/// <summary>When a trip's first and last days still count as home, as "HH:mm" (DECISIONS.md 340).</summary>
public sealed record PetSettings(string ReportAfter, string ReleaseBefore);

/// <summary>
/// Everything the Pets app shows (GET /api/pets): small enough to send whole. Pets shared with you come with yours, each
/// with its <see cref="PetDto.Owner"/>, as do their routines and log.
/// </summary>
/// <param name="Requests">Pets people want to share with you.</param>
/// <param name="Connections">Your linked people, to share a pet with.</param>
/// <param name="Away">Before a trip: care that can't wait until you're back (DECISIONS.md 369).</param>
public sealed record PetsOverview(
    DateOnly Today, List<PetDto> Pets, List<RoutineDto> Routines, List<LogDto> Log, PetSettings Settings, IReadOnlyList<CareTemplate> Templates,
    IReadOnlyList<PetShareRequestDto>? Requests = null, IReadOnlyList<ConnectionDto>? Connections = null, IReadOnlyList<AwayItemDto>? Away = null);

/// <param name="NoHandleDays">Days not to handle after a feed; null for the default (DECISIONS.md 364).</param>
public sealed record PetRequest(string? Name, string? Species, DateOnly? Birthday, string? Notes, int? NoHandleDays = null);

/// <param name="LastDone">For a new routine: when it was last done, logged as done so the next date counts from it.</param>
public sealed record RoutineRequest(
    string? Name, string? Template, RepeatKind Repeat, int Every, DateOnly? Anchor, List<int>? Weekdays, int Day, int Month, int FlexEarly, int FlexLate,
    List<Guid>? PetIds, DateOnly? LastDone);

public sealed record LogRequest(
    Guid? RoutineId, Guid? PetId, string? Kind, DateOnly? On, string? Outcome, string? Prey, decimal? LengthInches, decimal? WeightGrams, string? Notes);

public sealed record SettingsRequest(string? ReportAfter, string? ReleaseBefore);

/// <summary>A routine planned for today's view, for the task list and the timeline.</summary>
/// <param name="Owner">For a pet shared with you: who it belongs to.</param>
public sealed record PlannedRoutine(CareRoutine Routine, CarePlan Next, IReadOnlyList<string> PetNames, string? Owner = null);

/// <summary>
/// Smooth Pets (Smooth Life plan 5.1, DECISIONS.md 340): pets, the care routines that keep them, and the care log. Each
/// routine's next date is worked out on every read from its rule and its log, and planned on a day you're home: your
/// trips come from your imported schedules, so nothing needs entering.
/// </summary>
public sealed partial class PetsService(AppDbContext db, TimeProvider clock)
{
    /// <summary>After a refusal (a snake that wouldn't eat), the next try is this many days on (plan 5.1).</summary>
    public const int RetryDays = 3;
    public const int MaxPets = 50;
    public const int MaxRoutines = 100;
    /// <summary>The care log entries the overview carries, newest first.</summary>
    public const int LogShown = 100;

    public static readonly string[] Species = ["cat", "dog", "snake", "other"];
    public static readonly string[] Kinds = ["care", "shed", "weight"];
    public static readonly string[] Outcomes = ["done", "refused", "skipped"];

    /// <summary>The templates (plan 5.1), with the flex the plan gives each.</summary>
    public static readonly IReadOnlyList<CareTemplate> Templates =
    [
        new("scoop", "Scoop the litter", "cat", RepeatKind.EveryDays, 1, 1, 1, 0, 0),
        new("litter", "Change the litter", "cat", RepeatKind.EveryDays, 7, 1, 1, 2, 1),
        new("nails", "Clip nails", "any", RepeatKind.EveryDays, 14, 1, 1, 4, 4),
        new("feed", "Feed", "snake", RepeatKind.AfterDone, 7, 1, 1, 3, 3),
        new("vet", "Vet checkup", "any", RepeatKind.Yearly, 1, 1, 1, 14, 14),
        new("meds", "Monthly meds", "any", RepeatKind.Monthly, 1, 1, 1, 0, 0),
        new("custom", "Something else", "any", RepeatKind.EveryDays, 7, 1, 1, 0, 0),
    ];

    public async Task<DateOnly> TodayAsync(Guid householdId, CancellationToken ct) =>
        HomeSummaryService.TodayIn(await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct), clock);

    public async Task<PetsOverview> OverviewAsync(Guid householdId, Guid viewerUserId, CancellationToken ct)
    {
        var household = await db.Households.AsNoTracking().SingleAsync(h => h.Id == householdId, ct);
        var today = HomeSummaryService.TodayIn(household.TimeZoneId, clock);
        var routineRows = await RoutinesAsync(householdId, ct);
        var conns = await ConnectionsAsync(householdId, ct);
        var shares = await OwnSharesAsync(householdId, conns, ct);
        var petDtos = (await PetDtosAsync(householdId, today, routineRows, ct)).Select(p => p with { Shares = shares.GetValueOrDefault(p.Id) ?? [] }).ToList();

        var care = await CareSharesAsync(householdId, ct);
        var assigned = await AssignmentsAsync(householdId, routineRows, care, today, ct);
        var home = await HomeDaysAsync(household, today, ct);
        var planned = await PlanAsync(household, today, routineRows, petDtos, assigned, Carer(conns), home, ct);
        var routines = planned.Select(x => x.Dto).ToList();
        var away = Away(planned, petDtos, today, home, conns, care, assigned);

        var log = await db.CareLogs.AsNoTracking().Where(l => l.HouseholdId == householdId)
            .OrderByDescending(l => l.On).ThenByDescending(l => l.CreatedUtc).Take(LogShown)
            .Select(l => new LogDto(l.Id, l.RoutineId, l.PetId, l.Kind, l.On, l.Outcome, l.ByUserId == viewerUserId, l.Prey, l.LengthInches, l.WeightGrams, l.Notes,
                l.ByName))
            .ToListAsync(ct);

        // What others share with you comes alongside: their pets, routines and log.
        foreach (var block in await SharedAsync(householdId, viewerUserId, ct))
        {
            petDtos.AddRange(block.Pets);
            routines.AddRange(block.Routines.Select(x => x.Dto));
            log.AddRange(block.Log);
        }
        log = log.OrderByDescending(l => l.On).ToList();

        return new PetsOverview(today, petDtos, routines, log, Settings(household), Templates, await PetRequestsAsync(householdId, ct),
            conns.Select(c => new ConnectionDto(c.FriendId, c.Name)).ToList(), away);
    }

    /// <summary>Every routine with its next date, soonest first (for the task list and the timeline).</summary>
    public async Task<List<PlannedRoutine>> PlannedAsync(Guid householdId, CancellationToken ct)
    {
        var household = await db.Households.AsNoTracking().SingleAsync(h => h.Id == householdId, ct);
        var today = HomeSummaryService.TodayIn(household.TimeZoneId, clock);
        var names = await db.Pets.AsNoTracking().Where(p => p.HouseholdId == householdId).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var routines = await RoutinesAsync(householdId, ct);
        var assigned = await AssignmentsAsync(householdId, routines, await CareSharesAsync(householdId, ct), today, ct);
        var carer = Carer(await ConnectionsAsync(householdId, ct));
        return (await PlanAsync(household, today, routines, await PetDtosAsync(householdId, today, routines, ct), assigned, carer, null, ct))
            .Select(x => new PlannedRoutine(x.Routine, x.Dto.Next, x.Routine.PetIds.Where(names.ContainsKey).Select(id => names[id]).ToList()))
            .ToList();
    }

    public async Task<List<Pet>> PetsAsync(Guid householdId, CancellationToken ct) =>
        await db.Pets.AsNoTracking().Where(p => p.HouseholdId == householdId).OrderBy(p => p.CreatedUtc).ToListAsync(ct);

    /// <summary>Every pet as the app shows it: last feed, no-handling window, growth and feeding guide.</summary>
    public async Task<List<PetDto>> PetFactsAsync(Guid householdId, CancellationToken ct)
    {
        var today = await TodayAsync(householdId, ct);
        return await PetDtosAsync(householdId, today, await RoutinesAsync(householdId, ct), ct);
    }

    private Task<List<CareRoutine>> RoutinesAsync(Guid householdId, CancellationToken ct) =>
        db.CareRoutines.AsNoTracking().Where(r => r.HouseholdId == householdId).OrderBy(r => r.CreatedUtc).ToListAsync(ct);

    /// <summary>A snake isn't handled for 2 days after a feed unless you say otherwise; other pets have no window (DECISIONS.md 364).</summary>
    public static int DefaultNoHandleDays(string species) => species == "snake" ? 2 : 0;

    /// <summary>Whole months old, for the feeding guide.</summary>
    public static decimal? AgeMonths(DateOnly? birthday, DateOnly today) =>
        birthday is { } b ? Math.Max(0, (today.Year - b.Year) * 12 + today.Month - b.Month - (today.Day < b.Day ? 1 : 0)) : null;

    private async Task<List<PetDto>> PetDtosAsync(Guid householdId, DateOnly today, IReadOnlyList<CareRoutine> routines, CancellationToken ct)
    {
        var pets = await db.Pets.AsNoTracking().Where(p => p.HouseholdId == householdId).OrderBy(p => p.CreatedUtc).ToListAsync(ct);
        if (pets.Count == 0) return [];
        var notes = await db.CareLogs.AsNoTracking()
            .Where(l => l.HouseholdId == householdId && l.PetId != null && (l.Kind == "weight" || l.Kind == "shed"))
            .OrderBy(l => l.On).ThenBy(l => l.CreatedUtc)
            .Select(l => new { PetId = l.PetId!.Value, l.Kind, l.On, l.WeightGrams, l.LengthInches })
            .ToListAsync(ct);
        // Feeds that went down (not refused or skipped), newest first: the last one starts the no-handling window.
        var feedRoutines = routines.Where(r => r.Template == "feed").ToList();
        var feedIds = feedRoutines.Select(r => r.Id).ToList();
        var feeds = feedIds.Count == 0 ? []
            : await db.CareLogs.AsNoTracking()
                .Where(l => l.HouseholdId == householdId && l.RoutineId != null && feedIds.Contains(l.RoutineId.Value) && l.Outcome == "done")
                .OrderByDescending(l => l.On).ThenByDescending(l => l.CreatedUtc)
                .Select(l => new { RoutineId = l.RoutineId!.Value, l.PetId, l.On, l.Prey })
                .ToListAsync(ct);
        var guide = await db.FeedingGuideRows.AsNoTracking().Where(g => g.HouseholdId == householdId).OrderBy(g => g.Sort).ThenBy(g => g.CreatedUtc).ToListAsync(ct);
        return pets.Select(p =>
        {
            var mine = notes.Where(n => n.PetId == p.Id).ToList();
            var weights = mine.Where(n => n.Kind == "weight" && n.WeightGrams != null).Select(n => new PointDto(n.On, n.WeightGrams!.Value)).ToList();
            var lengths = mine.Where(n => n.Kind == "shed" && n.LengthInches != null).Select(n => new PointDto(n.On, n.LengthInches!.Value)).ToList();
            var sheds = mine.Where(n => n.Kind == "shed").Select(n => n.On).Distinct().ToList();
            var fed = feeds.Where(f => f.PetId == p.Id || (f.PetId == null && feedRoutines.Any(r => r.Id == f.RoutineId && r.PetIds.Contains(p.Id)))).ToList();
            var lastFed = fed.FirstOrDefault()?.On;
            var lastPrey = fed.FirstOrDefault(f => f.Prey != null)?.Prey;
            var days = p.NoHandleDays ?? DefaultNoHandleDays(p.Species);
            DateOnly? until = days > 0 && lastFed is { } last && last.AddDays(days) > today ? last.AddDays(days) : null;
            var rows = guide.Where(g => g.PetId == p.Id).Select(Guide).ToList();
            var byHand = p.GuideRowId is { } picked ? rows.FirstOrDefault(r => r.Id == picked) : null;
            var now = byHand ?? FeedingGuide.Pick(rows, AgeMonths(p.Birthday, today), lengths.LastOrDefault()?.Value, weights.LastOrDefault()?.Value);
            var weight = weights.LastOrDefault();
            return new PetDto(p.Id, p.Name, p.Species, p.Birthday, p.Notes, weight?.Value, weight?.On, sheds.Count > 0 ? sheds[^1] : null,
                p.NoHandleDays, DefaultNoHandleDays(p.Species), until, lastFed, lastPrey, lengths, sheds, weights, rows,
                now is null ? null : new FeedingNowDto(now.Id, byHand is not null, now.Prey, now.PreyWeight, now.EveryFrom, now.EveryTo, FeedingGuide.MoveUp(rows, now, lastPrey)));
        }).ToList();
    }

    public static GuideRow Guide(FeedingGuideRow g) =>
        new(g.Id, g.AgeFrom, g.AgeTo, g.LengthFrom, g.LengthTo, g.WeightFrom, g.WeightTo, g.Prey, g.PreyWeight, g.EveryFrom, g.EveryTo);

    /// <summary>
    /// A feed for one pet with a feeding guide follows the guide's row (DECISIONS.md 365): the low end of its range is the
    /// ideal day and the high end the latest, so it's planned on a home day inside it.
    /// </summary>
    private static (CareRoutine Routine, string? FromGuide) WithGuide(CareRoutine r, IReadOnlyList<PetDto> pets)
    {
        if (r.Template != "feed" || r.PetIds.Count != 1 || pets.FirstOrDefault(p => p.Id == r.PetIds[0]) is not { Feeding: { } f } pet) return (r, null);
        var every = f.EveryFrom == f.EveryTo ? $"Every {f.EveryFrom} days" : $"Every {f.EveryFrom}–{f.EveryTo} days";
        return (new CareRoutine
        {
            Id = r.Id, HouseholdId = r.HouseholdId, Name = r.Name, Template = r.Template, Repeat = RepeatKind.AfterDone, Every = f.EveryFrom,
            FlexEarly = 0, FlexLate = f.EveryTo - f.EveryFrom, PetIds = r.PetIds, CreatedUtc = r.CreatedUtc,
        }, $"{every} after a feed, from {pet.Name}’s feeding guide ({f.Prey}).");
    }

    /// <summary>The name of whoever an assignment is to, as you know them.</summary>
    private static Func<Guid, (string? Name, bool You)> Carer(List<Conn> conns) =>
        to => (conns.FirstOrDefault(c => c.HouseholdId == to)?.Name ?? "a connection", false);

    /// <param name="assigned">Assignments in effect: a routine falling due inside one is the connection's, on its ideal day.</param>
    /// <param name="who">Who an assignment is to, for the plan's words.</param>
    private async Task<List<(CareRoutine Routine, RoutineDto Dto)>> PlanAsync(
        Household household, DateOnly today, IReadOnlyList<CareRoutine> routines, IReadOnlyList<PetDto> pets, IReadOnlyList<ActiveAssignment> assigned,
        Func<Guid, (string? Name, bool You)> who, Func<DateOnly, DayStatus>? home, CancellationToken ct)
    {
        if (routines.Count == 0) return [];
        // The last time each was done (or skipped: either way that one's handled) and the last refusal.
        var marks = await db.CareLogs.AsNoTracking()
            .Where(l => l.HouseholdId == household.Id && l.RoutineId != null)
            .GroupBy(l => l.RoutineId!.Value)
            .Select(g => new
            {
                Id = g.Key,
                Done = g.Where(l => l.Outcome != "refused").Max(l => (DateOnly?)l.On),
                Refused = g.Where(l => l.Outcome == "refused").Max(l => (DateOnly?)l.On),
            })
            .ToDictionaryAsync(x => x.Id, ct);
        home ??= await HomeDaysAsync(household, today, ct);
        return routines.Select(r =>
        {
            var done = marks.TryGetValue(r.Id, out var m) ? m.Done : null;
            var refused = m?.Refused is { } x && (done is null || x > done) ? m.Refused : null;
            var (rule, fromGuide) = WithGuide(r, pets);
            var next = Plan(rule, done, refused, today, home);
            if (assigned.FirstOrDefault(a => a.RoutineId == r.Id && a.From <= next.Ideal && next.Ideal <= a.To) is { } a)
            {
                var (name, you) = who(a.ToHouseholdId);
                var due = Repeat.Status(new PlannedDate(next.Ideal, next.WindowStart, next.WindowEnd, next.Ideal, PlanFit.Home), today);
                next = next with
                {
                    Planned = next.Ideal, Fit = PlanFit.Home, DaysOutside = 0, DaysUntil = due.DaysUntil, Label = due.Label, AssignedTo = you ? null : name,
                    AssignedToYou = you, AssignmentId = a.Id,
                };
            }
            return (r, new RoutineDto(r.Id, r.Name, r.Template, r.Repeat, r.Every, r.Anchor, r.Weekdays, r.Day, r.Month, r.FlexEarly, r.FlexLate,
                r.PetIds, done, refused, next, fromGuide));
        }).OrderBy(x => x.Item2.Next.Planned ?? x.Item2.Next.Ideal).ToList();
    }

    public static RecurrenceRule Rule(CareRoutine r) =>
        new(r.Repeat, Math.Max(1, r.Every), r.Anchor, r.Weekdays.Select(d => (DayOfWeek)d).ToArray(), r.Day, r.Month, r.FlexEarly, r.FlexLate);

    /// <summary>
    /// The next date for one routine (plan 5.1). A refusal since the last time it was done doesn't move the clock: the
    /// next try is <see cref="RetryDays"/> after it (or the usual date, if that's later), with no early flex.
    /// </summary>
    public static CarePlan Plan(CareRoutine r, DateOnly? lastDone, DateOnly? lastRefused, DateOnly today, Func<DateOnly, DayStatus> home)
    {
        var rule = Rule(r);
        var ideal = Repeat.Ideal(rule, lastDone, today);
        var retry = lastRefused is { } refused && refused.AddDays(RetryDays) > ideal;
        if (retry) ideal = lastRefused!.Value.AddDays(RetryDays);
        // Something not due yet is never planned on a day that's already gone (a trip over today pushes it after, not
        // before). Something whose planned day went by without it being done moves to the next open day (DECISIONS.md 401).
        var ahead = ideal >= today ? d => d < today ? DayStatus.Away : home(d) : home;
        var p = Repeat.Reschedule(Repeat.Plan(ideal, retry ? 0 : r.FlexEarly, r.FlexLate, ahead), today, home);
        var due = Repeat.Status(p, today);
        var label = p.Missed is { } missed ? $"{due.Label} · missed {missed.ToString("ddd, MMM d", System.Globalization.CultureInfo.InvariantCulture)}" : due.Label;
        return new CarePlan(p.Ideal, p.Planned, p.WindowStart, p.WindowEnd, p.Fit, p.DaysOutside, due.DaysUntil, label, retry, Missed: p.Missed);
    }

    /// <summary>
    /// Which days you're home (plan 4.1.1), from your imported schedules: a trip's middle days are away; its first and
    /// last days count as home by your cutoffs. In a reserve month, the days of its reserve entries are "maybe".
    /// </summary>
    public async Task<Func<DateOnly, DayStatus>> HomeDaysAsync(Household household, DateOnly today, CancellationToken ct)
    {
        // Wide enough for an overdue routine and a yearly one's window, plus the search outside it.
        var first = today.AddMonths(-4);
        var last = today.AddMonths(14);
        var months = await db.ScheduleMonths.AsNoTracking()
            .Where(m => m.HouseholdId == household.Id
                        && (m.Year * 12 + m.Month) >= first.Year * 12 + first.Month && (m.Year * 12 + m.Month) <= last.Year * 12 + last.Month)
            .ToListAsync(ct);
        var inputs = months.Select(PaydayService.Input).ToList();
        var trips = SmoothBudget.Core.Pay.CarryOver.Unique(months.ToDictionary(m => (m.Year, m.Month), PaydayService.Input)).Where(t => !t.Dropped)
            .Select(t => new AwayTrip(t.Pairing.Start, t.Pairing.End));
        var reserve = inputs.Where(i => i.Reserve).SelectMany(i => i.Schedule.Entries)
            .SelectMany(e => Days(DateOnly.FromDateTime(e.Start), DateOnly.FromDateTime(e.End)));
        // Days events marked Away count as away, like trips (DECISIONS.md 372).
        var away = await SmoothBudget.Api.Days.DaysService.AwayDaysAsync(db, household.Id, first, last, ct);
        return HomeDays.From(trips, reserve, away, Cutoffs(household));
    }

    private static IEnumerable<DateOnly> Days(DateOnly from, DateOnly to)
    {
        for (var d = from; d <= to; d = d.AddDays(1)) yield return d;
    }

    public static HomeDayCutoffs Cutoffs(Household h) =>
        new(h.HomeReportAfter ?? HomeDayCutoffs.Default.ReportFrom, h.HomeReleaseBefore ?? HomeDayCutoffs.Default.ReleaseBy);

    private static PetSettings Settings(Household h)
    {
        var c = Cutoffs(h);
        return new PetSettings(c.ReportFrom.ToString("HH:mm"), c.ReleaseBy.ToString("HH:mm"));
    }

    // ---- Pets ----

    public async Task<(Guid? Id, string? Problem)> AddPetAsync(Guid householdId, PetRequest req, CancellationToken ct)
    {
        if (CheckPet(req) is { } problem) return (null, problem);
        if (await db.Pets.CountAsync(p => p.HouseholdId == householdId, ct) >= MaxPets) return (null, $"You can have up to {MaxPets} pets.");
        var pet = new Pet
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, Name = req.Name!.Trim(), Species = req.Species!, Birthday = req.Birthday,
            Notes = Blank(req.Notes), NoHandleDays = req.NoHandleDays == DefaultNoHandleDays(req.Species!) ? null : req.NoHandleDays,
            CreatedUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.Pets.Add(pet);
        await db.SaveChangesAsync(ct);
        return (pet.Id, null);
    }

    /// <returns>Null when saved; "" when there's no such pet; otherwise what's wrong.</returns>
    public async Task<string?> UpdatePetAsync(Guid householdId, Guid id, PetRequest req, CancellationToken ct)
    {
        var pet = await db.Pets.SingleOrDefaultAsync(p => p.Id == id && p.HouseholdId == householdId, ct);
        if (pet is null) return "";
        if (CheckPet(req) is { } problem) return problem;
        pet.Name = req.Name!.Trim();
        pet.Species = req.Species!;
        pet.Birthday = req.Birthday;
        pet.Notes = Blank(req.Notes);
        pet.NoHandleDays = req.NoHandleDays == DefaultNoHandleDays(pet.Species) ? null : req.NoHandleDays;
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Deletes a pet and its log. Routines for it alone go too; shared ones just drop it.</summary>
    public async Task<bool> DeletePetAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var pet = await db.Pets.SingleOrDefaultAsync(p => p.Id == id && p.HouseholdId == householdId, ct);
        if (pet is null) return false;
        foreach (var r in await db.CareRoutines.Where(r => r.HouseholdId == householdId && r.PetIds.Contains(id)).ToListAsync(ct))
        {
            r.PetIds = r.PetIds.Where(p => p != id).ToList();
            if (r.PetIds.Count == 0) db.CareRoutines.Remove(r);
        }
        db.Pets.Remove(pet);
        var item = id.ToString();
        await db.ConnectionShares.Where(s => s.HouseholdId == householdId && s.App == PetsApp && s.ItemId == item).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private string? CheckPet(PetRequest req)
    {
        var name = req.Name?.Trim() ?? "";
        if (name.Length is 0 or > 60) return "Give the pet a name of up to 60 characters.";
        if (req.Species is null || !Species.Contains(req.Species)) return "Pick cat, dog, snake or other.";
        if (req.Birthday is { } b && b > HomeSummaryService.TodayIn("UTC", clock).AddDays(1)) return "The birthday can't be in the future.";
        if (req.Notes is { Length: > 500 }) return "Keep notes to 500 characters.";
        if (req.NoHandleDays is < 0 or > 14) return "Not handling after a feed can be 0 to 14 days.";
        return null;
    }

    // ---- Routines ----

    public async Task<(Guid? Id, string? Problem)> AddRoutineAsync(Guid householdId, Guid userId, RoutineRequest req, CancellationToken ct)
    {
        var today = await TodayAsync(householdId, ct);
        if (await CheckRoutineAsync(householdId, req, today, ct) is { } problem) return (null, problem);
        if (await db.CareRoutines.CountAsync(r => r.HouseholdId == householdId, ct) >= MaxRoutines) return (null, $"You can have up to {MaxRoutines} routines.");
        var now = clock.GetUtcNow().UtcDateTime;
        var r = new CareRoutine { Id = Guid.NewGuid(), HouseholdId = householdId, Name = "", Template = "", CreatedUtc = now };
        Apply(r, req, today);
        db.CareRoutines.Add(r);
        if (req.LastDone is { } done)
            db.CareLogs.Add(new CareLog
            {
                Id = Guid.NewGuid(), HouseholdId = householdId, RoutineId = r.Id, PetId = r.PetIds.Count == 1 ? r.PetIds[0] : null, Kind = "care",
                On = done, Outcome = "done", ByUserId = userId, CreatedUtc = now,
            });
        await db.SaveChangesAsync(ct);
        return (r.Id, null);
    }

    /// <returns>Null when saved; "" when there's no such routine; otherwise what's wrong.</returns>
    public async Task<string?> UpdateRoutineAsync(Guid householdId, Guid id, RoutineRequest req, CancellationToken ct)
    {
        var r = await db.CareRoutines.SingleOrDefaultAsync(x => x.Id == id && x.HouseholdId == householdId, ct);
        if (r is null) return "";
        var today = await TodayAsync(householdId, ct);
        if (await CheckRoutineAsync(householdId, req, today, ct) is { } problem) return problem;
        Apply(r, req, today);
        await db.SaveChangesAsync(ct);
        return null;
    }

    public async Task<bool> DeleteRoutineAsync(Guid householdId, Guid id, CancellationToken ct) =>
        await db.CareRoutines.Where(r => r.Id == id && r.HouseholdId == householdId).ExecuteDeleteAsync(ct) > 0;

    private static void Apply(CareRoutine r, RoutineRequest req, DateOnly today)
    {
        r.Name = req.Name!.Trim();
        r.Template = req.Template!;
        r.Repeat = req.Repeat;
        r.Every = req.Repeat is RepeatKind.EveryDays or RepeatKind.AfterDone ? req.Every : 1;
        // Every N days counts from the day you pick, or today.
        r.Anchor = req.Repeat == RepeatKind.EveryDays ? req.Anchor ?? r.Anchor ?? today : null;
        r.Weekdays = req.Repeat == RepeatKind.Weekly ? (req.Weekdays ?? []).Distinct().Order().ToList() : [];
        r.Day = req.Repeat is RepeatKind.Monthly or RepeatKind.Yearly ? req.Day : 1;
        r.Month = req.Repeat == RepeatKind.Yearly ? req.Month : 1;
        r.FlexEarly = req.FlexEarly;
        r.FlexLate = req.FlexLate;
        r.PetIds = (req.PetIds ?? []).Distinct().ToList();
    }

    private async Task<string?> CheckRoutineAsync(Guid householdId, RoutineRequest req, DateOnly today, CancellationToken ct)
    {
        var name = req.Name?.Trim() ?? "";
        if (name.Length is 0 or > 60) return "Give the routine a name of up to 60 characters.";
        if (req.Template is null || Templates.All(t => t.Key != req.Template)) return "Pick a kind of routine.";
        if (!Enum.IsDefined(req.Repeat)) return "Pick how often it repeats.";
        if (req.Repeat is RepeatKind.EveryDays or RepeatKind.AfterDone && req.Every is < 1 or > 365) return "Repeat every 1 to 365 days.";
        if (req.Repeat == RepeatKind.Weekly && (req.Weekdays is not { Count: > 0 } w || w.Any(d => d is < 0 or > 6))) return "Pick at least one day of the week.";
        if (req.Repeat is RepeatKind.Monthly or RepeatKind.Yearly && req.Day is not (RecurrenceRule.LastDay or (>= 1 and <= 31))) return "Pick a day of the month.";
        if (req.Repeat == RepeatKind.Yearly && req.Month is < 1 or > 12) return "Pick a month.";
        if (req.FlexEarly is < 0 or > 30 || req.FlexLate is < 0 or > 30) return "Flex can be 0 to 30 days either way.";
        if (req.LastDone is { } done && (done > today || done < today.AddYears(-5))) return "The last time it was done can't be in the future.";
        if (req.PetIds is { Count: > 0 } ids)
        {
            var distinct = ids.Distinct().ToList();
            if (await db.Pets.CountAsync(p => p.HouseholdId == householdId && distinct.Contains(p.Id), ct) != distinct.Count) return "That pet isn't yours.";
        }
        return null;
    }

    // ---- Care log ----

    /// <summary>
    /// Logs care, a shed or a weight. On a pet shared with you as Can care, it goes in its owner's log with your name
    /// (DECISIONS.md 368).
    /// </summary>
    public async Task<(Guid? Id, string? Problem)> AddLogAsync(Guid viewer, Guid userId, LogRequest req, CancellationToken ct)
    {
        var householdId = viewer;
        string? byName = null;
        // Whose pet or routine it is, and which pets it's about.
        Guid? ownerId = null;
        List<Guid> about = [];
        if (req.RoutineId is { } r0)
        {
            if (await db.CareRoutines.AsNoTracking().Where(r => r.Id == r0).Select(r => new { r.HouseholdId, r.PetIds }).SingleOrDefaultAsync(ct) is { } found)
                (ownerId, about) = (found.HouseholdId, req.PetId is { } one ? [one] : found.PetIds);
        }
        else if (req.PetId is { } p0)
        {
            ownerId = await db.Pets.AsNoTracking().Where(p => p.Id == p0).Select(p => (Guid?)p.HouseholdId).SingleOrDefaultAsync(ct);
            about = [p0];
        }
        if (ownerId is { } o && o != viewer)
        {
            var (to, name, problem) = await CareForAsync(viewer, o, about.Count > 0 ? about : [Guid.Empty], ct);
            if (problem is not null) return (null, problem);
            householdId = to!.Value;
            byName = name;
        }
        var today = await TodayAsync(householdId, ct);
        var kind = req.Kind ?? "care";
        if (!Kinds.Contains(kind)) return (null, "Log care, a shed or a weight.");
        var on = req.On ?? today;
        if (on > today) return (null, "Log things once they've happened.");
        if (on < today.AddYears(-30)) return (null, "That date is too long ago.");
        var outcome = req.Outcome ?? "done";
        if (!Outcomes.Contains(outcome)) return (null, "It was done, refused or skipped.");
        if (req.Prey is { Length: > 60 }) return (null, "Keep what was offered to 60 characters.");
        if (req.Notes is { Length: > 500 }) return (null, "Keep notes to 500 characters.");
        if (req.LengthInches is < 0 or > 1000) return (null, "That length doesn't look right.");
        if (req.WeightGrams is < 0 or > 200_000) return (null, "That weight doesn't look right.");

        Guid? petId = req.PetId;
        if (petId is { } pid && !await db.Pets.AnyAsync(p => p.Id == pid && p.HouseholdId == householdId, ct)) return (null, "That pet isn't yours.");
        if (kind == "care")
        {
            var routine = req.RoutineId is { } rid
                ? await db.CareRoutines.AsNoTracking().SingleOrDefaultAsync(r => r.Id == rid && r.HouseholdId == householdId, ct)
                : null;
            if (routine is null) return (null, "Pick the routine it's for.");
            if (petId is { } p && routine.PetIds.Count > 0 && !routine.PetIds.Contains(p)) return (null, "That routine isn't for that pet.");
            petId ??= routine.PetIds.Count == 1 ? routine.PetIds[0] : null;
        }
        else
        {
            if (petId is null) return (null, "Pick the pet it's for.");
            if (req.RoutineId is not null) return (null, "A shed or weight isn't part of a routine.");
            if (kind == "weight" && req.WeightGrams is null) return (null, "Enter the weight.");
            outcome = "done";
        }

        var log = new CareLog
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, RoutineId = kind == "care" ? req.RoutineId : null, PetId = petId, Kind = kind, On = on,
            Outcome = outcome, ByUserId = userId, ByName = byName, Prey = Blank(req.Prey), LengthInches = req.LengthInches, WeightGrams = req.WeightGrams,
            Notes = Blank(req.Notes), CreatedUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.CareLogs.Add(log);
        await db.SaveChangesAsync(ct);
        return (log.Id, null);
    }

    /// <summary>Removes a log entry: any in your log, or one you logged on a pet you can still care for.</summary>
    public async Task<bool> DeleteLogAsync(Guid householdId, Guid userId, Guid id, CancellationToken ct)
    {
        var log = await db.CareLogs.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id, ct);
        if (log is null) return false;
        if (log.HouseholdId != householdId)
        {
            if (log.ByUserId != userId) return false;
            var pets = log.PetId is { } pet ? [pet]
                : await db.CareRoutines.Where(r => r.Id == log.RoutineId).Select(r => r.PetIds).SingleOrDefaultAsync(ct) ?? [];
            if ((await CareForAsync(householdId, log.HouseholdId, pets.Count > 0 ? pets : [Guid.Empty], ct)).Problem is not null) return false;
        }
        return await db.CareLogs.Where(l => l.Id == id).ExecuteDeleteAsync(ct) > 0;
    }

    // ---- Settings ----

    /// <summary>Sets the home-day cutoffs (DECISIONS.md 340). A blank one goes back to its default.</summary>
    public async Task<string?> SetSettingsAsync(Guid householdId, SettingsRequest req, CancellationToken ct)
    {
        if (!TryTime(req.ReportAfter, out var report) || !TryTime(req.ReleaseBefore, out var release)) return "Times look like 12:00 or 18:30.";
        var h = await db.Households.SingleAsync(x => x.Id == householdId, ct);
        h.HomeReportAfter = report == HomeDayCutoffs.Default.ReportFrom ? null : report;
        h.HomeReleaseBefore = release == HomeDayCutoffs.Default.ReleaseBy ? null : release;
        await db.SaveChangesAsync(ct);
        return null;

        static bool TryTime(string? text, out TimeOnly? time)
        {
            time = null;
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (!TimeOnly.TryParseExact(text.Trim(), "HH:mm", out var t)) return false;
            time = t;
            return true;
        }
    }

    internal static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
