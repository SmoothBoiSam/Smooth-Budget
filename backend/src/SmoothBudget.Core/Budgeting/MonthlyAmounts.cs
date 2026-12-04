using System.Globalization;

namespace SmoothBudget.Core.Budgeting;

public enum MoneyKind { Card, Loan, Savings }

/// <summary>A savings goal on an account, for its Auto amount.</summary>
/// <param name="By">The date you want it reached by, or null.</param>
/// <param name="RainyDay">The rainy-day fund: it builds to its target even without a date.</param>
public sealed record GoalNeed(string Name, long RemainingCents, DateOnly? By, bool RainyDay);

/// <summary>A card, loan or savings account that gets money each month (DECISIONS.md 344).</summary>
/// <param name="BalanceCents">Owed, for a card or loan (positive); saved, for a savings account.</param>
/// <param name="MinimumCents">A card's minimum payment, or a loan's scheduled payment. Zero for savings.</param>
/// <param name="TypedCents">The monthly amount you typed, or null for Auto.</param>
/// <param name="PayoffBy">A card's payoff date: Auto pays it off by then, counting its APR.</param>
/// <param name="Percent">Its percent of the extra money, as you set it (used when the percentages aren't on Auto).</param>
public sealed record MoneyAccount(
    Guid Id, string Name, MoneyKind Kind, long BalanceCents, int AprBps = 0, long MinimumCents = 0,
    long? TypedCents = null, DateOnly? PayoffBy = null, IReadOnlyList<GoalNeed>? Goals = null, int? Percent = null)
{
    public bool IsDebt => Kind != MoneyKind.Savings;
}

/// <param name="PlannedCents">This month's amount: what you typed, or Auto as far as the month's money goes.</param>
/// <param name="WantedCents">What Auto would plan with enough money (what you typed, when you typed it).</param>
/// <param name="ExtraCents">Its share of the set-aside money, by the percentages.</param>
/// <param name="Note">Short: "Payoff moves to Aug 2027", "Waits for your cards". Null when there's nothing to say.</param>
public sealed record AccountAmount(
    Guid Id, string Name, MoneyKind Kind, bool Auto, long PlannedCents, long WantedCents, long ExtraCents, string Why, string? Note)
{
    public long TotalCents => PlannedCents + ExtraCents;
}

/// <param name="AvailableCents">The month's money left after bills and spending.</param>
/// <param name="SetAsideCents">What isn't planned: shared by the percentages.</param>
/// <param name="OverCents">How far typed amounts and minimums go beyond the month's money (never cut automatically).</param>
/// <param name="UnplacedCents">Set-aside money with nowhere to go (every card paid off and no savings account).</param>
public sealed record MonthlyAmountsResult(
    IReadOnlyList<AccountAmount> Accounts, long AvailableCents, long SetAsideCents, long OverCents, long UnplacedCents,
    IReadOnlyList<AccountPercent> Percents)
{
    public long DebtCents => Accounts.Where(a => a.Kind != MoneyKind.Savings).Sum(a => a.TotalCents);
    public long SavingsCents => Accounts.Where(a => a.Kind == MoneyKind.Savings).Sum(a => a.TotalCents);
}

public sealed record AccountPercent(Guid Id, int Percent);

/// <summary>
/// Each month's money for your cards, loans and savings (DECISIONS.md 344). What's left after bills and spending is
/// planned in this order:
/// <list type="number">
/// <item>Amounts you typed, always (even beyond the month's money: that's shown, never cut), and every card's minimum and
/// every loan's payment.</item>
/// <item>Auto cards, highest APR first: enough beyond the minimum to pay the card off by its payoff date, counting its APR.
/// No date: just the minimum.</item>
/// <item>Auto savings, only once no card carries a balance (paying cards first saves their interest, and a card can still
/// be spent from in a pinch): the rainy-day fund first, then goals, each by its date. A rainy-day fund with no date builds
/// over <see cref="RainyDayMonths"/> months; savings with no goal get nothing.</item>
/// </list>
/// What doesn't fit says so ("Goal moves to Aug 2027"). The rest is set aside and shared by the percentages: yours, or
/// Auto's (the highest-APR card while any card carries a balance, then savings goals by how much each still needs). A
/// paid-off card's percent goes to the others in proportion, and no card gets more than it owes.
/// </summary>
public static class MonthlyAmounts
{
    public const int RainyDayMonths = 6;
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static MonthlyAmountsResult Plan(long availableCents, IReadOnlyList<MoneyAccount> accounts, DateOnly month, bool autoPercents)
    {
        var available = Math.Max(0, availableCents);
        var cardsOwe = accounts.Any(a => a.Kind == MoneyKind.Card && a.BalanceCents > 0);
        var planned = new Dictionary<Guid, long>();
        var wanted = new Dictionary<Guid, long>();
        var why = new Dictionary<Guid, string>();
        var notes = new Dictionary<Guid, string?>();

        // 1. Typed amounts, minimums and loan payments.
        foreach (var a in accounts)
        {
            var minimum = a.IsDebt ? Math.Min(Math.Max(0, a.MinimumCents), Math.Max(0, a.BalanceCents)) : 0;
            if (a.TypedCents is { } typed)
            {
                var cents = a.IsDebt ? Math.Min(Math.Max(typed, minimum), Math.Max(0, a.BalanceCents)) : Math.Max(0, typed);
                planned[a.Id] = wanted[a.Id] = cents;
                why[a.Id] = a.IsDebt && typed < minimum ? $"You typed {Money(typed)}; the minimum is {Money(minimum)}, so that's planned." : "The amount you typed.";
            }
            else
            {
                planned[a.Id] = wanted[a.Id] = minimum;
                why[a.Id] = a.Kind switch
                {
                    MoneyKind.Loan => minimum > 0 ? "Its monthly payment." : a.BalanceCents > 0 ? "Add its monthly payment." : "Paid off.",
                    MoneyKind.Card => a.BalanceCents <= 0 ? "Paid off." : "The minimum payment.",
                    _ => "Nothing planned.",
                };
            }
            notes[a.Id] = null;
        }
        var mandatory = planned.Values.Sum();
        var over = Math.Max(0, mandatory - available);
        var left = Math.Max(0, available - mandatory);

        // 2. Auto cards with a payoff date, highest APR first.
        foreach (var a in accounts.Where(a => a.Kind == MoneyKind.Card && a.TypedCents is null && a.PayoffBy is not null && a.BalanceCents > 0)
                     .OrderByDescending(a => a.AprBps).ThenBy(a => a.BalanceCents).ThenBy(a => a.Name, StringComparer.Ordinal))
        {
            var months = PayoffMonths(month, a.PayoffBy!.Value);
            var need = Math.Min(PayoffPayment(a.BalanceCents, a.AprBps, months), Interest(a.BalanceCents, a.AprBps) + a.BalanceCents);
            var extraWanted = Math.Max(0, need - planned[a.Id]);
            var give = Math.Min(extraWanted, left);
            left -= give;
            planned[a.Id] += give;
            wanted[a.Id] += extraWanted;
            why[a.Id] = $"Pays it off by {Month(a.PayoffBy.Value)} at {a.AprBps / 100m:0.##}% APR.";
            if (give < extraWanted)
                notes[a.Id] = PaidOffIn(a.BalanceCents, a.AprBps, planned[a.Id]) is { } m ? $"Payoff moves to {Month(month.AddMonths(m))}" : "Payoff doesn't fit this month";
        }

        // 3. Auto savings: the rainy-day fund, then goals, once no card carries a balance.
        foreach (var a in accounts.Where(a => a.Kind == MoneyKind.Savings && a.TypedCents is null)
                     .OrderByDescending(a => a.Goals?.Any(g => g.RainyDay && g.RemainingCents > 0) == true))
        {
            var goals = (a.Goals ?? []).Where(g => g.RemainingCents > 0).ToList();
            var need = goals.Sum(g => GoalMonthly(g, month));
            if (need <= 0)
            {
                why[a.Id] = goals.Count == 0 ? "No goal here, so nothing is planned." : "Its goals have no date, so nothing is planned.";
                continue;
            }
            wanted[a.Id] = need;
            if (cardsOwe)
            {
                why[a.Id] = "Your cards come first: savings starts once they're paid off.";
                notes[a.Id] = "Waits for your cards";
                continue;
            }
            var give = Math.Min(need, left);
            left -= give;
            planned[a.Id] = give;
            why[a.Id] = string.Join(" ", goals.Where(g => GoalMonthly(g, month) > 0)
                .Select(g => $"{g.Name}: {Money(GoalMonthly(g, month))} a month{(g.By is { } by ? $" to reach it by {Month(by)}" : $" to build it over {RainyDayMonths} months")}."));
            if (give < need)
            {
                var remaining = goals.Sum(g => g.RemainingCents);
                notes[a.Id] = give > 0 ? $"Goal moves to {Month(month.AddMonths((int)Math.Ceiling(remaining / (double)give) - 1))}" : "Goal doesn't fit this month";
            }
        }

        // 4. The rest is set aside, shared by the percentages.
        var percents = Percents(accounts, autoPercents);
        var (extra, unplaced) = ShareOut(left, accounts, percents, planned);

        var result = accounts.Select(a => new AccountAmount(a.Id, a.Name, a.Kind, a.TypedCents is null, planned[a.Id], wanted[a.Id], extra[a.Id], why[a.Id], notes[a.Id])).ToList();
        return new MonthlyAmountsResult(result, available, left, over, unplaced, percents);
    }

    /// <summary>
    /// Shares money out by the percentages (the month's set-aside money, or a closed month's leftover): no card or loan gets
    /// more than it still owes after what's planned for it; what it can't take goes to the others in proportion, and once
    /// every card and loan with a percent is paid off, to savings (by how much their goals still need).
    /// </summary>
    /// <returns>Each account's part, and what had nowhere to go.</returns>
    public static (Dictionary<Guid, long> Parts, long Unplaced) ShareOut(long cents, IReadOnlyList<MoneyAccount> accounts, IReadOnlyList<AccountPercent> percents,
        IReadOnlyDictionary<Guid, long>? planned = null)
    {
        var byId = accounts.ToDictionary(a => a.Id);
        var extra = accounts.ToDictionary(a => a.Id, _ => 0L);
        long Room(MoneyAccount a) => a.IsDebt
            ? Math.Max(0, a.BalanceCents + Interest(a.BalanceCents, a.AprBps) - (planned?.GetValueOrDefault(a.Id) ?? 0) - extra[a.Id])
            : long.MaxValue;
        var unplaced = Math.Max(0, cents);
        var open = percents.Where(p => p.Percent > 0 && byId.ContainsKey(p.Id) && Room(byId[p.Id]) > 0).ToList();
        while (unplaced > 0 && open.Count > 0)
        {
            var parts = MoneySplit.Divide(unplaced, open.Select(p => (long)p.Percent).ToList());
            var full = false;
            for (var k = 0; k < open.Count; k++)
            {
                var a = byId[open[k].Id];
                var give = Math.Min(parts[k], Room(a));
                extra[a.Id] += give;
                unplaced -= give;
                if (give < parts[k]) full = true;
            }
            if (!full) break;
            open = open.Where(p => Room(byId[p.Id]) > 0).ToList();
            if (open.Count == 0 && unplaced > 0 && percents.Any(p => byId.ContainsKey(p.Id) && byId[p.Id].IsDebt))
            {
                percents = AutoPercents(accounts.Where(a => !a.IsDebt).ToList());
                open = percents.Where(p => p.Percent > 0).ToList();
            }
        }
        return (extra, unplaced);
    }

    /// <summary>
    /// The percentages the set-aside money is shared by, adding up to 100. Yours, when set (cards and loans paid off drop
    /// out and the rest share their percent in proportion); otherwise Auto: the highest-APR card while any card carries a
    /// balance, then savings by how much their goals still need (the first savings account when none does), then the
    /// highest-APR loan.
    /// </summary>
    public static IReadOnlyList<AccountPercent> Percents(IReadOnlyList<MoneyAccount> accounts, bool auto)
    {
        var candidates = accounts.Where(a => !a.IsDebt || a.BalanceCents > 0).ToList();
        if (!auto)
        {
            var set = candidates.Where(a => a.Percent > 0).ToList();
            if (set.Count > 0)
            {
                var whole = MoneySplit.Divide(100, set.Select(a => (long)a.Percent!.Value).ToList());
                return set.Select((a, i) => new AccountPercent(a.Id, (int)whole[i])).ToList();
            }
        }
        return AutoPercents(candidates);
    }

    public static IReadOnlyList<AccountPercent> AutoPercents(IReadOnlyList<MoneyAccount> accounts)
    {
        var card = accounts.Where(a => a.Kind == MoneyKind.Card && a.BalanceCents > 0).OrderByDescending(a => a.AprBps).ThenBy(a => a.BalanceCents).ThenBy(a => a.Name, StringComparer.Ordinal).FirstOrDefault();
        if (card is not null) return [new AccountPercent(card.Id, 100)];
        var savings = accounts.Where(a => a.Kind == MoneyKind.Savings).ToList();
        var behind = savings.Select(a => (a, Need: (a.Goals ?? []).Sum(g => Math.Max(0, g.RemainingCents)))).Where(x => x.Need > 0).ToList();
        if (behind.Count > 0)
        {
            var whole = MoneySplit.Divide(100, behind.Select(x => x.Need).ToList());
            return behind.Select((x, i) => new AccountPercent(x.a.Id, (int)whole[i])).Where(p => p.Percent > 0).ToList();
        }
        if (savings.Count > 0) return [new AccountPercent(savings[0].Id, 100)];
        var loan = accounts.Where(a => a.Kind == MoneyKind.Loan && a.BalanceCents > 0).OrderByDescending(a => a.AprBps).ThenBy(a => a.BalanceCents).FirstOrDefault();
        return loan is null ? [] : [new AccountPercent(loan.Id, 100)];
    }

    /// <summary>What a goal needs each month: what's left over the months to its date, or a rainy-day fund over six months.</summary>
    public static long GoalMonthly(GoalNeed g, DateOnly month) =>
        g.RemainingCents <= 0 ? 0
        : g.By is { } by ? CeilDiv(g.RemainingCents, MonthsUntil(month, by))
        : g.RainyDay ? CeilDiv(g.RemainingCents, RainyDayMonths)
        : 0;

    /// <summary>
    /// Payments to make a card's balance $0 by the start of the payoff month, at least one: this month's payment and each
    /// one up to the month before it. The Debt chart counts the same way (a month's point is what's owed as it starts).
    /// </summary>
    public static int PayoffMonths(DateOnly month, DateOnly by) => Math.Max(1, (by.Year - month.Year) * 12 + by.Month - month.Month);

    /// <summary>Months from this month through the target's month, at least one: this month to this month is one.</summary>
    public static int MonthsUntil(DateOnly month, DateOnly by) => Math.Max(1, (by.Year - month.Year) * 12 + by.Month - month.Month + 1);

    /// <summary>The level monthly payment that pays a balance off in so many months at this APR (to the cent, rounded up).</summary>
    public static long PayoffPayment(long balanceCents, int aprBps, int months)
    {
        if (balanceCents <= 0) return 0;
        months = Math.Max(1, months);
        if (aprBps <= 0) return CeilDiv(balanceCents, months);
        var r = aprBps / 120_000.0;
        var payment = balanceCents * r / (1 - Math.Pow(1 + r, -months));
        return (long)Math.Ceiling(payment - 1e-9);
    }

    /// <summary>The month (1 = this one) a balance reaches $0 paying this much a month, or null when it never does.</summary>
    public static int? PaidOffIn(long balanceCents, int aprBps, long monthlyCents)
    {
        var b = balanceCents;
        for (var m = 1; m <= Debt.DebtPayoff.HorizonMonths && b > 0; m++)
        {
            var next = b + Debt.DebtPayoff.MonthlyInterest(b, aprBps) - monthlyCents;
            if (next >= b) return null;
            b = next;
            if (b <= 0) return m;
        }
        return b <= 0 ? 1 : null;
    }

    private static long Interest(long balanceCents, int aprBps) => balanceCents <= 0 ? 0 : Debt.DebtPayoff.MonthlyInterest(balanceCents, aprBps);
    private static long CeilDiv(long a, long b) => (a + b - 1) / b;
    private static string Money(long cents) => (cents / 100m).ToString("C", Us);
    private static string Month(DateOnly d) => d.ToString("MMM yyyy", Us);
}

/// <summary>Dividing cents by weights in whole cents.</summary>
public static class MoneySplit
{
    /// <summary>Cents divided by weights, whole cents only; what doesn't divide evenly goes to the first.</summary>
    public static IReadOnlyList<long> Divide(long cents, IReadOnlyList<long> weights)
    {
        var total = weights.Sum();
        if (total <= 0) return weights.Select(_ => 0L).ToList();
        var parts = weights.Select(w => (long)((decimal)cents * w / total)).ToList();
        if (parts.Count > 0) parts[0] += cents - parts.Sum();
        return parts;
    }
}
