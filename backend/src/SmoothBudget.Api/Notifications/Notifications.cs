using SmoothBudget.Api.Seeding;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Api.Notifications;

// Phone notifications (DECISIONS.md 151): standard Web Push, signed with this app's VAPID keys. The keys come only from
// environment variables; without them the feature is off and the More screen says so.

public class PushOptions
{
    private readonly string? _publicKey, _privateKey;

    /// <summary>Base64url. Pasting quirks are forgiven: spaces, quotes, padding, or the whole "VAPID_PUBLIC_KEY=..." line.</summary>
    public string? PublicKey { get => _publicKey; init => _publicKey = Clean(value); }
    public string? PrivateKey { get => _privateKey; init => _privateKey = Clean(value); }
    /// <summary>Who push services can contact about this sender: the app's own address, never a person's email.</summary>
    public string Subject { get; init; } = "https://smoothbudget.onrender.com";

    /// <summary>Why notifications are off, in words for the More screen; null when they're on.</summary>
    public string? Problem =>
        string.IsNullOrEmpty(PublicKey) || string.IsNullOrEmpty(PrivateKey) ? "Notifications aren't set up on the server yet."
        : Bytes(PublicKey) is not { Length: 65 } p || p[0] != 4 ? "The server's VAPID_PUBLIC_KEY isn't a valid key. Copy it again from .env into Render."
        : Bytes(PrivateKey) is not { Length: 32 } ? "The server's VAPID_PRIVATE_KEY isn't a valid key. Copy it again from .env into Render."
        : null;

    public bool IsConfigured => Problem is null;

    public static string? Clean(string? key)
    {
        if (key is null) return null;
        var k = key.Trim().Trim('"', '\'', '`').Trim();
        if (k.StartsWith("VAPID_", StringComparison.OrdinalIgnoreCase) && k.IndexOf('=') is var eq and > 0) k = k[(eq + 1)..].Trim().Trim('"', '\'').Trim();
        return new string(k.Where(ch => !char.IsWhiteSpace(ch)).ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static byte[]? Bytes(string base64Url)
    {
        var b64 = base64Url.Replace('-', '+').Replace('_', '/');
        b64 += new string('=', (4 - b64.Length % 4) % 4);
        try { return Convert.FromBase64String(b64); }
        catch (FormatException) { return null; }
    }
}

public record PushMessage(string Title, string Body, string Url, string Tag);

public interface IPushSender
{
    /// <returns>False when the push service says the device is gone (uninstalled, permission withdrawn).</returns>
    Task<bool> SendAsync(PushDevice device, PushMessage message, CancellationToken ct);
}

public class WebPushSender(HttpClient http, PushOptions options, ILogger<WebPushSender> log) : IPushSender
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<bool> SendAsync(PushDevice device, PushMessage message, CancellationToken ct)
    {
        var client = new WebPush.WebPushClient(http);
        var vapid = new WebPush.VapidDetails(options.Subject, options.PublicKey, options.PrivateKey);
        try
        {
            await client.SendNotificationAsync(new WebPush.PushSubscription(device.Endpoint, device.P256dh, device.Auth),
                JsonSerializer.Serialize(message, Json), vapid, ct);
            return true;
        }
        catch (WebPush.WebPushException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return false;
        }
        catch (WebPush.WebPushException ex)
        {
            log.LogWarning("A push service refused a notification: {Status}", (int)ex.StatusCode);
            return true;
        }
    }
}

/// <summary>One kind of notification, each with its own switch in More → Settings (DECISIONS.md 163).</summary>
/// <param name="App">The app it belongs to, for its group in Settings (DECISIONS.md 423).</param>
public record NotificationTypeDto(string Id, string Title, string Detail, bool On, string App = "budget");

/// <summary>An app's switch for all its notifications (DECISIONS.md 423).</summary>
public record NotificationAppDto(string Id, string Title, bool On);

/// <summary>
/// What's worth a buzz right now, each piece sent once: payday, bills due tomorrow, a category going over, Left to Spend
/// running low, low cash, bill price rises, a late partner contribution, a bank that needs you, a weekly review nudge,
/// pet care and to-dos due today, and an event about to start.
/// </summary>
public class NotificationService(
    AppDbContext db, TimeProvider clock, IPushSender sender, Home.HomeSummaryService home, Budget.BudgetSummaryService budget,
    Bills.RecurringService recurring, Payday.PaydayService payday, IServiceProvider services)
{
    /// <summary>
    /// Reminders on a schedule (payday, bills due tomorrow, the weekly review) wait for these daytime hours. Alerts about
    /// something that just happened come any time (DECISIONS.md 291).
    /// </summary>
    public const int FirstHour = 8, LastHour = 21;
    public static readonly string[] Scheduled = ["payday", "bills", "review", "csv", "pets", "todos"];
    /// <summary>The weekly review reminder: Sunday, from this hour.</summary>
    public const int ReviewHour = 17;
    /// <summary>An event's reminder comes at the first check this close to its start (checks are every half hour).</summary>
    public const int EventMinutes = 45;
    /// <summary>The van reminder comes this long before the van (L13), from the commute job, which runs every minute.</summary>
    public const int VanMinutes = 15;

    /// <summary>The apps, in Home's order, each with a switch for all its notifications.</summary>
    public static readonly (string Id, string Title)[] Apps =
        [("budget", "Budget"), ("pets", "Pets"), ("days", "Days"), ("flights", "Flights"), ("quests", "Quests")];

    public static readonly (string Id, string App, string Title, string Detail)[] Types =
    [
        ("payday", "budget", "Payday", "The day a paycheck lands, with about how much."),
        ("bills", "budget", "Bills due tomorrow", "The day before a bill or subscription is charged."),
        ("over", "budget", "Category maxed", "When a spending category's limit is all spent, or it goes over, once a month each."),
        ("low", "budget", "Left to Spend running low", "When under 15% of this month's spending money is left, and again if it drops below zero."),
        ("cash", "budget", "Safe to Spend", "When checking can't cover Left to Spend before your next check, so it's adjusted."),
        ("price", "budget", "Bill price went up", "When a bill or subscription charges more than it used to."),
        ("partner", "budget", "Friend contribution late", "When a fixed contribution from a friend hasn't arrived by the end of its usual days."),
        ("bank", "budget", "Bank needs you", "When a bank connection stops syncing and needs you to sign in again. Weekly until it's fixed."),
        ("csv", "budget", "Add a newer file", "When an account you add files to hasn't had a new one in two weeks. Weekly until you add one."),
        ("review", "budget", "Weekly review reminder", "Sunday evening, when purchases are waiting for you to confirm."),
        ("pets", "pets", "Care due today", "In the morning, the care that's due today or missed, once a day."),
        ("events", "days", "Event reminder", "About 30 minutes before an event with a time."),
        ("tail", "flights", "Tail changed", "When the plane for one of your next flights changes."),
        ("planelate", "flights", "Your plane is running late", "When the plane coming in for your next flight is due 15 minutes or more later than before."),
        ("ron", "flights", "RON prep", "At about top of descent on a day's last leg when the plane stays the night, with your checklist."),
        ("van", "flights", "Van time", "About 15 minutes before the hotel van you typed in on an overnight."),
        ("friendlanded", "flights", "Friend landed", "When a friend you follow lands, while they share their flights with you."),
        ("commute", "flights", "Commute", "The evening before a trip and about 30 minutes before you need to leave, with your train, and the next one if yours is late or cancelled."),
        ("todos", "quests", "Tasks due today", "In the morning, your tasks due today or late, once a day."),
    ];

    public static string AppOf(string type) => Types.FirstOrDefault(t => t.Id == type).App ?? "budget";

    /// <summary>Off by its own switch or its app's.</summary>
    public static bool IsOff(IReadOnlyCollection<string> off, string type) => off.Contains(type) || off.Contains("app:" + AppOf(type));

    /// <summary>
    /// Sends a push about something that just happened elsewhere (a tail change, a late plane: DECISIONS.md 412), any time
    /// of day, once per key, unless you turned its kind off. While you're on duty only Flights' come through (DECISIONS.md
    /// 423); the rest aren't logged, so they can come once you're released.
    /// </summary>
    public async Task<bool> SendEventAsync(Guid householdId, string type, string key, PushMessage message, CancellationToken ct)
    {
        var off = await db.Households.Where(h => h.Id == householdId).Select(h => h.NotificationsOff).SingleAsync(ct);
        if (IsOff(off, type) || await db.NotificationLogs.AnyAsync(l => l.HouseholdId == householdId && l.Key == key, ct)) return false;
        if (AppOf(type) != "flights" && await OnDutyAsync(householdId, ct)) return false;
        var devices = await db.PushDevices.Where(d => d.HouseholdId == householdId).ToListAsync(ct);
        if (devices.Count == 0) return false;
        foreach (var device in devices)
            if (!await sender.SendAsync(device, message, ct))
                db.PushDevices.Remove(device);
        db.NotificationLogs.Add(new NotificationLog { HouseholdId = householdId, Key = key, SentUtc = clock.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<List<NotificationTypeDto>> TypesAsync(Guid householdId, CancellationToken ct)
    {
        var off = await db.Households.Where(h => h.Id == householdId).Select(h => h.NotificationsOff).SingleAsync(ct);
        return Types.Select(t => new NotificationTypeDto(t.Id, t.Title, t.Detail, !off.Contains(t.Id), t.App)).ToList();
    }

    public async Task<List<NotificationAppDto>> AppsAsync(Guid householdId, CancellationToken ct)
    {
        var off = await db.Households.Where(h => h.Id == householdId).Select(h => h.NotificationsOff).SingleAsync(ct);
        return Apps.Select(a => new NotificationAppDto(a.Id, a.Title, !off.Contains("app:" + a.Id))).ToList();
    }

    /// <summary>An app's switch keeps its kinds' own switches as they were, for when it's turned back on.</summary>
    public async Task<bool> SetAppAsync(Guid householdId, string id, bool on, CancellationToken ct)
    {
        if (!Apps.Any(a => a.Id == id)) return false;
        var key = "app:" + id;
        var h = await db.Households.SingleAsync(x => x.Id == householdId, ct);
        h.NotificationsOff = on ? h.NotificationsOff.Where(x => x != key).ToList() : h.NotificationsOff.Append(key).Distinct().ToList();
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// On duty (DECISIONS.md 423): from report to release on a day of a trip you're flying, read in your own time zone with
    /// an hour's slack at each end, since a day away can start or end a zone or two from home. Hotel nights aren't duty.
    /// </summary>
    public async Task<bool> OnDutyAsync(Guid householdId, CancellationToken ct)
    {
        var tz = await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct);
        var now = TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, ScheduleCsvParser.FindZone(tz) ?? TimeZoneInfo.Utc);
        var today = DateOnly.FromDateTime(now);
        var months = await db.ScheduleMonths.AsNoTracking().Where(m => m.HouseholdId == householdId).ToListAsync(ct);
        foreach (var m in months)
        {
            var input = Payday.PaydayService.Input(m);
            foreach (var p in input.Schedule.Pairings.Where(p => input.DroppedKeys?.Contains(p.Key) != true))
                foreach (var d in p.Days.Where(d => d.Date >= today.AddDays(-1) && d.Date <= today))
                    if (InDuty(d, now)) return true;
        }
        return false;
    }

    public static bool InDuty(DutyDay d, DateTime now)
    {
        var start = d.Date.ToDateTime(d.Report);
        var end = d.DutyMinutes > 0 ? start.AddMinutes(d.DutyMinutes) : d.Date.ToDateTime(d.Release) is var r && r > start ? r : r.AddDays(1);
        return now >= start.AddHours(-1) && now <= end.AddHours(1);
    }

    public async Task<bool> SetTypeAsync(Guid householdId, string id, bool on, CancellationToken ct)
    {
        if (!Types.Any(t => t.Id == id)) return false;
        var h = await db.Households.SingleAsync(x => x.Id == householdId, ct);
        h.NotificationsOff = on ? h.NotificationsOff.Where(x => x != id).ToList() : h.NotificationsOff.Append(id).Distinct().ToList();
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<int> CheckAsync(Guid householdId, CancellationToken ct = default)
    {
        var devices = await db.PushDevices.Where(d => d.HouseholdId == householdId).ToListAsync(ct);
        if (devices.Count == 0) return 0;
        var household = await db.Households.AsNoTracking().SingleAsync(h => h.Id == householdId, ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(household.TimeZoneId);
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone);
        var night = local.Hour < FirstHour || local.Hour >= LastHour;
        // On duty only Flights' come through; the rest aren't logged, so what's still true comes after release.
        var duty = await OnDutyAsync(householdId, ct);

        var sent = (await db.NotificationLogs.Where(l => l.HouseholdId == householdId).Select(l => l.Key).ToListAsync(ct)).ToHashSet();
        var news = new List<(string Key, PushMessage Message)>();
        // A type you turned off isn't logged as sent either, so turning it back on picks up what's still true.
        foreach (var n in await WhatsNewAsync(household, local, ct))
            if (!sent.Contains(n.Key) && !IsOff(household.NotificationsOff, n.Type) && !(night && Scheduled.Contains(n.Type))
                && !(duty && AppOf(n.Type) != "flights"))
                news.Add((n.Key, n.Message));
        // Several maxed categories (or price rises) at once arrive as one notification.
        Merge(news, "over:", "Categories maxed", "#/budget", "over");
        Merge(news, "price:", "Bill prices went up", "#/budget", "price");

        foreach (var (key, message) in news)
        {
            foreach (var device in devices.ToList())
                if (!await sender.SendAsync(device, message, ct))
                {
                    db.PushDevices.Remove(device);
                    devices.Remove(device);
                }
            foreach (var k in key.Split('|'))
                db.NotificationLogs.Add(new NotificationLog { HouseholdId = householdId, Key = k, SentUtc = clock.GetUtcNow().UtcDateTime });
        }
        await db.SaveChangesAsync(ct);
        return news.Count;
    }

    private static void Merge(List<(string Key, PushMessage Message)> news, string prefix, string title, string url, string tag)
    {
        var same = news.Where(n => n.Key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (same.Count < 2) return;
        news.RemoveAll(same.Contains);
        news.Add((string.Join("|", same.Select(o => o.Key)), new PushMessage(title, string.Join(" ", same.Select(o => o.Message.Body)), url, tag)));
    }

    private async Task<List<(string Type, string Key, PushMessage Message)>> WhatsNewAsync(Household household, DateTimeOffset local, CancellationToken ct)
    {
        var householdId = household.Id;
        var h = await home.GetAsync(householdId, ct);
        var today = h.Today;
        var list = new List<(string, string, PushMessage)>();

        var check = (await payday.GetAsync(householdId, ct)).Checks.FirstOrDefault(c => c.PayDate == today);
        if (check is not null)
            list.Add(("payday", $"payday:{today:yyyy-MM-dd}", new PushMessage("Payday",
                $"About {PayEngine.Dollars(check.NetCents)} lands today. Your plan says where it goes.", "#/tasks/payday", "payday")));

        var tomorrow = today.AddDays(1);
        var due = (await recurring.UpcomingAsync(householdId, 20, ct)).Where(b => b.Date == tomorrow).ToList();
        if (due.Count > 0)
            list.Add(("bills", $"bills:{tomorrow:yyyy-MM-dd}", new PushMessage(due.Count == 1 ? "Bill due tomorrow" : "Bills due tomorrow",
                string.Join(", ", due.Select(b => $"{b.Name} {PayEngine.Dollars(b.AmountCents)}")), "#/budget", "bills")));

        var b = await budget.GetAsync(householdId, ct);
        // Maxed (DECISIONS.md 280): the limit is all spent, or more. Once a month each, so going over after it's maxed
        // doesn't buzz again.
        foreach (var line in b.Groups.Where(g => g.CountsTowardLeftToSpend).SelectMany(g => g.Categories)
                     .Where(c => c.LimitCents > 0 && c.SpentCents > 0 && c.RemainingCents <= 0))
            list.Add(("over", $"over:{b.BudgetMonth.Start:yyyy-MM-dd}:{line.Id}", new PushMessage("Category maxed",
                line.RemainingCents < 0
                    ? $"{line.Name} is maxed, {PayEngine.Dollars(-line.RemainingCents)} over this month."
                    : $"{line.Name} is maxed: its {PayEngine.Dollars(line.LimitCents)} is all spent this month.", "#/budget", "over")));

        // Left to Spend: once when it runs low, and once more if it goes below zero, each budget month.
        var month = $"{h.BudgetMonth.Start:yyyy-MM-dd}";
        if (h.Status == "overspent")
            list.Add(("low", $"overspent:{month}", new PushMessage("Overspent",
                $"Left to Spend is {PayEngine.Dollars(-h.LeftToSpendCents)} below zero with {Days(h.DaysRemaining)} left. What's spent beyond it comes out of next month.", "#/home", "low")));
        else if (h.Status == "low")
            list.Add(("low", $"low:{month}", new PushMessage("Left to Spend is running low",
                $"{PayEngine.Dollars(h.LeftToSpendCents)} left with {Days(h.DaysRemaining)} to go: about {PayEngine.Dollars(h.SafeToSpendPerDayCents)} a day.", "#/home", "low")));

        // Safe to Spend: checking can't cover Left to Spend until payday (DECISIONS.md 275, 276). Once per payday.
        if (h.SafeToSpend is { } bp)
            list.Add(("cash", $"cash:{bp.PayDate:yyyy-MM-dd}", new PushMessage("Safe to Spend",
                bp.SafeCents < 0
                    ? $"Checking is {PayEngine.Dollars(-bp.SafeCents)} short of what goes out before {bp.Until}."
                    : $"Checking can cover {PayEngine.Dollars(bp.SafeCents)} until {bp.Until}, less than Left to Spend.", "#/home", "cash")));

        // A price rise you haven't said "Got it" to, once per new price.
        foreach (var i in (await recurring.SummaryAsync(householdId, ct)).Items.Where(i => i.Status == "priceUp"))
            list.Add(("price", $"price:{i.Key}:{i.AmountCents}", new PushMessage("Bill price went up",
                $"{i.Name} went up{(i.PreviousAmountCents is { } was ? $" from {PayEngine.Dollars(was)}" : "")} to {PayEngine.Dollars(i.AmountCents)}.", "#/budget", "price")));

        // Each friend's own, opening their page (DECISIONS.md 211).
        // Once each time it's due and doesn't come: the window, then each day you said it was coming by (DECISIONS.md 458).
        var late = services.GetRequiredService<Transactions.LateContributionService>();
        foreach (var c in await late.OpenAsync(householdId, ct))
            list.Add(("partner", $"partnerlate:{c.MonthStart:yyyy-MM-dd}:{c.ArrangementId}:{c.DueBy:yyyy-MM-dd}", new PushMessage("Is it still coming?",
                $"{c.FriendName}'s {PayEngine.Dollars(c.MissingCents)} toward {c.CategoryName} hasn't arrived. Left to Spend counts without it until you say it's still coming.",
                $"#/money/{c.ArrangementId}/{c.MonthStart:yyyy-MM-dd}", "partner")));

        // A bank that stopped syncing: weekly until it's fixed (the week is part of the key).
        var week = System.Globalization.ISOWeek.GetYear(today.ToDateTime(TimeOnly.MinValue)) * 100 + System.Globalization.ISOWeek.GetWeekOfYear(today.ToDateTime(TimeOnly.MinValue));
        foreach (var item in await db.PlaidItems.AsNoTracking()
                     .Where(i => i.HouseholdId == householdId && (i.Status == PlaidItemStatus.LoginRequired || i.Status == PlaidItemStatus.Error)).ToListAsync(ct))
            list.Add(("bank", $"bank:{item.Id}:{week}", new PushMessage($"{item.InstitutionName ?? "Your bank"} needs you",
                item.Status == PlaidItemStatus.LoginRequired
                    ? $"{item.InstitutionName ?? "Your bank"} wants you to sign in again before it can keep syncing. Tap Reconnect in More."
                    : $"Syncing {item.InstitutionName ?? "your bank"} stopped working. Open More to reconnect it.", "#/more", "bank")));

        // An account kept up to date from files (DECISIONS.md 350): weekly once its newest file is two weeks old.
        foreach (var (account, last) in await Accounts.AccountManagement.StaleFilesAsync(db, householdId, clock.GetUtcNow().UtcDateTime, ct))
            list.Add(("csv", $"csv:{account.Id}:{week}", new PushMessage($"Update {Accounts.AccountNames.Label(account)}",
                $"Its last file was added {last:MMM d}. Add a newer one so its balance and purchases stay current.", $"#/more/accounts/{account.Id}", "csv")));

        var waiting = h.ReviewCount + h.UncategorizedCount;
        if (local.DayOfWeek == DayOfWeek.Sunday && local.Hour >= ReviewHour && waiting > 0)
            list.Add(("review", $"review:{today:yyyy-MM-dd}", new PushMessage("A few minutes of review",
                $"{waiting} {(waiting == 1 ? "purchase is" : "purchases are")} waiting for you to confirm this month.", "#/tasks/transactions", "review")));

        // Pets and Quests (DECISIONS.md 423): what's on your task list for today or late, as one push a day each. The
        // task list is asked for lazily: it reaches services that send pushes through this one.
        if (await db.Users.Where(u => u.HouseholdId == householdId).OrderBy(u => u.Id).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct) is { } viewer)
        {
            var tasks = (await services.GetRequiredService<Life.TaskListService>().ItemsAsync(householdId, viewer, ct))
                .Where(t => t.Status == "todo" && t.AssignedTo is null && t.Due is { } d && d <= today).ToList();
            var care = tasks.Where(t => t.Source == "pets").ToList();
            if (care.Count > 0)
                list.Add(("pets", $"pets:{today:yyyy-MM-dd}", new PushMessage(care.Count == 1 ? "Pet care today" : $"{care.Count} pet care tasks today",
                    Listed(care.Select(t => t.Title)), "#/pets", "pets")));
            var todos = tasks.Where(t => t.Source == "quests" && (t.Key.StartsWith("todo:", StringComparison.Ordinal) || t.Key.StartsWith("task:", StringComparison.Ordinal))).ToList();
            if (todos.Count > 0)
                list.Add(("todos", $"todos:{today:yyyy-MM-dd}", new PushMessage(todos.Count == 1 ? "A task for today" : $"{todos.Count} tasks for today",
                    Listed(todos.Select(t => t.Title)), "#/quests", "todos")));
        }

        // Days: each of your events with a time, at the first check within EventMinutes of its start.
        var now = local.DateTime;
        foreach (var e in await db.CalendarEvents.AsNoTracking().Where(e => e.HouseholdId == householdId && !e.AllDay).ToListAsync(ct))
            foreach (var (start, _) in SmoothBudget.Api.Days.DaysService.Occurrences(e, today, today.AddDays(1)))
                if (start > now && start <= now.AddMinutes(EventMinutes))
                    list.Add(("events", $"event:{e.Id:N}:{start:yyyyMMddHHmm}", new PushMessage(e.Title,
                        $"At {start:HH:mm}{(e.Place is { Length: > 0 } place ? $", {place}" : "")}.", $"#/days/event/{e.Id}", $"event-{e.Id:N}")));

        return list;
    }

    /// <summary>Up to three names, then how many more.</summary>
    private static string Listed(IEnumerable<string> titles)
    {
        var all = titles.ToList();
        return all.Count <= 3 ? string.Join(", ", all) + "." : $"{string.Join(", ", all.Take(3))} and {all.Count - 3} more.";
    }

    private static string Days(int n) => n == 1 ? "1 day" : $"{n} days";

    public async Task SendTestAsync(Guid householdId, CancellationToken ct)
    {
        foreach (var device in await db.PushDevices.Where(d => d.HouseholdId == householdId).ToListAsync(ct))
            if (!await sender.SendAsync(device, new PushMessage("Smooth Life", "Notifications are on. Choose which kinds you get in More → Notifications.", "#/", "test"), ct))
                db.PushDevices.Remove(device);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Checks every household with a device every half hour.</summary>
public class NotificationBackground(IServiceScopeFactory scopes, PushOptions options, ILogger<NotificationBackground> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.IsConfigured)
        {
            log.LogInformation("Notifications are off: set VAPID_PUBLIC_KEY and VAPID_PRIVATE_KEY to turn them on.");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            List<Guid> households;
            using (var scope = scopes.CreateScope())
                households = await scope.ServiceProvider.GetRequiredService<AppDbContext>().PushDevices
                    .Select(d => d.HouseholdId).Distinct().ToListAsync(stoppingToken);
            foreach (var id in households)
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<NotificationService>().CheckAsync(id, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogError("Notification check for a household failed: {Error}", ex.GetType().Name);
                }
            }
        }
    }
}

public record PushKeys(string P256dh, string Auth);
public record PushSubscribeRequest(string Endpoint, PushKeys Keys);
public record PushUnsubscribeRequest(string Endpoint);
public record PushStatusDto(bool Enabled, string? PublicKey, string? Problem = null);
public record NotificationTypeRequest(bool On);

public static class NotificationEndpoints
{
    // Only the browsers' own push services: the server posts to this address, so it must never be somewhere else.
    private static readonly string[] PushHosts = ["fcm.googleapis.com", "push.services.mozilla.com", "push.apple.com", "notify.windows.com"];

    public static bool IsPushServiceUrl(string endpoint) =>
        endpoint.Length <= 1000 && Uri.TryCreate(endpoint, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort
        && PushHosts.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    public static void MapNotificationEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/push").RequireAuthorization().NotInDemo(); // no notifications from a demo copy (DECISIONS.md 213)
        g.MapGet("", (PushOptions o) => new PushStatusDto(o.IsConfigured, o.IsConfigured ? o.PublicKey : null, o.Problem));

        g.MapPost("/subscribe", async (PushSubscribeRequest req, HttpContext ctx, AppDbContext db, PushOptions o, TimeProvider clock, CancellationToken ct) =>
        {
            if (!o.IsConfigured) return Results.Problem(o.Problem, statusCode: 409);
            if (!IsPushServiceUrl(req.Endpoint ?? "") || req.Keys is null || string.IsNullOrWhiteSpace(req.Keys.P256dh) || req.Keys.P256dh.Length > 200
                || string.IsNullOrWhiteSpace(req.Keys.Auth) || req.Keys.Auth.Length > 100)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["endpoint"] = ["That isn't a browser push address."] });
            var householdId = ctx.User.HouseholdId();
            var device = await db.PushDevices.SingleOrDefaultAsync(d => d.Endpoint == req.Endpoint, ct);
            if (device is null)
                db.PushDevices.Add(device = new PushDevice
                {
                    HouseholdId = householdId, Endpoint = req.Endpoint!, P256dh = req.Keys.P256dh, Auth = req.Keys.Auth,
                    CreatedUtc = clock.GetUtcNow().UtcDateTime,
                });
            else
                (device.HouseholdId, device.P256dh, device.Auth) = (householdId, req.Keys.P256dh, req.Keys.Auth);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/unsubscribe", async (PushUnsubscribeRequest req, HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            var householdId = ctx.User.HouseholdId();
            await db.PushDevices.Where(d => d.HouseholdId == householdId && d.Endpoint == req.Endpoint).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        // Each kind of notification has its own switch, for the whole household (DECISIONS.md 163).
        g.MapGet("/types", async (HttpContext ctx, NotificationService svc, CancellationToken ct) => await svc.TypesAsync(ctx.User.HouseholdId(), ct));
        g.MapPut("/types/{id}", async (string id, NotificationTypeRequest req, HttpContext ctx, NotificationService svc, CancellationToken ct) =>
            await svc.SetTypeAsync(ctx.User.HouseholdId(), id, req.On, ct) ? Results.NoContent() : Results.NotFound());
        // And one switch per app over its kinds (DECISIONS.md 423).
        g.MapGet("/apps", async (HttpContext ctx, NotificationService svc, CancellationToken ct) => await svc.AppsAsync(ctx.User.HouseholdId(), ct));
        g.MapPut("/apps/{id}", async (string id, NotificationTypeRequest req, HttpContext ctx, NotificationService svc, CancellationToken ct) =>
            await svc.SetAppAsync(ctx.User.HouseholdId(), id, req.On, ct) ? Results.NoContent() : Results.NotFound());

        g.MapPost("/test", async (HttpContext ctx, NotificationService svc, PushOptions o, CancellationToken ct) =>
        {
            if (!o.IsConfigured) return Results.Problem(o.Problem, statusCode: 409);
            await svc.SendTestAsync(ctx.User.HouseholdId(), ct);
            return Results.NoContent();
        });
    }
}
