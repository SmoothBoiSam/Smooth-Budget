using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Debt;
using SmoothBudget.Api.Life;
using SmoothBudget.Api.Savings;
using SmoothBudget.Core.Budgeting;

namespace SmoothBudget.Api.Quests;

public sealed record MilestoneDto(Guid Id, string Title, DateOnly? Due, bool Done, DateOnly? DoneOn, bool Auto);
public sealed record HabitWeekDto(DateOnly Start, int Count, bool Met);
/// <param name="Streak">Weeks met in a row, up to this one (this week counts once it's met; until then the streak runs to last week).</param>
public sealed record HabitDto(int PerWeek, int Weeks, int Streak, int WeeksMet, int ThisWeek, bool CheckedInToday, IReadOnlyList<HabitWeekDto> WeekList);

/// <param name="Pace">"done", "onTrack", "behind", or "open" (nothing dated to measure by).</param>
/// <param name="Progress">For a quest made from Budget: where the money is ("$412 of $1,000 saved").</param>
public sealed record QuestDto(
    Guid Id, string Name, string? Why, string Kind, DateOnly StartedOn, DateOnly? TargetDate, bool Done, DateOnly? DoneOn, string Pace, string? PaceText,
    int Percent, string? Progress, IReadOnlyList<MilestoneDto> Milestones, HabitDto? Habit);

/// <summary>A quest Budget could start for you in one tap: "savings" (a goal) or "payoff" (a card or loan).</summary>
public sealed record QuestSuggestionDto(string Kind, Guid Id, string Name, string Detail);

/// <param name="LevelStartXp">The points the level began at; <paramref name="NextLevelXp"/> the points the next one starts at.</param>
public sealed record LevelDto(int Level, int Xp, int LevelStartXp, int NextLevelXp, IReadOnlyList<XpDto> Recent);
public sealed record XpDto(string Label, int Points, DateTime Utc);

public sealed record QuestsDto(LevelDto Level, IReadOnlyList<QuestDto> Quests, IReadOnlyList<QuestSuggestionDto> Suggestions);

public sealed record MilestoneRequest(string? Title, DateOnly? Due);
/// <param name="Kind">"custom" or "habit".</param>
public sealed record QuestRequest(string? Name, string? Why, DateOnly? TargetDate, string? Kind, int? PerWeek, int? Weeks, IReadOnlyList<MilestoneRequest>? Milestones);
/// <param name="Kind">"savings" (Id: a savings goal) or "payoff" (Id: a card or loan).</param>
public sealed record AutoQuestRequest(string? Kind, Guid Id);

/// <summary>
/// Points and levels (plan 5.3, DECISIONS.md 389). Light on purpose: points for things done, none taken for things not
/// done. A level needs 100 more points than the one before (100, 300, 600, 1,000…).
/// </summary>
public static class Xp
{
    public const int Todo = 10, Milestone = 25, CheckIn = 5, Quest = 100;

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
/// Smooth Quests' goals (Smooth Life plan 5.3, DECISIONS.md 387–389): quests with milestones and a roadmap, habits with
/// a streak, quests made from Budget's savings goals and cards, and the points for all of it.
/// </summary>
public sealed class QuestService(
    AppDbContext db, TimeProvider clock, SavingsService savings, DebtService debts, Budget.MoneyPlanService money, Budget.AutoBudgetService auto)
{
    public static readonly IReadOnlyList<int> AutoSteps = [25, 50, 75, 100];
    public const int MaxMilestones = 20;
    public const int MaxWeeks = 52;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Every quest, open ones first, each with where it stands; your level; and what Budget could start.</summary>
    public async Task<QuestsDto> ListAsync(Guid householdId, CancellationToken ct)
    {
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        var quests = await db.Quests.Where(q => q.HouseholdId == householdId).OrderBy(q => q.DoneUtc != null).ThenBy(q => q.CreatedUtc).ToListAsync(ct);
        var budget = await BudgetAsync(householdId, ct);
        var dtos = new List<QuestDto>();
        foreach (var q in quests) dtos.Add(await DtoAsync(q, today, budget, ct));
        await db.SaveChangesAsync(ct); // milestones that ticked themselves off, and their points

        // Budget's suggestions: a goal not yet reached, a card or loan with something owed, each without an open quest.
        var taken = quests.Where(q => q.DoneUtc is null).SelectMany(q => new[] { q.SavingsGoalId, q.DebtId }).OfType<Guid>().ToHashSet();
        var suggestions = budget.Goals.Where(g => !g.Reached && g.TargetCents > 0 && !taken.Contains(g.Id))
            .Select(g => new QuestSuggestionDto("savings", g.Id, SavingsName(g), $"{Money(g.SavedCents)} saved so far"))
            .Concat(budget.Debts.Where(d => !d.IsHidden && d.BalanceCents > 0 && !taken.Contains(d.Id))
                .Select(d => new QuestSuggestionDto("payoff", d.Id, PayoffName(d), $"{Money(d.BalanceCents)} owed")))
            .ToList();
        return new QuestsDto(await Xp.LevelAsync(db, householdId, ct), dtos, suggestions);
    }

    public async Task<QuestDto?> GetAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (q is null) return null;
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        var dto = await DtoAsync(q, today, q.Kind is "savings" or "payoff" ? await BudgetAsync(householdId, ct) : BudgetState.None, ct);
        await db.SaveChangesAsync(ct);
        return dto;
    }

    public async Task<(QuestDto? Quest, string? Problem)> AddAsync(Guid householdId, Guid userId, QuestRequest req, CancellationToken ct)
    {
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        var kind = req.Kind ?? "custom";
        if (kind is not ("custom" or "habit")) return (null, "Pick a quest or a habit.");
        var q = new Quest { Id = Guid.NewGuid(), HouseholdId = householdId, CreatedByUserId = userId, Name = "", Kind = kind, StartedOn = today, CreatedUtc = Now };
        if (Apply(q, req, today) is { } problem) return (null, problem);
        var steps = (req.Milestones ?? []).Where(m => !string.IsNullOrWhiteSpace(m.Title)).ToList();
        if (kind == "custom")
        {
            if (steps.Count > MaxMilestones) return (null, $"Keep it to {MaxMilestones} milestones.");
            foreach (var m in steps)
                if (CheckStep(m) is { } p) return (null, p);
            db.Milestones.AddRange(steps.Select((m, i) => new Milestone { Id = Guid.NewGuid(), HouseholdId = householdId, QuestId = q.Id, Title = m.Title!.Trim(), Due = m.Due, Order = i }));
        }
        db.Quests.Add(q);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(householdId, q.Id, ct), null);
    }

    /// <summary>Its name, why, and target day (and a habit's count and weeks). Null problem and null quest: not found.</summary>
    public async Task<(QuestDto? Quest, string? Problem)> UpdateAsync(Guid householdId, Guid id, QuestRequest req, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (q is null) return (null, null);
        if (Apply(q, req with { Kind = q.Kind }, q.StartedOn) is { } problem) return (null, problem);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(householdId, id, ct), null);
    }

    public async Task<bool> DeleteAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (q is null) return false;
        // Points earned stay earned: what you did still happened.
        db.Quests.Remove(q);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>A quest from a savings goal or a card or loan (plan 5.3), with milestones at 25, 50, 75 and 100%.</summary>
    public async Task<(QuestDto? Quest, string? Problem)> AddAutoAsync(Guid householdId, Guid userId, AutoQuestRequest req, CancellationToken ct)
    {
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        var q = new Quest { Id = Guid.NewGuid(), HouseholdId = householdId, CreatedByUserId = userId, Name = "", StartedOn = today, CreatedUtc = Now };
        var steps = new List<Milestone>();
        Milestone Step(string title, int percent, DateOnly? due) =>
            new() { Id = Guid.NewGuid(), HouseholdId = householdId, QuestId = q.Id, Title = title, Percent = percent, Due = due, Order = percent };
        if (req.Kind == "savings")
        {
            var g = (await savings.SummaryAsync(householdId, new Dictionary<Guid, AccountAmount>(), ct)).Goals.SingleOrDefault(x => x.Id == req.Id);
            if (g is null) return (null, "That savings goal isn’t there anymore.");
            if (g.Reached || g.TargetCents <= 0) return (null, "That goal’s already reached.");
            q.Kind = "savings";
            q.SavingsGoalId = g.Id;
            q.Name = SavingsName(g);
            q.TargetDate = g.TargetDate ?? g.ProjectedDate;
            // Each step's day: spread from today to the target by what's still to save.
            foreach (var p in AutoSteps)
            {
                var at = g.TargetCents * p / 100;
                if (at <= g.SavedCents) continue; // already there: not a step ahead
                DateOnly? due = q.TargetDate is { } end && end > today
                    ? today.AddDays((int)Math.Round((end.DayNumber - today.DayNumber) * (double)(at - g.SavedCents) / (g.TargetCents - g.SavedCents)))
                    : null;
                steps.Add(Step(p == 100 ? $"Goal reached: {Money(g.TargetCents)}" : $"{Money(at)} saved", p, due));
            }
        }
        else if (req.Kind == "payoff")
        {
            await auto.EnsureFreshAsync(householdId, ct); // the payoff plan as the Debt page shows it
            var summary = await debts.SummaryAsync(householdId, await money.ThisMonthAsync(householdId, ct), ct);
            var d = summary.Debts.SingleOrDefault(x => x.Id == req.Id);
            if (d is null) return (null, "That card or loan isn’t there anymore.");
            if (d.BalanceCents <= 0) return (null, "Nothing’s owed on it.");
            q.Kind = "payoff";
            q.DebtId = d.Id;
            q.StartCents = d.BalanceCents;
            q.Name = PayoffName(d);
            q.TargetDate = d.PaidOffBy;
            // Each step's day from the payoff plan: the first month it's projected at or under that balance.
            var group = new[] { summary.Credit, summary.Loans }.FirstOrDefault(gr => gr?.Series.Any(s => s.Id == d.Id) == true);
            var index = group?.Series.ToList().FindIndex(s => s.Id == d.Id) ?? -1;
            foreach (var p in AutoSteps)
            {
                var left = d.BalanceCents * (100 - p) / 100;
                DateOnly? due = index < 0 ? null : group!.Projection.FirstOrDefault(pt => pt.ByAccount[index] <= left)?.Month;
                if (due < today) due = today;
                steps.Add(Step(p == 100 ? "Paid off" : $"Down to {Money(left)}", p, due));
            }
        }
        else return (null, "Pick a savings goal or a card.");

        if (await db.Quests.AnyAsync(x => x.HouseholdId == householdId && x.DoneUtc == null && (x.SavingsGoalId == req.Id || x.DebtId == req.Id), ct))
            return (null, "There’s already a quest for that.");
        db.Quests.Add(q);
        db.Milestones.AddRange(steps);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(householdId, q.Id, ct), null);
    }

    // ---- Milestones (a custom quest's: a quest from Budget ticks its own) ----

    public async Task<(QuestDto? Quest, string? Problem)> AddMilestoneAsync(Guid householdId, Guid questId, MilestoneRequest req, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == questId && x.Kind == "custom", ct);
        if (q is null) return (null, null);
        if (CheckStep(req) is { } problem) return (null, problem);
        var count = await db.Milestones.CountAsync(m => m.QuestId == questId, ct);
        if (count >= MaxMilestones) return (null, $"Keep it to {MaxMilestones} milestones.");
        db.Milestones.Add(new Milestone { Id = Guid.NewGuid(), HouseholdId = householdId, QuestId = questId, Title = req.Title!.Trim(), Due = req.Due, Order = count });
        q.DoneUtc = null; // a new step means it isn't finished
        await Xp.TakeAsync(db, householdId, QuestKey(q.Id), ct);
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

    public async Task<QuestDto?> DeleteMilestoneAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var m = await CustomStepAsync(householdId, id, ct);
        if (m is null) return null;
        db.Milestones.Remove(m);
        await db.SaveChangesAsync(ct);
        return await GetAsync(householdId, m.QuestId, ct);
    }

    /// <summary>Ticks a milestone, or takes the tick back. The last one ticked finishes the quest.</summary>
    public async Task<QuestDto?> TickMilestoneAsync(Guid householdId, Guid id, bool done, CancellationToken ct)
    {
        var m = await CustomStepAsync(householdId, id, ct);
        if (m is null) return null;
        var q = await db.Quests.SingleAsync(x => x.Id == m.QuestId, ct);
        if (done && m.DoneUtc is null)
        {
            m.DoneUtc = Now;
            await Xp.AwardAsync(db, householdId, $"milestone:{m.Id:N}", Xp.Milestone, $"Milestone: {m.Title}", Now, ct);
            if (q.DoneUtc is null && await db.Milestones.Where(x => x.QuestId == q.Id && x.Id != m.Id).AllAsync(x => x.DoneUtc != null, ct))
                await CompleteAsync(q, ct);
        }
        else if (!done && m.DoneUtc is not null)
        {
            m.DoneUtc = null;
            await Xp.TakeAsync(db, householdId, $"milestone:{m.Id:N}", ct);
            if (q.DoneUtc is not null) await ReopenAsync(q, ct);
        }
        await db.SaveChangesAsync(ct);
        return await GetAsync(householdId, q.Id, ct);
    }

    /// <summary>Finishes a custom quest or habit by hand (one with steps left can be finished too), or opens it again.</summary>
    public async Task<QuestDto?> FinishAsync(Guid householdId, Guid id, bool finish, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id && (x.Kind == "custom" || x.Kind == "habit"), ct);
        if (q is null) return null;
        if (finish && q.DoneUtc is null) await CompleteAsync(q, ct);
        else if (!finish && q.DoneUtc is not null) await ReopenAsync(q, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(householdId, id, ct);
    }

    // ---- Habits ----

    /// <summary>Checks in for today (or takes today's back). Meeting the last week it needs finishes the habit.</summary>
    public async Task<QuestDto?> CheckInAsync(Guid householdId, Guid id, bool add, CancellationToken ct)
    {
        var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id && x.Kind == "habit", ct);
        if (q is null) return null;
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        var key = $"checkin:{q.Id:N}:{today:yyyy-MM-dd}";
        var existing = await db.QuestCheckIns.SingleOrDefaultAsync(c => c.QuestId == id && c.Day == today, ct);
        if (add && existing is null)
        {
            db.QuestCheckIns.Add(new QuestCheckIn { Id = Guid.NewGuid(), HouseholdId = householdId, QuestId = id, Day = today });
            await Xp.AwardAsync(db, householdId, key, Xp.CheckIn, $"Checked in: {q.Name}", Now, ct);
        }
        else if (!add && existing is not null)
        {
            db.QuestCheckIns.Remove(existing);
            await Xp.TakeAsync(db, householdId, key, ct);
        }
        await db.SaveChangesAsync(ct);
        return await GetAsync(householdId, id, ct);
    }

    /// <summary>The Sunday a week starts on, as Days counts weeks.</summary>
    public static DateOnly WeekStart(DateOnly d) => d.AddDays(-(int)d.DayOfWeek);

    /// <summary>
    /// A habit's weeks, from the one it started in to this one (or its last), each with its check-ins; the streak; and
    /// how many weeks met.
    /// </summary>
    public static HabitDto Habit(Quest q, IReadOnlyCollection<DateOnly> checkIns, DateOnly today)
    {
        var per = q.PerWeek ?? 1;
        var weeks = q.Weeks ?? 1;
        var first = WeekStart(q.StartedOn);
        var current = WeekStart(today);
        var list = new List<HabitWeekDto>();
        for (var w = first; w <= current && list.Count < weeks; w = w.AddDays(7))
        {
            var n = checkIns.Count(d => d >= w && d < w.AddDays(7));
            list.Add(new HabitWeekDto(w, n, n >= per));
        }
        // The streak runs back from this week once it's met, or from last week while this one is still going.
        var streak = 0;
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (list[i].Met) streak++;
            else if (i == list.Count - 1 && list[i].Start == current) continue;
            else break;
        }
        var thisWeek = checkIns.Count(d => d >= current && d < current.AddDays(7));
        return new HabitDto(per, weeks, streak, list.Count(w => w.Met), thisWeek, checkIns.Contains(today), list);
    }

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
    /// Where it stands, and its milestones. A quest from Budget first ticks off every step its balance has reached (and
    /// keeps them: a dip later doesn't untick one); the last finishes it.
    /// </summary>
    private async Task<QuestDto> DtoAsync(Quest q, DateOnly today, BudgetState budget, CancellationToken ct)
    {
        var steps = await db.Milestones.Where(m => m.QuestId == q.Id).OrderBy(m => m.Order).ThenBy(m => m.Due).ToListAsync(ct);
        string? progress = null;
        int? reached = null;
        if (q.Kind == "savings" && budget.Goals.SingleOrDefault(g => g.Id == q.SavingsGoalId) is { } g && g.TargetCents > 0)
        {
            reached = (int)Math.Min(100, g.SavedCents * 100 / g.TargetCents);
            progress = $"{Money(g.SavedCents)} of {Money(g.TargetCents)} saved";
        }
        else if (q.Kind == "payoff" && budget.Debts.SingleOrDefault(d => d.Id == q.DebtId) is { } d && q.StartCents > 0)
        {
            reached = (int)Math.Clamp((q.StartCents.Value - d.BalanceCents) * 100 / q.StartCents.Value, 0, 100);
            progress = d.BalanceCents <= 0 ? "Paid off" : $"{Money(d.BalanceCents)} left of {Money(q.StartCents.Value)}";
        }
        else if (q.Kind is "savings" or "payoff" && budget != BudgetState.None)
            progress = q.Kind == "savings" ? "That savings goal isn’t there anymore" : "That card or loan isn’t there anymore";
        if (reached is { } r && q.DoneUtc is null)
        {
            foreach (var m in steps.Where(m => m.DoneUtc is null && m.Percent <= r))
            {
                m.DoneUtc = Now;
                await Xp.AwardAsync(db, q.HouseholdId, $"milestone:{m.Id:N}", Xp.Milestone, $"Milestone: {m.Title}", Now, ct);
            }
            if (steps.Count > 0 && steps.All(m => m.DoneUtc is not null)) await CompleteAsync(q, ct);
        }

        HabitDto? habit = null;
        if (q.Kind == "habit")
        {
            var days = await db.QuestCheckIns.Where(c => c.QuestId == q.Id).Select(c => c.Day).ToListAsync(ct);
            habit = Habit(q, days, today);
            if (q.DoneUtc is null && habit.WeeksMet >= habit.Weeks) await CompleteAsync(q, ct);
        }

        var done = q.DoneUtc is not null;
        var percent = done ? 100
            : habit is not null ? habit.WeeksMet * 100 / Math.Max(1, habit.Weeks)
            : reached ?? (steps.Count == 0 ? 0 : steps.Count(m => m.DoneUtc is not null) * 100 / steps.Count);
        var (pace, paceText) = Pace(q, steps, habit, today);
        return new QuestDto(q.Id, q.Name, q.Why, q.Kind, q.StartedOn, q.TargetDate, done, q.DoneUtc is { } du ? DateOnly.FromDateTime(du) : null, pace, paceText, percent,
            progress, steps.Select(m => new MilestoneDto(m.Id, m.Title, m.Due, m.DoneUtc is not null, m.DoneUtc is { } x ? DateOnly.FromDateTime(x) : null, m.Percent is not null)).ToList(),
            habit);
    }

    /// <summary>
    /// On track or behind (DECISIONS.md 388), from dates and progress only: behind while a milestone is past its day
    /// undone (or the target day has gone by), or a habit has a finished week it didn't meet.
    /// </summary>
    public static (string Pace, string? Text) Pace(Quest q, IReadOnlyList<Milestone> steps, HabitDto? habit, DateOnly today)
    {
        if (q.DoneUtc is not null) return ("done", "Done");
        if (habit is not null)
        {
            var finished = habit.WeekList.Where(w => w.Start < WeekStart(today)).ToList();
            var short_ = finished.Count(w => !w.Met);
            return short_ == 0 ? ("onTrack", "On track") : ("behind", short_ == 1 ? "A week short so far" : $"{short_} weeks short so far");
        }
        var late = steps.Count(m => m.DoneUtc is null && m.Due < today);
        if (late > 0) return ("behind", late == 1 ? "Behind: a milestone is past its day" : $"Behind: {late} milestones are past their day");
        if (q.TargetDate < today) return ("behind", "Past its target day");
        return steps.Any(m => m.Due is not null) || q.TargetDate is not null ? ("onTrack", "On track") : ("open", null);
    }

    private async Task CompleteAsync(Quest q, CancellationToken ct)
    {
        q.DoneUtc = Now;
        await Xp.AwardAsync(db, q.HouseholdId, QuestKey(q.Id), Xp.Quest, $"Quest done: {q.Name}", Now, ct);
    }

    private async Task ReopenAsync(Quest q, CancellationToken ct)
    {
        q.DoneUtc = null;
        await Xp.TakeAsync(db, q.HouseholdId, QuestKey(q.Id), ct);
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
        if (q.Kind == "habit")
        {
            if (req.PerWeek is not (>= 1 and <= 7)) return "Pick 1 to 7 times a week.";
            if (req.Weeks is not { } w || w < 1 || w > MaxWeeks) return $"Pick 1 to {MaxWeeks} weeks.";
            q.PerWeek = req.PerWeek;
            q.Weeks = req.Weeks;
            q.TargetDate = WeekStart(startedOn).AddDays(7 * req.Weeks.Value - 1);
        }
        else if (q.Kind == "custom")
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

    private static string SavingsName(SavingsGoalDto g) => $"Save {Money(g.TargetCents)} for {g.Name}";

    private static string PayoffName(DebtDto d) =>
        d.PaidOffBy is { } by ? $"Pay off {d.Name} by {by.ToString("MMM yyyy", CultureInfo.InvariantCulture)}" : $"Pay off {d.Name}";

    /// <summary>"$1,000" or "$412.50".</summary>
    public static string Money(long cents) => (cents / 100m).ToString(cents % 100 == 0 ? "C0" : "C", CultureInfo.GetCultureInfo("en-US"));
}

/// <summary>
/// Quests on the task list (plan 4.3): a custom quest's milestones due this week or late, and each habit still short of
/// this week's check-ins, with how many so far. Quests from Budget tick themselves off, so they aren't tasks.
/// </summary>
public sealed class QuestTaskSource(AppDbContext db, TimeProvider clock) : ITaskSource
{
    public async Task<IReadOnlyList<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct)
    {
        var today = await QuestsService.TodayAsync(db, householdId, clock, ct);
        var weekEnd = today.AddDays(6);
        var open = await db.Quests.AsNoTracking().Where(q => q.HouseholdId == householdId && q.DoneUtc == null).ToListAsync(ct);
        var ids = open.Select(q => q.Id).ToList();
        var steps = await db.Milestones.AsNoTracking()
            .Where(m => ids.Contains(m.QuestId) && m.Percent == null && m.DoneUtc == null && m.Due != null && m.Due <= weekEnd).ToListAsync(ct);
        var items = steps.Select(m => new TaskItem("quests", $"milestone:{m.Id:N}", m.Title, open.Single(q => q.Id == m.QuestId).Name, m.Due, "todo", null,
            $"#/quests/quest/{m.QuestId}", true)).ToList();
        var habitIds = open.Where(q => q.Kind == "habit").Select(q => q.Id).ToList();
        var week = QuestService.WeekStart(today);
        var counts = await db.QuestCheckIns.AsNoTracking().Where(c => habitIds.Contains(c.QuestId) && c.Day >= week)
            .GroupBy(c => c.QuestId).Select(g => new { g.Key, N = g.Count(), Today = g.Any(c => c.Day == today) }).ToListAsync(ct);
        foreach (var q in open.Where(q => q.Kind == "habit"))
        {
            var c = counts.SingleOrDefault(x => x.Key == q.Id);
            var n = c?.N ?? 0;
            var per = q.PerWeek ?? 1;
            if (n >= per || c?.Today == true) continue; // met, or already done today
            items.Add(new TaskItem("quests", $"habit:{q.Id:N}", q.Name, $"{n} of {per} this week", week.AddDays(6), "todo", new TaskProgress(n, per),
                $"#/quests/quest/{q.Id}", true, per - n));
        }
        return items;
    }
}

/// <summary>Quests on Days (plan 4.2): each milestone still to reach on its day, and each open quest's target day.</summary>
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
        items.AddRange(open.Where(q => q.TargetDate >= from && q.TargetDate <= to && q.Kind != "habit")
            .Select(q => new TimelineItem("quests", $"quest:{q.Id:N}", "quest", $"Target: {q.Name}", q.TargetDate!.Value.ToDateTime(TimeOnly.MinValue), null, true,
                q.Why, $"#/quests/quest/{q.Id}", "quests")));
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

        g.MapPost("", async (QuestRequest req, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Answer(await quests.AddAsync(ctx.User.HouseholdId(), ctx.User.UserId(), req, ct)));

        g.MapPost("/auto", async (AutoQuestRequest req, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Answer(await quests.AddAutoAsync(ctx.User.HouseholdId(), ctx.User.UserId(), req, ct)));

        g.MapPut("/{id:guid}", async (Guid id, QuestRequest req, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Answer(await quests.UpdateAsync(ctx.User.HouseholdId(), id, req, ct)));

        g.MapDelete("/{id:guid}", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            await quests.DeleteAsync(ctx.User.HouseholdId(), id, ct) ? Results.NoContent() : Results.NotFound());

        g.MapPost("/{id:guid}/finish", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Found(await quests.FinishAsync(ctx.User.HouseholdId(), id, true, ct)));
        g.MapPost("/{id:guid}/reopen", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Found(await quests.FinishAsync(ctx.User.HouseholdId(), id, false, ct)));

        g.MapPost("/{id:guid}/checkin", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Found(await quests.CheckInAsync(ctx.User.HouseholdId(), id, true, ct)));
        g.MapDelete("/{id:guid}/checkin", async (Guid id, HttpContext ctx, QuestService quests, CancellationToken ct) =>
            Found(await quests.CheckInAsync(ctx.User.HouseholdId(), id, false, ct)));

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
