using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Life;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Quests;

/// <summary>A task as its page shows it. <see cref="Done"/> is only ever true for a one-off.</summary>
/// <param name="QuestId">The quest it's part of; null for a to-do on its own.</param>
/// <param name="QuestName">That quest's name, for its page.</param>
/// <param name="Auto">A pay period quest's step that ticks itself off from your accounts: not ticked by hand.</param>
public sealed record TodoDto(Guid Id, string Title, string? Notes, DateOnly? Due, string Repeat, bool Done,
    Guid? QuestId = null, Guid? MilestoneId = null, bool Auto = false, string? QuestName = null);

/// <summary>A new or changed task. A new one can go in a quest you made, under one of its milestones; a change can move it between them.</summary>
public sealed record TodoRequest(string? Title, string? Notes, DateOnly? Due, string? Repeat, Guid? QuestId = null, Guid? MilestoneId = null);

/// <summary>Put a task off until a day (<see cref="Key"/> is "source:key"), or bring it back with no day.</summary>
public sealed record SnoozeRequest(string? Key, DateOnly? Until);

/// <summary>
/// Smooth Quests' to-dos (Smooth Life plan 4.3 and 5.3, DECISIONS.md 384) and everyone's snoozes (DECISIONS.md 385).
/// Everything else on Current Tasks comes from the other apps, worked out fresh each time.
/// </summary>
public sealed class QuestsService(AppDbContext db, TimeProvider clock)
{
    /// <summary>The repeats a to-do can have.</summary>
    public static readonly IReadOnlyList<string> Repeats = ["none", "daily", "weekly", "biweekly", "monthly", "yearly"];

    /// <summary>How long a done one-off stays on the list (under Done), so it can be undone.</summary>
    public const int DoneDays = 7;

    /// <summary>The furthest ahead a task can be snoozed.</summary>
    public const int MaxSnoozeDays = 90;

    public static async Task<DateOnly> TodayAsync(AppDbContext db, Guid householdId, TimeProvider clock, CancellationToken ct) =>
        HomeSummaryService.TodayIn(await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct), clock);

    /// <summary>The most tasks one quest can have.</summary>
    public const int MaxQuestTasks = 100;

    public async Task<TodoDto?> GetAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var t = await db.UserTasks.AsNoTracking().SingleOrDefaultAsync(t => t.HouseholdId == householdId && t.Id == id, ct);
        if (t is null) return null;
        var quest = t.QuestId is { } q ? await db.Quests.AsNoTracking().Where(x => x.Id == q).Select(x => new { x.Name, x.Kind }).SingleOrDefaultAsync(ct) : null;
        return Dto(t, auto: t.AutoKey is not null) with { QuestName = quest?.Name };
    }

    public async Task<(TodoDto? Todo, string? Problem)> AddAsync(Guid householdId, Guid userId, TodoRequest req, CancellationToken ct)
    {
        var t = new UserTask { Id = Guid.NewGuid(), HouseholdId = householdId, CreatedByUserId = userId, Title = "", CreatedUtc = clock.GetUtcNow().UtcDateTime };
        if (Apply(t, req) is { } problem) return (null, problem);
        if (req.QuestId is { } questId)
        {
            var q = await db.Quests.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == questId && x.Kind == "manual", ct);
            if (q is null) return (null, "That quest isn’t there anymore.");
            if (await db.UserTasks.CountAsync(x => x.QuestId == questId, ct) >= MaxQuestTasks) return (null, $"Keep a quest to {MaxQuestTasks} tasks.");
            if (await MilestoneProblemAsync(questId, req.MilestoneId, ct) is { } p) return (null, p);
            t.QuestId = questId;
            t.MilestoneId = req.MilestoneId;
            t.Order = (await db.UserTasks.Where(x => x.QuestId == questId).MaxAsync(x => (int?)x.Order, ct) ?? -1) + 1;
            await QuestService.ReopenAsync(db, q, ct); // a new task means it isn't finished
        }
        db.UserTasks.Add(t);
        await db.SaveChangesAsync(ct);
        return (Dto(t), null);
    }

    /// <summary>Null problem and null to-do: not found.</summary>
    public async Task<(TodoDto? Todo, string? Problem)> UpdateAsync(Guid householdId, Guid id, TodoRequest req, CancellationToken ct)
    {
        var t = await db.UserTasks.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (t is null) return (null, null);
        if (t.AutoKey is not null) return (null, "This step follows your payday plan.");
        if (Apply(t, req) is { } problem) return (null, problem);
        if (t.QuestId is { } questId && req.MilestoneId != t.MilestoneId)
        {
            if (await MilestoneProblemAsync(questId, req.MilestoneId, ct) is { } p) return (null, p);
            t.MilestoneId = req.MilestoneId;
        }
        await db.SaveChangesAsync(ct);
        return (Dto(t), null);
    }

    private async Task<string?> MilestoneProblemAsync(Guid questId, Guid? milestoneId, CancellationToken ct) =>
        milestoneId is { } m && !await db.Milestones.AnyAsync(x => x.Id == m && x.QuestId == questId && x.Percent == null, ct)
            ? "That milestone isn’t in this quest." : null;

    public async Task<bool> DeleteAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var gone = await db.UserTasks.Where(x => x.HouseholdId == householdId && x.Id == id).ExecuteDeleteAsync(ct) > 0;
        if (gone) await db.TaskSnoozes.Where(s => s.HouseholdId == householdId && (s.TaskKey == SnoozeKey(id) || s.TaskKey == $"quests:task:{id:N}")).ExecuteDeleteAsync(ct);
        return gone;
    }

    /// <summary>
    /// Ticks it off. A one-off is done; a repeating one moves to its next day after the later of its due day and today
    /// (ticked early, the next one is still the one after; ticked late, it doesn't come back for days already gone).
    /// </summary>
    public async Task<TodoDto?> DoneAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var t = await db.UserTasks.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (t is null) return null;
        if (await FollowsPlanAsync(t, ct)) return Dto(t, auto: true);
        var wasDone = t.Repeat == "none" && t.DoneUtc is not null;
        t.DoneUtc = clock.GetUtcNow().UtcDateTime;
        // Points for it (DECISIONS.md 389): a repeating one earns them for each day it was due.
        if (!wasDone) await Xp.AwardAsync(db, householdId, XpKey(t), Xp.Todo, $"To-do: {t.Title}", t.DoneUtc.Value, ct);
        if (Rule(t) is { } rule && t.Due is { } due)
        {
            var today = await TodayAsync(db, householdId, clock, ct);
            t.PreviousDue = due;
            t.Due = Repeat.FixedOnOrAfter(rule, (due > today ? due : today).AddDays(1));
        }
        // Done is done: a snooze on it has nothing left to hold.
        await db.TaskSnoozes.Where(s => s.HouseholdId == householdId && (s.TaskKey == SnoozeKey(id) || s.TaskKey == $"quests:task:{id:N}")).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        return Dto(t);
    }

    /// <summary>Takes the last tick back: a one-off is to do again; a repeating one goes back to the day it was due.</summary>
    public async Task<TodoDto?> UndoAsync(Guid householdId, Guid id, CancellationToken ct)
    {
        var t = await db.UserTasks.SingleOrDefaultAsync(x => x.HouseholdId == householdId && x.Id == id, ct);
        if (t is null) return null;
        if (await FollowsPlanAsync(t, ct)) return Dto(t, auto: true);
        // Taking a task back opens its quest again.
        if (t.Repeat == "none" && t.DoneUtc is not null && t.QuestId is { } questId && await db.Quests.SingleOrDefaultAsync(q => q.Id == questId, ct) is { Kind: "manual" } quest)
            await QuestService.ReopenAsync(db, quest, ct);
        if (t.Repeat != "none" && t.PreviousDue is { } before)
        {
            t.Due = before;
            await Xp.TakeAsync(db, householdId, XpKey(t), ct);
        }
        else if (t.Repeat == "none" && t.DoneUtc is not null) await Xp.TakeAsync(db, householdId, XpKey(t), ct);
        t.PreviousDue = null;
        t.DoneUtc = null;
        await db.SaveChangesAsync(ct);
        return Dto(t);
    }

    /// <summary>Puts a task off until a day, or with no day brings it back. The problem to show, or null.</summary>
    public async Task<string?> SnoozeAsync(Guid householdId, Guid userId, SnoozeRequest req, CancellationToken ct)
    {
        var key = req.Key?.Trim() ?? "";
        if (key.Length is 0 or > 200 || !key.Contains(':')) return "That task can’t be snoozed.";
        var today = await TodayAsync(db, householdId, clock, ct);
        // Snoozes that have run out go as anyone snoozes again.
        await db.TaskSnoozes.Where(s => s.UserId == userId && (s.Until <= today || s.TaskKey == key)).ExecuteDeleteAsync(ct);
        if (req.Until is not { } until) return null;
        if (until <= today) return "Pick a day after today.";
        if (until.DayNumber - today.DayNumber > MaxSnoozeDays) return $"Snooze up to {MaxSnoozeDays} days.";
        db.TaskSnoozes.Add(new TaskSnooze { Id = Guid.NewGuid(), HouseholdId = householdId, UserId = userId, TaskKey = key, Until = until, CreatedUtc = clock.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>
    /// A step of the pay period quest you're on ticks itself off from the payday plan; one from an earlier check is
    /// ticked by hand (DECISIONS.md 420).
    /// </summary>
    private async Task<bool> FollowsPlanAsync(UserTask t, CancellationToken ct)
    {
        if (t.AutoKey is null || t.QuestId is not { } questId) return false;
        var pay = await db.Quests.Where(q => q.Id == questId).Select(q => new { q.HouseholdId, q.PayDate }).SingleAsync(ct);
        var newest = await db.Quests.Where(q => q.HouseholdId == pay.HouseholdId && q.Kind == "payperiod").MaxAsync(q => q.PayDate, ct);
        return pay.PayDate == newest;
    }

    /// <summary>The key of a to-do's points: a repeating one's names the day it was due.</summary>
    private static string XpKey(UserTask t) => t.Repeat == "none" || t.Due is null ? $"todo:{t.Id:N}" : $"todo:{t.Id:N}:{t.Due:yyyy-MM-dd}";

    /// <summary>A to-do's key on the task list, as a snooze has it. A quest's task is "quests:task:…".</summary>
    public static string SnoozeKey(Guid id) => $"quests:todo:{id:N}";

    public static TodoDto Dto(UserTask t, bool auto = false) =>
        new(t.Id, t.Title, t.Notes, t.Due, t.Repeat, t.Repeat == "none" && t.DoneUtc is not null, t.QuestId, t.MilestoneId, auto);

    /// <summary>Checks the request and copies it onto the to-do; the problem to show, or null.</summary>
    private static string? Apply(UserTask t, TodoRequest req)
    {
        var title = req.Title?.Trim() ?? "";
        if (title.Length == 0) return "Give it a name.";
        if (title.Length > 80) return "Keep the name to 80 characters.";
        var notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim();
        if (notes?.Length > 500) return "Keep the notes to 500 characters.";
        var repeat = req.Repeat ?? "none";
        if (!Repeats.Contains(repeat)) return "Pick how it repeats.";
        if (repeat != "none" && req.Due is null) return "Pick the day it’s first due, so it can repeat from there.";

        // A new day or a new repeat starts the count again from that day.
        if (req.Due != t.Due || repeat != t.Repeat)
        {
            t.RepeatFrom = repeat == "none" ? null : req.Due;
            t.PreviousDue = null;
            if (repeat != "none") t.DoneUtc = null;
        }
        t.Title = title;
        t.Notes = notes;
        t.Due = req.Due;
        t.Repeat = repeat;
        return null;
    }

    /// <summary>The rule its repeats follow, from the first day it was due. Null: it doesn't repeat.</summary>
    public static RecurrenceRule? Rule(UserTask t) => t.RepeatFrom is not { } first ? null : t.Repeat switch
    {
        "daily" => RecurrenceRule.EveryDays(1, first),
        "weekly" => RecurrenceRule.EveryDays(7, first),
        "biweekly" => RecurrenceRule.EveryDays(14, first),
        "monthly" => RecurrenceRule.Monthly(first.Day),
        "yearly" => RecurrenceRule.Yearly(first.Month, first.Day),
        _ => null,
    };

    /// <summary>"Every week", for a row's detail.</summary>
    public static string? RepeatText(string repeat) => repeat switch
    {
        "daily" => "Every day",
        "weekly" => "Every week",
        "biweekly" => "Every 2 weeks",
        "monthly" => "Every month",
        "yearly" => "Every year",
        _ => null,
    };
}

/// <summary>
/// Your to-dos on the task list (plan 4.3): every one on its own still to do, and the one-offs done in the last week (as
/// done, so Quests can show them and take one back); and a quest's tasks still to do that are due this week or late
/// (DECISIONS.md 420). They tick off by hand. A pay period quest's steps are the pay task's.
/// </summary>
public sealed class UserTaskSource(AppDbContext db, TimeProvider clock) : ITaskSource
{
    public async Task<IReadOnlyList<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct)
    {
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-QuestsService.DoneDays);
        var weekEnd = (await QuestsService.TodayAsync(db, householdId, clock, ct)).AddDays(6);
        var todos = await db.UserTasks.AsNoTracking()
            .Where(t => t.HouseholdId == householdId && t.AutoKey == null && (t.QuestId == null
                ? t.Repeat != "none" || t.DoneUtc == null || t.DoneUtc >= since
                : (t.Repeat != "none" || t.DoneUtc == null) && t.Due != null && t.Due <= weekEnd))
            .OrderBy(t => t.CreatedUtc).ToListAsync(ct);
        var questIds = todos.Select(t => t.QuestId).OfType<Guid>().Distinct().ToList();
        var quests = await db.Quests.AsNoTracking().Where(q => questIds.Contains(q.Id)).ToDictionaryAsync(q => q.Id, q => q.Name, ct);
        return todos.Select(t =>
        {
            var done = t.Repeat == "none" && t.DoneUtc is not null;
            var detail = string.Join(" · ", new[] { t.QuestId is { } q ? quests.GetValueOrDefault(q) : null, QuestsService.RepeatText(t.Repeat), t.Notes?.Split('\n')[0] }.OfType<string>());
            return new TaskItem("quests", t.QuestId is null ? $"todo:{t.Id:N}" : $"task:{t.Id:N}", t.Title, detail.Length > 0 ? detail : null, t.Due, done ? "done" : "todo", null,
                $"#/quests/todo/{t.Id}", true);
        }).ToList();
    }
}

/// <summary>Your dated to-dos on Days (plan 4.3): each one still to do on its day, and a repeating one's coming repeats.</summary>
public sealed class UserTaskTimelineSource(AppDbContext db) : ITimelineSource
{
    /// <summary>How many repeats are shown at most for one range.</summary>
    private const int MaxOccurrences = 100;

    public async Task<IReadOnlyList<TimelineItem>> ItemsAsync(Guid householdId, Guid viewerUserId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var todos = await db.UserTasks.AsNoTracking()
            .Where(t => t.HouseholdId == householdId && t.Due != null && t.Due <= to && (t.Repeat != "none" || t.DoneUtc == null)).ToListAsync(ct);
        var items = new List<TimelineItem>();
        foreach (var t in todos)
        {
            var due = t.Due!.Value;
            var rule = QuestsService.Rule(t);
            var day = rule is null || due >= from ? due : Repeat.FixedOnOrAfter(rule, from);
            for (var n = 0; n < MaxOccurrences && day <= to; n++)
            {
                if (day >= from)
                    items.Add(new TimelineItem("quests", $"todo:{t.Id:N}:{day:yyyy-MM-dd}", "todo", t.Title, day.ToDateTime(TimeOnly.MinValue), null, true,
                        QuestsService.RepeatText(t.Repeat), $"#/quests/todo/{t.Id}", "quests"));
                if (rule is null) break;
                day = Repeat.FixedOnOrAfter(rule, day.AddDays(1));
            }
        }
        return items;
    }
}

public static class QuestsEndpoints
{
    public static void MapQuestsEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/quests").RequireAuthorization();

        g.MapGet("/todos/{id:guid}", async (Guid id, HttpContext ctx, QuestsService quests, CancellationToken ct) =>
            await quests.GetAsync(ctx.User.HouseholdId(), id, ct) is { } t ? Results.Ok(t) : Results.NotFound());

        g.MapPost("/todos", async (TodoRequest req, HttpContext ctx, QuestsService quests, CancellationToken ct) =>
            Answer(await quests.AddAsync(ctx.User.HouseholdId(), ctx.User.UserId(), req, ct)));

        g.MapPut("/todos/{id:guid}", async (Guid id, TodoRequest req, HttpContext ctx, QuestsService quests, CancellationToken ct) =>
            Answer(await quests.UpdateAsync(ctx.User.HouseholdId(), id, req, ct)));

        g.MapDelete("/todos/{id:guid}", async (Guid id, HttpContext ctx, QuestsService quests, CancellationToken ct) =>
            await quests.DeleteAsync(ctx.User.HouseholdId(), id, ct) ? Results.NoContent() : Results.NotFound());

        g.MapPost("/todos/{id:guid}/done", async (Guid id, HttpContext ctx, QuestsService quests, CancellationToken ct) =>
            await quests.DoneAsync(ctx.User.HouseholdId(), id, ct) is { } t ? Results.Ok(t) : Results.NotFound());

        g.MapPost("/todos/{id:guid}/undo", async (Guid id, HttpContext ctx, QuestsService quests, CancellationToken ct) =>
            await quests.UndoAsync(ctx.User.HouseholdId(), id, ct) is { } t ? Results.Ok(t) : Results.NotFound());

        // Any task on the list, from any app (DECISIONS.md 385): put off until a day, or back with no day.
        g.MapPost("/snooze", async (SnoozeRequest req, HttpContext ctx, QuestsService quests, CancellationToken ct) =>
            await quests.SnoozeAsync(ctx.User.HouseholdId(), ctx.User.UserId(), req, ct) is { } problem
                ? Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest)
                : Results.NoContent());
    }

    private static IResult Answer((TodoDto? Todo, string? Problem) r) =>
        r.Problem is not null ? Results.Problem(r.Problem, statusCode: StatusCodes.Status400BadRequest)
        : r.Todo is not null ? Results.Ok(r.Todo)
        : Results.NotFound();
}
