using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Debt;
using SmoothBudget.Api.Life;
using SmoothBudget.Api.Payday;
using SmoothBudget.Api.Savings;
using SmoothBudget.Core.Budgeting;

namespace SmoothBudget.Api.Quests;

/// <param name="At">Where its line sits on the quest's bar, 0 to 100.</param>
/// <param name="Auto">It ticks itself off: from your balances, or once its tasks are all done.</param>
/// <param name="Tasks">How many tasks lead to it.</param>
public sealed record MilestoneDto(Guid Id, string Title, DateOnly? Due, bool Done, DateOnly? DoneOn, bool Auto, int At = 0, int Tasks = 0);

/// <param name="Kind">"manual", "savings", "debt" or "payperiod".</param>
/// <param name="Pace">"done", "onTrack", "behind", or "open" (nothing dated to measure by).</param>
/// <param name="Progress">Where it stands in words: "$412 of $1,000 saved", "3 of 5 tasks done".</param>
/// <param name="Tasks">Its tasks, in order: under a milestone or not.</param>
/// <param name="Current">A pay period quest: the check you're living on now, whose tasks tick themselves off.</param>
public sealed record QuestDto(
    Guid Id, string Name, string? Why, string Kind, DateOnly StartedOn, DateOnly? TargetDate, bool Done, DateOnly? DoneOn, string Pace, string? PaceText,
    int Percent, string? Progress, IReadOnlyList<MilestoneDto> Milestones, IReadOnlyList<TodoDto> Tasks,
    Guid? SavingsGoalId = null, Guid? DebtId = null, DateOnly? PayDate = null, bool Current = false, bool CanDelete = true);

/// <summary>A card or loan a Debt Payoff Quest could start from: something owed and no quest going for it.</summary>
public sealed record QuestSuggestionDto(string Kind, Guid Id, string Name, string Detail);

/// <param name="LevelStartXp">The points the level began at; <paramref name="NextLevelXp"/> the points the next one starts at.</param>
public sealed record LevelDto(int Level, int Xp, int LevelStartXp, int NextLevelXp, IReadOnlyList<XpDto> Recent);
public sealed record XpDto(string Label, int Points, DateTime Utc);

/// <param name="Level">Points and levels: still kept, not shown for now (DECISIONS.md 420).</param>
public sealed record QuestsDto(LevelDto Level, IReadOnlyList<QuestDto> Quests, IReadOnlyList<QuestSuggestionDto> Suggestions);

public sealed record MilestoneRequest(string? Title, DateOnly? Due);
public sealed record QuestRequest(string? Name, string? Why, DateOnly? TargetDate, IReadOnlyList<MilestoneRequest>? Milestones = null);
/// <param name="Kind">"savings" (Id: a savings goal) or "debt" (Id: a card or loan).</param>
public sealed record AutoQuestRequest(string? Kind, Guid Id);

/// <summary>
/// Points and levels (plan 5.3, DECISIONS.md 389). Light on purpose: points for things done, none taken for things not
/// done. A level needs 100 more points than the one before (100, 300, 600, 1,000…). Not shown for now (420).
/// </summary>
public static class Xp
{
    public const int Todo = 10, Milestone = 25, Quest = 100;

    public static int LevelStart(int level) => 50 * level * (level - 1);

    public static int LevelOf(int xp)
    {
        var level = 1;
        while (LevelStart(level + 1) <= xp) level++;
        return level;
    }

    /// <summary>Adds the points once: a key already earned isn't counted again.</summary>
    public static async Task AwardAsync(AppDbContext db, Guid householdId, string key, int points, string label, DateTime now, CancellationToken ct)
    {
        if (db.XpEntries.Local.Any(x => x.HouseholdId == householdId && x.Key == key) ||
            await db.XpEntries.AnyAsync(x => x.HouseholdId == householdId && x.Key == key, ct)) return;
        db.XpEntries.Add(new XpEntry { Id = Guid.NewGuid(), HouseholdId = householdId, Key = key, Points = points, Label = label.Length > 120 ? label[..120] : label, Utc = now });
    }

    public static Task TakeAsync(AppDbContext db, Guid householdId, string key, CancellationToken ct) =>
        db.XpEntries.Where(x => x.HouseholdId == householdId && x.Key == key).ExecuteDeleteAsync(ct);

    public static async Task<LevelDto> LevelAsync(AppDbContext db, Guid householdId, CancellationToken ct)
    {
        var xp = await db.XpEntries.Where(x => x.HouseholdId == householdId).SumAsync(x => x.Points, ct);
        var recent = await db.XpEntries.AsNoTracking().Where(x => x.HouseholdId == householdId).OrderByDescending(x => x.Utc).Take(10)
            .Select(x => new XpDto(x.Label, x.Points, x.Utc)).ToListAsync(ct);
        var level = LevelOf(xp);
        return new LevelDto(level, xp, LevelStart(level), LevelStart(level + 1), recent);
    }
}

/// <summary>
/// Smooth Quests' quests (Smooth Life plan 5.3, DECISIONS.md 387–389, 420): quests you make, with tasks and milestones;
/// and quests that track themselves: one for each savings goal, one for paying off a card or loan, and one for each
/// paycheck's steps.
/// </summary>
public sealed class QuestService(
    AppDbContext db, TimeProvider clock, SavingsService savings, DebtService debts, Budget.MoneyPlanService money, Budget.AutoBudgetService auto,
    PayPeriodQuests payPeriods)
{
    /// <summary>Where a savings or debt quest's milestones sit: every 20%.</summary>
    public static readonly IReadOnlyList<int> AutoSteps = [20, 40, 60, 80, 100];
    public const int MaxMilestones = 20;

    /// <summary>How long a finished pay period quest stays in the list.</summary>
    public const int PayPeriodsKeptDays = 90;

    // Making the quests that track themselves, and ticking their milestones off with their points, writes rows: two requests
    // at once (Home and Quests opening together) could make one twice or earn the same points twice. One at a time.
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Gates = new();

    private static async Task<T> OneAtATimeAsync<T>(Guid householdId, Func<Task<T>> work, CancellationToken ct)
    {
        var gate = Gates.GetOrAdd(householdId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            return await work();
        }
        finally
        {
            gate.Release();
        }
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Every quest, open ones first, each with where it stands; your level; and the cards and loans a quest could start from.</summary>
    public async Task<QuestsDto> ListAsync(Guid householdId, CancellationToken ct)
    {
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        var budget = await BudgetAsync(householdId, ct);
        await EnsureAsync(householdId, budget, today, ct);
        var since = today.AddDays(-PayPeriodsKeptDays);
        var (quests, dtos) = await OneAtATimeAsync(householdId, async () =>
        {
            var quests = await db.Quests.Where(q => q.HouseholdId == householdId && (q.Kind != "payperiod" || q.DoneUtc == null || q.PayDate >= since))
                .OrderBy(q => q.DoneUtc != null).ThenBy(q => q.CreatedUtc).ToListAsync(ct);
            var current = CurrentPayDate(quests);
            var dtos = new List<QuestDto>();
            foreach (var q in quests) dtos.Add(await DtoAsync(q, today, budget, current, ct));
            await db.SaveChangesAsync(ct); // milestones that ticked themselves off, and their points
            return (quests, dtos);
        }, ct);

        var taken = quests.Where(q => q.DoneUtc is null).Select(q => q.DebtId).OfType<Guid>().ToHashSet();
        var suggestions = budget.Debts.Where(d => !d.IsHidden && d.BalanceCents > 0 && !taken.Contains(d.Id))
            .Select(d => new QuestSuggestionDto("debt", d.Id, d.Name, $"{Money(d.BalanceCents)} owed")).ToList();
        return new QuestsDto(await Xp.LevelAsync(db, householdId, ct), dtos.OrderBy(q => q.Done).ToList(), suggestions);
    }

    public async Task<QuestDto?> GetAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (q is null) return null;
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        if (q.Kind == "payperiod") await payPeriods.SyncAsync(householdId, null, ct);
        var current = await db.Quests.Where(x => x.HouseholdId == householdId && x.Kind == "payperiod").MaxAsync(x => x.PayDate, ct);
        var budget = q.Kind is "savings" or "debt" ? await BudgetAsync(householdId, ct) : BudgetState.None;
        return await OneAtATimeAsync(householdId, async () =>
        {
            var dto = await DtoAsync(q, today, budget, current, ct);
            await db.SaveChangesAsync(ct);
            return dto;
        }, ct);
    }

    /// <summary>The pay period quest for the check you're living on now, made if it isn't yet. Null: no pay steps.</summary>
    public async Task<QuestDto?> CurrentPayPeriodAsync(Guid householdId, CancellationToken ct) =>
        await payPeriods.SyncAsync(householdId, null, ct) is { } id ? await GetAsync(householdId, id, ct) : null;

    /// <summary>A quest you make: a name, why it matters, a target day, and its milestones.</summary>
    public async Task<(QuestDto? Quest, string? Problem)> AddAsync(Guid householdId, Guid userId, QuestRequest req, CancellationToken ct)
    {
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        var q = new Quest { Id = Guid.NewGuid(), HouseholdId = householdId, CreatedByUserId = userId, Name = "", Kind = "manual", StartedOn = today, CreatedUtc = Now };
        if (Apply(q, req, today) is { } problem) return (null, problem);
        var steps = (req.Milestones ?? []).Where(m => !string.IsNullOrWhiteSpace(m.Title)).ToList();
        if (steps.Count > MaxMilestones) return (null, $"Keep it to {MaxMilestones} milestones.");
        foreach (var m in steps)
            if (CheckStep(m) is { } p) return (null, p);
        db.Milestones.AddRange(steps.Select((m, i) => new Milestone { Id = Guid.NewGuid(), HouseholdId = householdId, QuestId = q.Id, Title = m.Title!.Trim(), Due = m.Due, Order = i }));
        db.Quests.Add(q);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(householdId, q.Id, ct), null);
    }

    /// <summary>
    /// Its name, why, and target day (a quest you made); a debt quest's name and why. A savings quest's are its goal's.
    /// Null problem and null quest: not found.
    /// </summary>
    public async Task<(QuestDto? Quest, string? Problem)> UpdateAsync(Guid householdId, Guid id, QuestRequest req, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id && (x.Kind == "manual" || x.Kind == "debt"), ct);
        if (q is null) return (null, null);
        if (Apply(q, req, q.StartedOn) is { } problem) return (null, problem);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(householdId, id, ct), null);
    }

    /// <summary>
    /// Deletes it, with its tasks. A savings quest takes its goal with it; a pay period quest
    /// can't be deleted. Points earned stay earned: what you did still happened.
    /// </summary>
    public async Task<(bool Found, string? Problem)> DeleteAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (q is null) return (false, null);
        if (q.Kind == "payperiod") return (true, "A pay period quest goes once its steps are done.");
        if (q.Kind == "savings" && q.SavingsGoalId is { } goalId)
        {
            var goal = await db.SavingsGoals.SingleOrDefaultAsync(g => g.HouseholdId == householdId && g.Id == goalId, ct);
            if (goal is not null) db.SavingsGoals.Remove(goal);
        }
        db.Quests.Remove(q);
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    /// <summary>
    /// A quest that tracks itself (plan 5.3), with milestones every 20%: a savings goal's (made with the goal, so this
    /// gives back the one it has), or paying off a card or loan.
    /// </summary>
    public async Task<(QuestDto? Quest, string? Problem)> AddAutoAsync(Guid householdId, Guid userId, AutoQuestRequest req, CancellationToken ct)
    {
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        if (req.Kind == "savings")
        {
            var budget = await BudgetAsync(householdId, ct);
            if (budget.Goals.All(g => g.Id != req.Id)) return (null, "That savings goal isn’t there anymore.");
            await EnsureAsync(householdId, budget, today, ct);
            var id = await db.Quests.Where(x => x.HouseholdId == householdId && x.SavingsGoalId == req.Id).OrderBy(x => x.CreatedUtc).Select(x => x.Id).FirstAsync(ct);
            return (await GetAsync(householdId, id, ct), null);
        }
        if (req.Kind is not ("debt" or "payoff")) return (null, "Pick a savings goal or a card.");

        await auto.EnsureFreshAsync(householdId, ct); // the payoff plan as the Debt page shows it
        var summary = await debts.SummaryAsync(householdId, await money.ThisMonthAsync(householdId, ct), ct);
        var d = summary.Debts.SingleOrDefault(x => x.Id == req.Id);
        if (d is null) return (null, "That card or loan isn’t there anymore.");
        if (d.BalanceCents <= 0) return (null, "Nothing’s owed on it.");
        if (await db.Quests.AnyAsync(x => x.HouseholdId == householdId && x.DoneUtc == null && x.DebtId == req.Id, ct))
            return (null, "There’s already a quest for that.");
        var q = new Quest
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, CreatedByUserId = userId, Name = PayoffName(d), Kind = "debt", DebtId = d.Id,
            StartCents = d.BalanceCents, TargetDate = d.PaidOffBy, StartedOn = today, CreatedUtc = Now,
        };
        // Each step's day from the payoff plan: the first month it's projected at or under that balance.
        var group = new[] { summary.Credit, summary.Loans }.FirstOrDefault(gr => gr?.Series.Any(s => s.Id == d.Id) == true);
        var index = group?.Series.ToList().FindIndex(s => s.Id == d.Id) ?? -1;
        foreach (var p in AutoSteps)
        {
            var left = d.BalanceCents * (100 - p) / 100;
            DateOnly? due = index < 0 ? null : group!.Projection.FirstOrDefault(pt => pt.ByAccount[index] <= left)?.Month;
            if (due < today) due = today;
            db.Milestones.Add(new Milestone
            {
                Id = Guid.NewGuid(), HouseholdId = householdId, QuestId = q.Id, Title = p == 100 ? "Paid off" : $"Down to {Money(left)}", Percent = p, Due = due, Order = p,
            });
        }
        db.Quests.Add(q);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(householdId, q.Id, ct), null);
    }

    // ---- Milestones (a quest you made: the others tick their own) ----

    public async Task<(QuestDto? Quest, string? Problem)> AddMilestoneAsync(Guid householdId, Guid questId, MilestoneRequest req, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == questId && x.Kind == "manual", ct);
        if (q is null) return (null, null);
        if (CheckStep(req) is { } problem) return (null, problem);
        var count = await db.Milestones.CountAsync(m => m.QuestId == questId, ct);
        if (count >= MaxMilestones) return (null, $"Keep it to {MaxMilestones} milestones.");
        var order = await db.Milestones.Where(m => m.QuestId == questId).MaxAsync(m => (int?)m.Order, ct) ?? -1;
        db.Milestones.Add(new Milestone { Id = Guid.NewGuid(), HouseholdId = householdId, QuestId = questId, Title = req.Title!.Trim(), Due = req.Due, Order = order + 1 });
        await ReopenAsync(q, ct); // a new step means it isn't finished
        await db.SaveChangesAsync(ct);
        return (await GetAsync(householdId, questId, ct), null);
    }

    public async Task<(QuestDto? Quest, string? Problem)> UpdateMilestoneAsync(Guid householdId, Guid id, MilestoneRequest req, CancellationToken ct)
    {
        var m = await CustomStepAsync(householdId, id, ct);
        if (m is null) return (null, null);
        if (CheckStep(req) is { } problem) return (null, problem);
        m.Title = req.Title!.Trim();
        m.Due = req.Due;
        await db.SaveChangesAsync(ct);
        return (await GetAsync(householdId, m.QuestId, ct), null);
    }

    /// <summary>Deletes a milestone. Its tasks stay in the quest, under no milestone.</summary>
    public async Task<QuestDto?> DeleteMilestoneAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var m = await CustomStepAsync(householdId, id, ct);
        if (m is null) return null;
        await db.UserTasks.Where(t => t.MilestoneId == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.MilestoneId, (Guid?)null), ct);
        db.Milestones.Remove(m);
        await db.SaveChangesAsync(ct);
        return await GetAsync(householdId, m.QuestId, ct);
    }

    /// <summary>Ticks a milestone with no tasks, or takes the tick back. One with tasks ticks itself once they're done.</summary>
    public async Task<QuestDto?> TickMilestoneAsync(Guid householdId, Guid id, bool done, CancellationToken ct)
    {
        var m = await CustomStepAsync(householdId, id, ct);
        if (m is null) return null;
        var q = await db.Quests.SingleAsync(x => x.Id == m.QuestId, ct);
        if (!await db.UserTasks.AnyAsync(t => t.MilestoneId == id && t.Repeat == "none", ct))
        {
            if (done && m.DoneUtc is null)
            {
                m.DoneUtc = Now;
                await Xp.AwardAsync(db, householdId, $"milestone:{m.Id:N}", Xp.Milestone, $"Milestone: {m.Title}", Now, ct);
            }
            else if (!done && m.DoneUtc is not null)
            {
                m.DoneUtc = null;
                await Xp.TakeAsync(db, householdId, $"milestone:{m.Id:N}", ct);
                await ReopenAsync(q, ct);
            }
            await db.SaveChangesAsync(ct);
        }
        return await GetAsync(householdId, q.Id, ct);
    }

    /// <summary>Finishes a quest you made by hand (one with steps left can be finished too), or opens it again.</summary>
    public async Task<QuestDto?> FinishAsync(Guid householdId, Guid id, bool finish, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id && x.Kind == "manual", ct);
        if (q is null) return null;
        if (finish && q.DoneUtc is null) await CompleteAsync(q, ct);
        else if (!finish) await ReopenAsync(q, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(householdId, id, ct);
    }

    /// <summary>Opens a finished quest again (a task or milestone added or taken back), and takes back its points.</summary>
    public static async Task ReopenAsync(AppDbContext db, Quest q, CancellationToken ct)
    {
        if (q.DoneUtc is null) return;
        q.DoneUtc = null;
        await Xp.TakeAsync(db, q.HouseholdId, QuestKey(q.Id), ct);
    }

    private Task ReopenAsync(Quest q, CancellationToken ct) => ReopenAsync(db, q, ct);

    // ---- The quests that track themselves ----

    /// <summary>
    /// A savings quest for each savings goal (DECISIONS.md 420: goals are quests now), and none for a goal that's gone;
    /// and the pay period quest for the check you're on.
    /// </summary>
    private async Task EnsureAsync(Guid householdId, BudgetState budget, DateOnly today, CancellationToken ct)
    {
        await OneAtATimeAsync(householdId, async () =>
        {
            var have = await db.Quests.Where(q => q.HouseholdId == householdId && q.Kind == "savings").OrderBy(q => q.CreatedUtc).ToListAsync(ct);
            var goals = budget.Goals.ToDictionary(g => g.Id);
            var kept = new HashSet<Guid>();
            foreach (var q in have)
                if (q.SavingsGoalId is not { } gid || !goals.ContainsKey(gid) || !kept.Add(gid)) db.Quests.Remove(q); // its goal is gone, or a second one
            foreach (var g in budget.Goals.Where(g => !kept.Contains(g.Id)))
            {
                var q = new Quest
                {
                    Id = Guid.NewGuid(), HouseholdId = householdId, Name = g.Name.Length > 80 ? g.Name[..80] : g.Name, Kind = "savings", SavingsGoalId = g.Id,
                    StartedOn = today, TargetDate = g.TargetDate, CreatedUtc = Now,
                };
                db.Quests.Add(q);
                db.Milestones.AddRange(AutoSteps.Select(p => new Milestone
                {
                    Id = Guid.NewGuid(), HouseholdId = householdId, QuestId = q.Id, Title = $"{p}% saved", Percent = p, Order = p,
                }));
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        await payPeriods.SyncAsync(householdId, null, ct);
    }

    /// <summary>The payday of the newest pay period quest: the one whose steps tick themselves off.</summary>
    private static DateOnly? CurrentPayDate(IEnumerable<Quest> quests) => quests.Where(q => q.Kind == "payperiod").Max(q => q.PayDate);

    // ---- Where a quest stands ----

    /// <summary>Budget's goals and debts, read once for every quest made from them.</summary>
    public sealed record BudgetState(IReadOnlyList<SavingsGoalDto> Goals, IReadOnlyList<DebtDto> Debts)
    {
        public static readonly BudgetState None = new([], []);
    }

    private async Task<BudgetState> BudgetAsync(Guid householdId, CancellationToken ct)
    {
        // This month's amounts as the budget plans them, as Savings and Debt read them (so a payoff date matches theirs).
        await auto.EnsureFreshAsync(householdId, ct);
        var goals = (await savings.SummaryAsync(householdId, new Dictionary<Guid, AccountAmount>(), ct)).Goals;
        var owed = (await debts.SummaryAsync(householdId, await money.ThisMonthAsync(householdId, ct), ct)).Debts;
        return new BudgetState(goals, owed);
    }

    /// <summary>
    /// Where it stands, its milestones and its tasks. A savings or debt quest first ticks off every step its balance has
    /// reached (and keeps them: a dip later doesn't untick one). A quest you made ticks off each milestone whose tasks
    /// are all done; its bar is its steps done (each task, and each milestone with no tasks), and it finishes when
    /// they all are. Repeating tasks keep going, so they aren't counted.
    /// </summary>
    private TimeZoneInfo? zone;

    /// <summary>The household's time zone, looked up once per request.</summary>
    private async Task<TimeZoneInfo> ZoneAsync(Guid householdId, CancellationToken ct) =>
        zone ??= TimeZoneInfo.FindSystemTimeZoneById(await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct));

    private async Task<QuestDto> DtoAsync(Quest q, DateOnly today, BudgetState budget, DateOnly? currentPay, CancellationToken ct)
    {
        var steps = await db.Milestones.Where(m => m.QuestId == q.Id).OrderBy(m => m.Order).ThenBy(m => m.Due).ToListAsync(ct);
        var tasks = await db.UserTasks.Where(t => t.QuestId == q.Id).OrderBy(t => t.Order).ThenBy(t => t.CreatedUtc).ToListAsync(ct);
        var current = q.Kind == "payperiod" && q.PayDate == currentPay;
        var name = q.Name;
        string? progress = null;
        int? reached = null;
        var at = new Dictionary<Guid, int>();
        long? goalTarget = null;
        if (q.Kind == "savings" && budget.Goals.SingleOrDefault(g => g.Id == q.SavingsGoalId) is { } g)
        {
            name = g.Name;
            goalTarget = g.TargetCents;
            q.TargetDate = g.TargetDate;
            reached = g.TargetCents > 0 ? (int)Math.Min(100, g.SavedCents * 100 / g.TargetCents) : 0;
            progress = $"{Money(g.SavedCents)} of {Money(g.TargetCents)} saved";
        }
        else if (q.Kind == "debt" && budget.Debts.SingleOrDefault(d => d.Id == q.DebtId) is { } d && q.StartCents > 0)
        {
            reached = (int)Math.Clamp((q.StartCents.Value - d.BalanceCents) * 100 / q.StartCents.Value, 0, 100);
            progress = d.BalanceCents <= 0 ? "Paid off" : $"{Money(d.BalanceCents)} left of {Money(q.StartCents.Value)}";
        }
        else if (q.Kind == "debt" && budget != BudgetState.None)
            progress = "That card or loan isn’t there anymore";

        int percent;
        if (q.Kind is "savings" or "debt")
        {
            if (reached is { } r && q.DoneUtc is null)
            {
                foreach (var m in steps.Where(m => m.DoneUtc is null && m.Percent <= r))
                {
                    m.DoneUtc = Now;
                    await Xp.AwardAsync(db, q.HouseholdId, $"milestone:{m.Id:N}", Xp.Milestone, $"Milestone: {Title(m, goalTarget)}", Now, ct);
                }
                if (steps.Count > 0 && steps.All(m => m.DoneUtc is not null)) await CompleteAsync(q, ct);
            }
            foreach (var m in steps) at[m.Id] = m.Percent ?? 0;
            percent = q.DoneUtc is not null ? 100 : reached ?? 0;
        }
        else
        {
            // Each step in order: a milestone's tasks (or the milestone itself, with none), then the tasks under none.
            var once = tasks.Where(t => t.Repeat == "none").ToList();
            var units = new List<bool>();
            foreach (var m in steps)
            {
                var mine = once.Where(t => t.MilestoneId == m.Id).ToList();
                if (mine.Count > 0)
                {
                    var all = mine.All(t => t.DoneUtc is not null);
                    if (all && m.DoneUtc is null)
                    {
                        m.DoneUtc = Now;
                        await Xp.AwardAsync(db, q.HouseholdId, $"milestone:{m.Id:N}", Xp.Milestone, $"Milestone: {m.Title}", Now, ct);
                    }
                    else if (!all && m.DoneUtc is not null)
                    {
                        m.DoneUtc = null;
                        await Xp.TakeAsync(db, q.HouseholdId, $"milestone:{m.Id:N}", ct);
                    }
                    units.AddRange(mine.Select(t => t.DoneUtc is not null));
                }
                else units.Add(m.DoneUtc is not null);
                at[m.Id] = units.Count;
            }
            units.AddRange(once.Where(t => t.MilestoneId is null || steps.All(m => m.Id != t.MilestoneId)).Select(t => t.DoneUtc is not null));
            foreach (var m in steps) at[m.Id] = units.Count == 0 ? 0 : at[m.Id] * 100 / units.Count;
            var doneUnits = units.Count(u => u);
            if (q.Kind == "payperiod")
            {
                // Done once every step is: never failed, however long after payday that takes (DECISIONS.md 420).
                if (units.Count > 0 && doneUnits == units.Count) q.DoneUtc ??= Now;
                else q.DoneUtc = null;
            }
            else if (units.Count > 0 && doneUnits == units.Count && q.DoneUtc is null) await CompleteAsync(q, ct);
            percent = q.DoneUtc is not null ? 100 : units.Count == 0 ? 0 : doneUnits * 100 / units.Count;
            if (units.Count > 0)
                progress = once.Count > 0 ? $"{once.Count(t => t.DoneUtc is not null)} of {once.Count} tasks done" : $"{doneUnits} of {units.Count} milestones done";
        }

        var (pace, paceText) = Pace(q, steps, today, current);
        // The day something was done is the household's day, not UTC's: done in the evening is still today.
        var tz = await ZoneAsync(q.HouseholdId, ct);
        DateOnly? Day(DateTime? utc) => utc is { } u ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(u, DateTimeKind.Utc), tz)) : null;
        var counts = tasks.Where(t => t.Repeat == "none" && t.MilestoneId is not null).GroupBy(t => t.MilestoneId!.Value).ToDictionary(x => x.Key, x => x.Count());
        return new QuestDto(q.Id, name, q.Why, q.Kind, q.StartedOn, q.TargetDate, q.DoneUtc is not null, Day(q.DoneUtc), pace, paceText, percent,
            progress,
            steps.Select(m => new MilestoneDto(m.Id, Title(m, goalTarget), m.Due, m.DoneUtc is not null, Day(m.DoneUtc),
                m.Percent is not null || counts.ContainsKey(m.Id), at.GetValueOrDefault(m.Id), counts.GetValueOrDefault(m.Id))).ToList(),
            tasks.Select(t => QuestsService.Dto(t, auto: current && t.AutoKey is not null)).ToList(),
            q.SavingsGoalId, q.DebtId, q.PayDate, current,
            q.Kind != "payperiod");
    }

    /// <summary>A savings milestone's name, from the goal's target as it is now ("$400 saved", "Goal reached: $1,000").</summary>
    private static string Title(Milestone m, long? target) =>
        target is { } t && m.Percent is { } p ? p == 100 ? $"Goal reached: {Money(t)}" : $"{Money(t * p / 100)} saved" : m.Title;

    /// <summary>
    /// On track or behind (DECISIONS.md 388), from dates and progress only: behind while a milestone is past its day
    /// undone, or the target day has gone by. A pay period quest is never behind.
    /// </summary>
    public static (string Pace, string? Text) Pace(Quest q, IReadOnlyList<Milestone> steps, DateOnly today, bool current = false)
    {
        if (q.DoneUtc is not null) return ("done", "Done");
        if (q.Kind == "payperiod") return ("open", current ? null : "Earlier Paycheck");
        var late = steps.Count(m => m.DoneUtc is null && m.Due < today);
        if (late > 0) return ("behind", "Behind");
        if (q.TargetDate < today) return ("behind", "Past Target");
        return steps.Any(m => m.Due is not null) || q.TargetDate is not null ? ("onTrack", "On Track") : ("open", null);
    }

    private async Task CompleteAsync(Quest q, CancellationToken ct)
    {
        q.DoneUtc = Now;
        await Xp.AwardAsync(db, q.HouseholdId, QuestKey(q.Id), Xp.Quest, $"Quest done: {q.Name}", Now, ct);
    }

    private static string QuestKey(Guid id) => $"quest:{id:N}";

    private Task<Milestone?> CustomStepAsync(Guid householdId, Guid id, CancellationToken ct) =>
        db.Milestones.Where(m => m.HouseholdId == householdId && m.Id == id && m.Percent == null).SingleOrDefaultAsync(ct);

    private static string? Apply(Quest q, QuestRequest req, DateOnly startedOn)
    {
        var name = req.Name?.Trim() ?? "";
        if (name.Length == 0) return "Give it a name.";
        if (name.Length > 80) return "Keep the name to 80 characters.";
        var why = string.IsNullOrWhiteSpace(req.Why) ? null : req.Why.Trim();
        if (why?.Length > 300) return "Keep why it matters to 300 characters.";
        if (q.Kind == "manual")
        {
            if (req.TargetDate < startedOn) return "Pick a target day on or after the day it started.";
            q.TargetDate = req.TargetDate;
        }
        q.Name = name;
        q.Why = why;
        return null;
    }

    private static string? CheckStep(MilestoneRequest m)
    {
        var title = m.Title?.Trim() ?? "";
        if (title.Length == 0) return "Give each milestone a name.";
        if (title.Length > 80) return "Keep a milestone’s name to 80 characters.";
        return null;
    }

    private static string PayoffName(DebtDto d) => $"Pay off {d.Name}";

    /// <summary>"$1,000" or "$412.50".</summary>
    public static string Money(long cents) => (cents / 100m).ToString(cents % 100 == 0 ? "C0" : "C", CultureInfo.GetCultureInfo("en-US"));
}

/// <summary>
/// Pay period quests (DECISIONS.md 420): one for each paycheck, made on its payday, named for the days it covers ("Dec 7
/// – 22 Pay Period"), with the payday plan's steps as its tasks. While it's the check you're on, its tasks tick
/// themselves off as the plan's steps do. Once the next check comes, what's left stays (to tick off by hand) until done.
/// </summary>
public sealed class PayPeriodQuests(AppDbContext db, PaydayService payday, TimeProvider clock)
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Gates = new();

    /// <summary>Makes or updates the quest for the check you're on; its id, or null with no steps to do.</summary>
    public async Task<Guid?> SyncAsync(Guid householdId, PaydayDto? known, CancellationToken ct)
    {
        var p = known ?? await payday.GetAsync(householdId, ct);
        var check = p.Checks.FirstOrDefault(c => c.IsCurrent && c.Plan is { Items.Count: > 0 });
        if (check?.Plan is not { } plan) return null;
        var next = p.Checks.FirstOrDefault(c => c.PayDate > check.PayDate);
        var name = Name(check.PayDate, next?.PayDate);
        var now = clock.GetUtcNow().UtcDateTime;

        var gate = Gates.GetOrAdd(householdId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.PayDate == check.PayDate, ct);
            if (q is null)
            {
                q = new Quest
                {
                    Id = Guid.NewGuid(), HouseholdId = householdId, Name = name, Kind = "payperiod", PayDate = check.PayDate, StartedOn = check.PayDate,
                    TargetDate = next?.PayDate, CreatedUtc = now,
                };
                db.Quests.Add(q);
            }
            (q.Name, q.TargetDate) = (name, next?.PayDate);
            var tasks = await db.UserTasks.Where(t => t.QuestId == q.Id).ToListAsync(ct);
            var keys = plan.Items.Select(i => i.Key).ToHashSet();
            for (var i = 0; i < plan.Items.Count; i++)
            {
                var item = plan.Items[i];
                var t = tasks.FirstOrDefault(x => x.AutoKey == item.Key);
                if (t is null)
                {
                    t = new UserTask { Id = Guid.NewGuid(), HouseholdId = householdId, QuestId = q.Id, AutoKey = item.Key, Title = "", CreatedUtc = now };
                    db.UserTasks.Add(t);
                }
                t.Title = item.Label.Length > 80 ? item.Label[..80] : item.Label;
                t.Order = i;
                var done = item.Done || item.Skipped;
                t.DoneUtc = done ? t.DoneUtc ?? now : null;
            }
            // A step the plan dropped goes, unless it was done.
            db.UserTasks.RemoveRange(tasks.Where(t => t.AutoKey is not null && !keys.Contains(t.AutoKey) && t.DoneUtc is null));
            var open = plan.Items.Count(i => !i.Done && !i.Skipped);
            q.DoneUtc = open == 0 ? q.DoneUtc ?? now : null;
            await db.SaveChangesAsync(ct);
            return q.Id;
        }
        catch (DbUpdateException)
        {
            // Made at the same moment by another request: that one stands.
            db.ChangeTracker.Clear();
            return await db.Quests.Where(x => x.HouseholdId == householdId && x.PayDate == check.PayDate).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>"Dec 7 – 22 Pay Period", "Dec 22 – Jan 7 Pay Period", or "Dec 7 Pay Period" with no next payday yet.</summary>
    public static string Name(DateOnly pay, DateOnly? next)
    {
        var first = pay.ToString("MMM d", CultureInfo.InvariantCulture);
        if (next is not { } n) return $"{first} Pay Period";
        var last = n.Month == pay.Month && n.Year == pay.Year ? n.Day.ToString(CultureInfo.InvariantCulture) : n.ToString("MMM d", CultureInfo.InvariantCulture);
        return $"{first} – {last} Pay Period";
    }
}

/// <summary>
/// Quests on the task list (plan 4.3): a milestone of a quest you made, due this week or late, that has no tasks of its
/// own (one with tasks ticks itself off once they're done, and its dated tasks are on the list themselves).
/// </summary>
public sealed class QuestTaskSource(AppDbContext db, TimeProvider clock) : ITaskSource
{
    public async Task<IReadOnlyList<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct)
    {
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        var weekEnd = today.AddDays(6);
        var open = await db.Quests.AsNoTracking().Where(q => q.HouseholdId == householdId && q.DoneUtc == null && q.Kind == "manual").ToListAsync(ct);
        var ids = open.Select(q => q.Id).ToList();
        var steps = await db.Milestones.AsNoTracking()
            .Where(m => ids.Contains(m.QuestId) && m.Percent == null && m.DoneUtc == null && m.Due != null && m.Due <= weekEnd)
            .Where(m => !db.UserTasks.Any(t => t.MilestoneId == m.Id && t.Repeat == "none")).ToListAsync(ct);
        return steps.Select(m => new TaskItem("quests", $"milestone:{m.Id:N}", m.Title, open.Single(q => q.Id == m.QuestId).Name, m.Due, "todo", null,
            $"#/quests/quest/{m.QuestId}", true)).ToList();
    }
}

/// <summary>
/// Quests on Days (plan 4.2): each milestone still to reach on its day, each open quest's target day, and each pay
/// period quest still going on its payday.
/// </summary>
public sealed class QuestTimelineSource(AppDbContext db) : ITimelineSource
{
    public async Task<IReadOnlyList<TimelineItem>> ItemsAsync(Guid householdId, Guid viewerUserId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var open = await db.Quests.AsNoTracking().Where(q => q.HouseholdId == householdId && q.DoneUtc == null).ToListAsync(ct);
        var ids = open.Select(q => q.Id).ToList();
        var steps = await db.Milestones.AsNoTracking()
            .Where(m => ids.Contains(m.QuestId) && m.DoneUtc == null && m.Due >= from && m.Due <= to).ToListAsync(ct);
        var items = steps.Select(m => new TimelineItem("quests", $"milestone:{m.Id:N}", "milestone", m.Title, m.Due!.Value.ToDateTime(TimeOnly.MinValue), null, true,
            open.Single(q => q.Id == m.QuestId).Name, $"#/quests/quest/{m.QuestId}", "quests")).ToList();
        items.AddRange(open.Where(q => q.Kind != "payperiod" && q.TargetDate >= from && q.TargetDate <= to)
            .Select(q => new TimelineItem("quests", $"quest:{q.Id:N}", "quest", $"Target: {q.Name}", q.TargetDate!.Value.ToDateTime(TimeOnly.MinValue), null, true,
                q.Why, $"#/quests/quest/{q.Id}", "quests")));
        items.AddRange(open.Where(q => q.Kind == "payperiod" && q.PayDate >= from && q.PayDate <= to)
            .Select(q => new TimelineItem("quests", $"quest:{q.Id:N}", "quest", q.Name, q.PayDate!.Value.ToDateTime(TimeOnly.MinValue), null, true,
                "Pay period tasks", $"#/quests/quest/{q.Id}", "quests")));
        return items;
    }
}

public static class QuestEndpoints
{
    public static void MapQuestEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/quests").RequireAuthorization();

        g.MapGet("", async (HttpContext ctx, QuestService quests, CancellationToken ct) => Results.Ok(await quests.ListAsync(ctx.User.HouseholdId(), ct)));

        g.MapGet("/{id:guid}", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Found(await quests.GetAsync(ctx.User.HouseholdId(), id, ct)));

        // The pay period quest for the check you're on: where Budget's "pay period tasks" links go.
        g.MapGet("/payperiod", async (HttpContext ctx, QuestService quests, CancellationToken ct) =>
            await quests.CurrentPayPeriodAsync(ctx.User.HouseholdId(), ct) is { } q ? Results.Ok(q) : Results.NoContent());

        g.MapPost("", async (QuestRequest req, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Answer(await quests.AddAsync(ctx.User.HouseholdId(), ctx.User.UserId(), req, ct)));

        g.MapPost("/auto", async (AutoQuestRequest req, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Answer(await quests.AddAutoAsync(ctx.User.HouseholdId(), ctx.User.UserId(), req, ct)));

        g.MapPut("/{id:guid}", async (Guid id, QuestRequest req, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Answer(await quests.UpdateAsync(ctx.User.HouseholdId(), id, req, ct)));

        g.MapDelete("/{id:guid}", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            await quests.DeleteAsync(ctx.User.HouseholdId(), id, ct) switch
            {
                (false, _) => Results.NotFound(),
                (_, { } problem) => Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest),
                _ => Results.NoContent(),
            });

        g.MapPost("/{id:guid}/finish", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Found(await quests.FinishAsync(ctx.User.HouseholdId(), id, true, ct)));
        g.MapPost("/{id:guid}/reopen", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Found(await quests.FinishAsync(ctx.User.HouseholdId(), id, false, ct)));

        g.MapPost("/{id:guid}/milestones", async (Guid id, MilestoneRequest req, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Answer(await quests.AddMilestoneAsync(ctx.User.HouseholdId(), id, req, ct)));
        g.MapPut("/milestones/{id:guid}", async (Guid id, MilestoneRequest req, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Answer(await quests.UpdateMilestoneAsync(ctx.User.HouseholdId(), id, req, ct)));
        g.MapDelete("/milestones/{id:guid}", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Found(await quests.DeleteMilestoneAsync(ctx.User.HouseholdId(), id, ct)));
        g.MapPost("/milestones/{id:guid}/done", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Found(await quests.TickMilestoneAsync(ctx.User.HouseholdId(), id, true, ct)));
        g.MapPost("/milestones/{id:guid}/undo", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Found(await quests.TickMilestoneAsync(ctx.User.HouseholdId(), id, false, ct)));
    }

    private static IResult Found(QuestDto? q) => q is not null ? Results.Ok(q) : Results.NotFound();

    private static IResult Answer((QuestDto? Quest, string? Problem) r) =>
        r.Problem is not null ? Results.Problem(r.Problem, statusCode: StatusCodes.Status400BadRequest)
        : r.Quest is not null ? Results.Ok(r.Quest)
        : Results.NotFound();
}
