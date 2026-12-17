using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Budget;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Payday;
using SmoothBudget.Api.Shared;
using SmoothBudget.Api.Transactions;

namespace SmoothBudget.Api.Life;

/// <summary>Steps done out of the total, for a task with a progress bar.</summary>
public sealed record TaskProgress(int Done, int Total);

/// <summary>
/// One thing waiting on you (Smooth Life plan 4.3, DECISIONS.md 332). "Done" lives with its source (a confirmed
/// transaction, a pay step the bank saw happen); the task list never keeps a copy of it.
/// </summary>
/// <param name="Source">The sub app it belongs to ("budget" today).</param>
/// <param name="Key">Stable within its source.</param>
/// <param name="Status">"todo", "done", or "snoozed" while the viewer has put it off (DECISIONS.md 385).</param>
/// <param name="Count">How many things it stands for (purchases to confirm, steps left), for the count bubble.</param>
/// <param name="CanTickByHand">False when the app ticks it off itself from the data.</param>
/// <param name="AssignedTo">A connection it's assigned to (pet care while you're away): theirs to do, shown so you can
/// follow it. Null: you.</param>
/// <param name="From">The connection who assigned it to you. Null: it's your own.</param>
/// <param name="SnoozedUntil">While snoozed: the day it comes back.</param>
public sealed record TaskItem(
    string Source, string Key, string Title, string? Detail, DateOnly? Due, string Status, TaskProgress? Progress, string Link,
    bool CanTickByHand, int Count = 0, string? AssignedTo = null, string? From = null, DateOnly? SnoozedUntil = null);

/// <summary>A sub app's tasks (plan 4.3).</summary>
public interface ITaskSource
{
    Task<IReadOnlyList<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct);
}

/// <summary>
/// Merges every source's tasks (GET /api/tasks): to-dos first, the soonest due first, then the rest. A task the viewer
/// snoozed shows as snoozed until its day (DECISIONS.md 385).
/// </summary>
public sealed class TaskListService(IEnumerable<ITaskSource> sources, AppDbContext db, TimeProvider clock)
{
    public async Task<List<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct)
    {
        var all = new List<TaskItem>();
        foreach (var s in sources) all.AddRange(await s.ItemsAsync(householdId, viewerUserId, ct));
        var today = await Quests.QuestsService.TodayAsync(db, householdId, clock, ct);
        var snoozed = await db.TaskSnoozes.AsNoTracking().Where(s => s.UserId == viewerUserId && s.Until > today)
            .ToDictionaryAsync(s => s.TaskKey, s => s.Until, ct);
        return all
            .Select(t => t.Status == "todo" && snoozed.TryGetValue($"{t.Source}:{t.Key}", out var until) ? t with { Status = "snoozed", SnoozedUntil = until } : t)
            .OrderBy(t => t.Status == "todo" ? 0 : t.Status == "snoozed" ? 1 : 2).ThenBy(t => t.Due ?? DateOnly.MaxValue).ToList();
    }
}

/// <summary>Transactions to confirm this budget month: the same count as the Tasks tab's Review transactions.</summary>
public sealed class ReviewTaskSource(AppDbContext db, BudgetMonthService months) : ITaskSource
{
    public async Task<IReadOnlyList<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct)
    {
        var w = await TransactionEndpoints.WindowAsync(householdId, months, ct);
        var n = await TransactionEndpoints.Inbox(db, householdId).CountAsync(t => t.Date >= w.MonthStart && t.Date <= w.MonthEnd, ct)
                + await TransactionEndpoints.Review(db, householdId).CountAsync(t => t.Date >= w.MonthStart && t.Date <= w.MonthEnd, ct);
        return
        [
            new TaskItem("budget", "review", "Review transactions",
                n > 0 ? $"{n} {(n == 1 ? "purchase" : "purchases")} to confirm" : "All caught up", null, n > 0 ? "todo" : "done", null,
                "#/tasks/transactions", false, n),
        ];
    }
}

/// <summary>
/// The pay side: the steps for the check you're on (with a progress bar), which open its pay period quest (DECISIONS.md
/// 420), and each schedule or pay stub to upload. Only for anyone with pay set up.
/// </summary>
public sealed class PayTaskSource(PaydayService payday, Quests.PayPeriodQuests payPeriods) : ITaskSource
{
    public async Task<IReadOnlyList<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct)
    {
        var p = await payday.GetAsync(householdId, ct);
        var items = new List<TaskItem>();
        var current = p.Checks.FirstOrDefault(c => c.IsCurrent && c.Plan is { Items.Count: > 0 });
        if (current?.Plan is { } plan)
        {
            var quest = await payPeriods.SyncAsync(householdId, p, ct);
            var next = p.Checks.FirstOrDefault(c => c.PayDate > current.PayDate);
            var total = plan.Items.Count;
            var open = plan.Items.Count(i => !i.Done && !i.Skipped);
            var day = current.PayDate.ToString("ddd MMM d", CultureInfo.InvariantCulture);
            items.Add(new TaskItem("budget", $"paytasks:{current.PayDate:yyyy-MM-dd}", Quests.PayPeriodQuests.Name(current.PayDate, next?.PayDate),
                open > 0 ? $"{open} to do for the check paid {day}" : $"All done for the check paid {day}", current.PayDate,
                open > 0 ? "todo" : "done", new TaskProgress(total - open, total), quest is { } id ? $"#/quests/quest/{id}" : "#/tasks/payday", false, open));
        }
        foreach (var u in p.UploadsDue ?? [])
            items.Add(new TaskItem("budget", $"upload:{u.Kind}:{u.Date:yyyy-MM-dd}", u.Kind == "schedule" ? $"Upload your {u.Label}" : $"Upload the {char.ToLowerInvariant(u.Label[0])}{u.Label[1..]}",
                u.Kind == "schedule" ? "Keeps the paycheck forecast right" : "So the forecast learns from what you were paid", u.Date, "todo", null, u.Kind == "schedule" ? "#/flights/schedule" : "#/income/settings", false, 1));
        return items;
    }
}

/// <summary>
/// Budget's notices that want a look (DECISIONS.md 337), so Home's Tasks has everything: a bank to reconnect, a person's
/// money that's late or short, and a month with no income figure. Leftover moves are already pay period tasks, and
/// transactions to confirm are Review's.
/// </summary>
public sealed class BudgetNoticeTaskSource(Home.HomeSummaryService home) : ITaskSource
{
    public async Task<IReadOnlyList<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct)
    {
        var s = await home.GetAsync(householdId, ct);
        var items = new List<TaskItem>();
        if (s.Sync.State is "stale" or "error")
            items.Add(new TaskItem("budget", "sync", s.Sync.State == "error" ? "Reconnect a bank" : "Bank data is out of date",
                s.Sync.Message ?? "Bank sync needs a look", null, "todo", null, "#/more/banks", false, 1));
        foreach (var c in (s.Contributions ?? []).Where(c => c.State == "late" || (c.State == "differentAmount" && c.ShortfallCents > 0)))
        {
            var what = $"{(c.FriendName is { } name ? $"{name}’s money" : "Money")} for {c.CategoryName}";
            items.Add(new TaskItem("budget", $"money:{c.ArrangementId}", c.State == "late" ? $"{what} hasn’t come" : $"{what} came up short",
                c.State == "late" ? $"{Money(c.ExpectedCents)} expected by {c.WindowEnd.ToString("MMM d", CultureInfo.InvariantCulture)}" : $"{Money(c.ReceivedCents)} of {Money(c.ExpectedCents)} came",
                c.WindowEnd, "todo", null, c.FriendId is { } f ? $"#/friends/{f}" : "#/friends", false));
        }
        if (s.IncomeUnknown)
            items.Add(new TaskItem("budget", "income", "Set this month’s income", "So Left to Spend can check the plan against your money", null, "todo", null, "#/budget/plan", false, 1));
        return items;
    }

    private static string Money(long cents) => (cents / 100m).ToString("C", CultureInfo.GetCultureInfo("en-US"));
}

/// <summary>
/// Things a linked person has shared with you that wait for your yes or no (DECISIONS.md 335): nothing they share shows
/// until you accept it.
/// </summary>
public sealed class ShareRequestTaskSource(AppDbContext db) : ITaskSource
{
    public async Task<IReadOnlyList<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct)
    {
        var requests = await SharingService.RequestsForAsync(db, householdId, ct);
        // A pet shared with you (DECISIONS.md 367): answered in Pets, named.
        var petIds = requests.Where(r => r.App == "pets").Select(r => Guid.TryParse(r.From.ItemId, out var id) ? id : Guid.Empty).ToList();
        var pets = await db.Pets.AsNoTracking().Where(p => petIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var items = requests.Where(r => r.App == "pets" && Guid.TryParse(r.From.ItemId, out var id) && pets.ContainsKey(id))
            .Select(r => new TaskItem("people", $"share:{r.From.ShareId}", $"{r.From.Name} wants to share {pets[Guid.Parse(r.From.ItemId!)]} with you",
                r.From.Level == "care" ? "Can care: you could log its care and cover it while they’re away" : "Can see: its care, log and growth",
                null, "todo", null, "#/pets", false, 1));
        return [.. items, .. Whole(requests.Where(r => r.From.ItemId is null))];
    }

    private static IEnumerable<TaskItem> Whole(IEnumerable<(SharedFrom From, string App)> requests) =>
        requests
        .Select(r => new TaskItem("people", $"share:{r.From.ShareId}", $"{r.From.Name} wants to share {SharingService.Find(r.App)?.Theirs ?? "something"}",
            "Accept to see them alongside yours, or decline", null, "todo", null, $"#/friends/{r.From.FriendId}", false, 1));
}
