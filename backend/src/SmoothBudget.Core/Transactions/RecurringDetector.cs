using SmoothBudget.Core.Budgeting;

namespace SmoothBudget.Core.Transactions;

/// <summary>A purchase as recurring detection sees it. Positive cents = money out.</summary>
public sealed record RecurringTxn(
    Guid Id, DateOnly Date, long AmountCents, string Merchant, Guid AccountId, Guid? CategoryId, CategoryType? CategoryType);

public enum Frequency { Weekly, Biweekly, Monthly, Quarterly, Yearly }

public enum RecurringKind { Bill, Subscription }

public enum RecurringStatus
{
    Active,
    /// <summary>The latest charge differs from the steady price before it.</summary>
    PriceChanged,
    /// <summary>The next charge is overdue by more than the grace period.</summary>
    PossiblyCanceled,
}

/// <param name="Key">Stable identity: the merchant key, plus the amount for one of several subscriptions at one merchant.</param>
/// <param name="AmountCents">The latest charge: the current price.</param>
/// <param name="PreviousAmountCents">The steady price before a price change (null when there's no change).</param>
/// <param name="MonthlyCents">What it costs per month at the current price (weekly × 52 ÷ 12, yearly ÷ 12, …).</param>
/// <param name="PossibleDuplicate">Another active series from the same merchant on the same schedule.</param>
public sealed record RecurringSeries(
    string Key, string Name, string MerchantKey, Frequency Frequency, RecurringKind Kind, RecurringStatus Status,
    long AmountCents, long? PreviousAmountCents, DateOnly? PriceChangedOn, long MonthlyCents,
    DateOnly FirstDate, DateOnly LastDate, DateOnly NextExpected, int Occurrences,
    Guid AccountId, Guid? CategoryId, IReadOnlyList<Guid> TransactionIds, bool PossibleDuplicate = false);

/// <summary>
/// Finds bills and subscriptions in the transactions (SPEC 4.7): the same merchant, a similar amount, at a regular
/// interval. Steps:
/// <list type="number">
/// <item>Purchases are grouped by merchant (<see cref="CategoryDiscovery.MerchantKey"/>, so store numbers don't split them).</item>
/// <item>A group is recurring when at least two-thirds of the gaps between charges fit one schedule (weekly 6-8 days,
/// every two weeks 13-16, monthly 26-35, quarterly 84-98, yearly 350-380), with at least 3 charges (2 for yearly).</item>
/// <item>Amounts must be steady: at least two-thirds of charges within ±35% of the median (±10% for weekly, so
/// grocery runs aren't mistaken for a bill). A price change is allowed: steady before, different after.</item>
/// <item>A merchant that isn't recurring as a whole is tried again per exact amount, which finds several
/// subscriptions billed by one merchant (e.g. two app subscriptions).</item>
/// <item>A merchant whose charges you filed in two or more bill lines is one bill per line (DECISIONS.md 399).</item>
/// </list>
/// Status: <b>price changed</b> when the latest charge differs from the steady price before it by at least 2% and 50¢;
/// <b>possibly canceled</b> when the next charge is overdue beyond a grace period (a third of the interval, at least
/// 5 days); otherwise active. The kind is a guess (bill-like themes such as rent, phone and utilities are bills;
/// exact repeating amounts are subscriptions), which the user can change.
/// </summary>
public static class RecurringDetector
{
    public const double RegularShare = 2.0 / 3.0;
    public const decimal SteadyTolerance = 0.35m;
    public const decimal WeeklyTolerance = 0.10m;

    private static readonly (Frequency F, int Min, int Max)[] Bands =
    [
        (Frequency.Weekly, 6, 8), (Frequency.Biweekly, 13, 16), (Frequency.Monthly, 26, 35),
        (Frequency.Quarterly, 84, 98), (Frequency.Yearly, 350, 380),
    ];

    public static IReadOnlyList<RecurringSeries> Detect(IReadOnlyList<RecurringTxn> transactions, DateOnly today)
    {
        var found = new List<RecurringSeries>();
        foreach (var merchant in transactions.Where(t => t.AmountCents > 0).GroupBy(t => CategoryDiscovery.MerchantKey(t.Merchant)))
        {
            // Card interest and bank fees repeat monthly but aren't bills; they belong to the debt.
            if (SpendingThemes.Match(merchant.First().Merchant)?.Name is "Fees & interest" or CardInterest.CategoryName)
                continue;
            var all = merchant.OrderBy(t => t.Date).ThenBy(t => t.Id).ToList();
            // Filed in two or more bill lines (DECISIONS.md 399): that many bills from one merchant (two subscriptions at
            // one store), kept apart by the lines you put them in, even when their prices are close. A charge not in one
            // of them goes with the line most of its exact price is in. Each line is then searched like a merchant of its
            // own (DECISIONS.md 406), so a line that held a few prices over time still finds the bill at each.
            var lines = all.Where(t => t.CategoryType == CategoryType.FixedBill && t.CategoryId is not null).Select(t => t.CategoryId!.Value).Distinct().ToList();
            if (lines.Count > 1)
            {
                var lineOfPrice = all.Where(t => t.CategoryType == CategoryType.FixedBill && t.CategoryId is not null).GroupBy(t => t.AmountCents)
                    .ToDictionary(g => g.Key, g => g.GroupBy(t => t.CategoryId!.Value).OrderByDescending(x => x.Count()).ThenBy(x => x.Key).First().Key);
                foreach (var line in lines)
                    found.AddRange(Find($"{merchant.Key}~{line:N}", merchant.Key, all.Where(t => t.CategoryType == CategoryType.FixedBill
                        ? t.CategoryId == line
                        : lineOfPrice.TryGetValue(t.AmountCents, out var l) && l == line).ToList(), today));
                continue;
            }
            found.AddRange(Find(merchant.Key, merchant.Key, all, today));
        }

        // Possible duplicates: two active series from one merchant on the same schedule at the same price.
        var active = found.Where(s => s.Status != RecurringStatus.PossiblyCanceled).ToList();
        var dupes = active.Where(s => active.Any(o => o.Key != s.Key && o.MerchantKey == s.MerchantKey && o.Frequency == s.Frequency
                                                      && Math.Abs(o.AmountCents - s.AmountCents) <= s.AmountCents / 100))
            .Select(s => s.Key).ToHashSet();
        return found.Select(s => dupes.Contains(s.Key) ? s with { PossibleDuplicate = true } : s)
            .OrderBy(s => s.NextExpected).ThenBy(s => s.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>The bills in one merchant's charges (or one bill line's of them), keyed from <paramref name="key"/>.</summary>
    private static List<RecurringSeries> Find(string key, string merchantKey, List<RecurringTxn> all, DateOnly today)
    {
        if (Series(key, merchantKey, all, today) is { } whole)
        {
            // Billed on more than one account, and each is regular on its own (two monthly charges on two cards
            // can interleave into what looks like every two weeks): keep them apart.
            var perAccount = all.GroupBy(t => t.AccountId).ToList();
            var split = perAccount.Count > 1
                ? perAccount.Select(g => Series($"{key}#{g.Key:N}", merchantKey, g.ToList(), today)).ToList()
                : [];
            return split.Count > 1 && split.All(s => s is not null) ? split.OfType<RecurringSeries>().ToList() : [whole];
        }
        // Several subscriptions at one merchant: try each exact amount on its own, then each amount per account
        // (the same subscription billed on two cards).
        var found = new List<RecurringSeries>();
        foreach (var byAmount in all.GroupBy(t => t.AmountCents).Where(g => g.Count() >= 2))
        {
            if (Series($"{key}@{byAmount.Key}", merchantKey, byAmount.ToList(), today) is { } s)
            {
                found.Add(s);
                continue;
            }
            foreach (var byAccount in byAmount.GroupBy(t => t.AccountId).Where(g => g.Count() >= 2))
            {
                if (Series($"{key}@{byAmount.Key}#{byAccount.Key:N}", merchantKey, byAccount.ToList(), today) is { } a)
                    found.Add(a);
            }
        }
        return found;
    }

    private static RecurringSeries? Series(string key, string merchantKey, List<RecurringTxn> charges, DateOnly today)
    {
        // Two charges on the same day (a split order, a retry) count once for timing.
        var dates = charges.Select(c => c.Date).Distinct().ToList();
        if (dates.Count < 2) return null;
        var gaps = dates.Zip(dates.Skip(1), (a, b) => b.DayNumber - a.DayNumber).ToList();
        var band = Bands.Select(b => (b, Fits: gaps.Count(g => g >= b.Min && g <= b.Max)))
            .OrderByDescending(x => x.Fits).First();
        var needed = band.b.F == Frequency.Yearly ? 2 : 3;
        if (dates.Count < needed || band.Fits < Math.Ceiling(gaps.Count * RegularShare)) return null;
        // Too many charges for the schedule (e.g. a weekly store visit that happens to include monthly gaps).
        if (charges.Count > dates.Count * 1.5) return null;

        var amounts = charges.Select(c => c.AmountCents).ToList();
        var median = Median(amounts);
        var tolerance = band.b.F == Frequency.Weekly ? WeeklyTolerance : SteadyTolerance;
        bool Near(long a, long to, decimal tol) => Math.Abs(a - to) <= to * tol;
        var last = charges[^1];
        // A price change: the latest differs, but everything before it was steady around the old price.
        var before = charges.Take(charges.Count - 1).Select(c => c.AmountCents).ToList();
        var oldPrice = before.Count >= 2 ? Median(before) : (long?)null;
        var steadyBefore = oldPrice is { } op && before.TakeLast(3).All(a => Near(a, op, 0.01m));
        var changed = steadyBefore && Math.Abs(last.AmountCents - oldPrice!.Value) >= Math.Max(50, oldPrice.Value * 2 / 100);
        var steady = amounts.Count(a => Near(a, median, tolerance)) >= Math.Ceiling(amounts.Count * RegularShare) || (changed && Near(last.AmountCents, oldPrice!.Value, 0.5m));
        if (!steady) return null;

        // An amount that varies is only a bill when it looks like one (rent, phone, utilities, insurance, or filed in a bill
        // category); anything else must repeat at nearly the same price. Otherwise a regular restaurant or store visit
        // would read as a "bill".
        var theme = SpendingThemes.Match(last.Merchant);
        var billLike = BillLike(theme, last.Merchant) || last.CategoryType == CategoryType.FixedBill;
        var recent = charges.TakeLast(3).Select(c => c.AmountCents).ToList();
        var nearExact = recent.All(a => Near(a, recent[^1], 0.03m)) || changed;
        if (!billLike && !nearExact) return null;

        var next = Next(last.Date, band.b.F);
        var interval = band.b.Max;
        var grace = Math.Max(5, interval / 3);
        var status = today.DayNumber > next.DayNumber + grace ? RecurringStatus.PossiblyCanceled
            : changed ? RecurringStatus.PriceChanged
            : RecurringStatus.Active;
        var exact = before.Count >= 1 && before.TakeLast(3).All(a => a == (changed ? oldPrice : last.AmountCents));
        // Rent, phone, utilities and insurance are bills; an exact repeating price is a subscription; anything else, a bill.
        var kind = BillLike(theme, last.Merchant)
            ? RecurringKind.Bill
            : theme?.Name is "Subscriptions" or "Gaming" || exact ? RecurringKind.Subscription : RecurringKind.Bill;

        return new RecurringSeries(
            key, CategoryDiscovery.BillName(merchantKey), merchantKey, band.b.F, kind, status,
            last.AmountCents, changed ? oldPrice : null, changed ? last.Date : null, MonthlyCents(last.AmountCents, band.b.F),
            charges[0].Date, last.Date, next, charges.Count, last.AccountId, last.CategoryId, charges.Select(c => c.Id).ToList());
    }

    /// <summary>
    /// Bills that may be one bill whose price changed (DECISIONS.md 181): one merchant that bills several amounts is
    /// tracked per amount, so a new price starts a second bill. A pair qualifies when both are on the same schedule, from
    /// the same merchant (or one whose name starts with the same word), the older one's last charge comes before the
    /// newer one's first, about one interval apart, and the prices are within 3× of each other. The user decides.
    /// </summary>
    public static IReadOnlyList<(RecurringSeries Older, RecurringSeries Newer)> SameBillCandidates(IReadOnlyList<RecurringSeries> series)
    {
        var pairs = new List<(RecurringSeries, RecurringSeries)>();
        foreach (var older in series)
        {
            var band = Bands.Single(b => b.F == older.Frequency);
            var newer = series
                .Where(n => n.Key != older.Key && n.Frequency == older.Frequency && SameMerchant(n.MerchantKey, older.MerchantKey)
                            && n.FirstDate > older.LastDate
                            && n.FirstDate.DayNumber - older.LastDate.DayNumber is var gap && gap >= band.Min - 5 && gap <= band.Max + 10
                            && Math.Max(n.AmountCents, older.AmountCents) <= 3 * Math.Min(n.AmountCents, older.AmountCents))
                .OrderBy(n => n.FirstDate).FirstOrDefault();
            if (newer is not null)
                pairs.Add((older, newer));
        }
        return pairs;
    }

    /// <summary>What <see cref="KeepLooking"/> found: the bill carried on, the bills it took in, and how many new charges.</summary>
    public sealed record LookResult(RecurringSeries Series, IReadOnlyList<string> Absorbed, int Found, bool Varies);

    /// <summary>
    /// "Still going: keep looking" (DECISIONS.md 200): you said a bill that looks stopped is still going, maybe at a new
    /// price. Walks forward one interval at a time from its last charge and takes the charge from the same merchant
    /// (or one whose name starts with the same word) within the grace window of each expected date, whose price is
    /// within 2× of the one before, closest in price. One missed interval is allowed. A charge that's part of another
    /// bill that only started after this one's last charge brings that whole bill in (it's this bill at its new price);
    /// a bill that ran alongside it is a different subscription and is never touched. While nothing has turned up, it
    /// isn't flagged as stopped: the budget keeps expecting it. Once new charges are found, it's flagged again only if
    /// those stop too. Charges whose price moves around (tax, usage) are planned at the median of the last 6, the latest 3
    /// counting double (DECISIONS.md 402), with no price alert.
    /// </summary>
    public static LookResult KeepLooking(RecurringSeries s, IReadOnlyList<RecurringTxn> txns, IReadOnlyList<RecurringSeries> others, DateOnly today)
    {
        var band = Bands.Single(b => b.F == s.Frequency);
        var grace = Math.Max(5, band.Max / 3);
        var owner = new Dictionary<Guid, RecurringSeries>();
        foreach (var o in others.Where(o => o.Key != s.Key))
            foreach (var id in o.TransactionIds)
                owner.TryAdd(id, o);
        var mine = s.TransactionIds.ToHashSet();
        var pool = txns.Where(t => t.AmountCents > 0 && t.Date > s.LastDate && !mine.Contains(t.Id)
                                   && SameMerchant(CategoryDiscovery.MerchantKey(t.Merchant), s.MerchantKey)
                                   && (!owner.TryGetValue(t.Id, out var o) || o.FirstDate > s.LastDate))
            .ToList();

        var picked = new List<RecurringTxn>();
        var absorbed = new List<string>();
        var last = s.LastDate;
        var price = s.AmountCents;
        var expected = Next(last, s.Frequency);
        var missed = 0;
        while (expected.DayNumber - grace <= today.DayNumber)
        {
            var at = expected;
            var hit = pool
                .Where(t => Math.Abs(t.Date.DayNumber - at.DayNumber) <= grace && Math.Max(t.AmountCents, price) <= 2 * Math.Min(t.AmountCents, price))
                .OrderBy(t => Math.Abs(t.AmountCents - price)).ThenBy(t => Math.Abs(t.Date.DayNumber - at.DayNumber)).ThenBy(t => t.Id)
                .FirstOrDefault();
            if (hit is null)
            {
                if (++missed > 1) break;
                expected = Next(expected, s.Frequency);
                continue;
            }
            missed = 0;
            if (owner.TryGetValue(hit.Id, out var bill))
            {
                // This bill at its new price, already found on its own: take all of it.
                var theirs = bill.TransactionIds.ToHashSet();
                picked.AddRange(txns.Where(t => theirs.Contains(t.Id)));
                pool.RemoveAll(t => theirs.Contains(t.Id));
                absorbed.Add(bill.Key);
                last = bill.LastDate;
                price = bill.AmountCents;
            }
            else
            {
                picked.Add(hit);
                pool.Remove(hit);
                last = hit.Date;
                price = hit.AmountCents;
            }
            expected = Next(last, s.Frequency);
        }
        if (picked.Count == 0)
            return new LookResult(s.Status == RecurringStatus.PossiblyCanceled ? s with { Status = RecurringStatus.Active } : s, absorbed, 0, false);

        var ordered = picked.OrderBy(t => t.Date).ThenBy(t => t.Id).ToList();
        var newest = ordered[^1];
        var recent = ordered.TakeLast(3).Select(t => t.AmountCents).ToList();
        var varies = recent.Count >= 3 && recent.Any(a => Math.Abs(a - newest.AmountCents) > Math.Max(50, newest.AmountCents / 50));
        var amount = varies ? BudgetGenerator.RecentMedian(ordered.TakeLast(6).Select(t => t.AmountCents).ToList()) : newest.AmountCents;
        var old = s.AmountCents;
        var changed = !varies && Math.Abs(amount - old) >= Math.Max(50, old * 2 / 100);
        var next = Next(newest.Date, s.Frequency);
        var status = today.DayNumber > next.DayNumber + grace ? RecurringStatus.PossiblyCanceled
            : changed ? RecurringStatus.PriceChanged
            : RecurringStatus.Active;
        return new LookResult(s with
        {
            Status = status,
            AmountCents = amount,
            PreviousAmountCents = changed ? old : null,
            PriceChangedOn = changed ? ordered.First(t => Math.Abs(t.AmountCents - old) >= Math.Max(50, old * 2 / 100)).Date : null,
            MonthlyCents = MonthlyCents(amount, s.Frequency),
            LastDate = newest.Date,
            NextExpected = next,
            Occurrences = s.Occurrences + ordered.Count,
            AccountId = newest.AccountId,
            CategoryId = s.CategoryId ?? newest.CategoryId,
            TransactionIds = s.TransactionIds.Concat(ordered.Select(t => t.Id)).ToList(),
        }, absorbed, ordered.Count, varies);
    }

    private static bool SameMerchant(string a, string b)
    {
        if (a == b) return true;
        static string First(string k) => k.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var fa = First(a);
        return fa.Length >= 4 && fa == First(b);
    }

    /// <summary>Rent, phone, utilities and insurance, by theme or by the words bills use ("INS PREM", "WIRELESS", "POWER &amp; LIGHT").</summary>
    private static bool BillLike(SpendingTheme? theme, string merchant) =>
        theme is { Name: "Rent" or "Phone" or "Utilities & internet" or "Car insurance" }
        || System.Text.RegularExpressions.Regex.IsMatch(merchant.ToUpperInvariant(), @"(?<![A-Z])(INSURANCE|INS|PREM|PREMIUM|WIRELESS|MOBILE|CELLULAR|POWER|LIGHT|ELECTRIC|WATER|SEWER|TRASH|WASTE|UTILITY|UTILITIES|MORTGAGE|HOA)(?![A-Z])");

    /// <summary>The next expected charge: same day of the month for monthly and longer schedules, else a fixed step.</summary>
    public static DateOnly Next(DateOnly last, Frequency f) => f switch
    {
        Frequency.Weekly => last.AddDays(7),
        Frequency.Biweekly => last.AddDays(14),
        Frequency.Monthly => last.AddMonths(1),
        Frequency.Quarterly => last.AddMonths(3),
        _ => last.AddYears(1),
    };

    /// <summary>What it costs per month: weekly × 52 ÷ 12, every two weeks × 26 ÷ 12, quarterly ÷ 3, yearly ÷ 12, rounded to the cent.</summary>
    public static long MonthlyCents(long amountCents, Frequency f) => f switch
    {
        Frequency.Weekly => Div(amountCents * 52, 12),
        Frequency.Biweekly => Div(amountCents * 26, 12),
        Frequency.Monthly => amountCents,
        Frequency.Quarterly => Div(amountCents, 3),
        _ => Div(amountCents, 12),
    };

    private static long Div(long a, long b) => (long)Math.Round((decimal)a / b, MidpointRounding.AwayFromZero);

    private static long Median(IReadOnlyList<long> values)
    {
        var s = values.Order().ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }
}
