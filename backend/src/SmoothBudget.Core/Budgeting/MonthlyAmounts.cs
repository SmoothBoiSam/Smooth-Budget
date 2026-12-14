using System.Globalization;

namespace SmoothBudget.Core.Budgeting;

public enum MoneyKind { Card, Loan, Savings }

/// <summary>A savings goal on an account: what it still needs decides the account's Auto share of the money left over.</summary>
public sealed record GoalNeed(string Name, long RemainingCents);

/// <summary>A card, loan or savings account that gets money each month (DECISIONS.md 344, 349).</summary>
/// <param name="BalanceCents">Owed, for a card or loan (positive); saved, for a savings account.</param>
/// <param name="MinimumCents">A card's minimum payment, or a loan's scheduled payment. Zero for savings.</param>
/// <param name="TypedCents">Null for Auto. For a card or loan, the extra you set on top of its minimum or payment, which you
/// can't change (DECISIONS.md 355); for a savings account, the whole amount you typed.</param>
/// <param name="Percent">Its percent of the money left over, as you set it (used when the percentages aren't on Auto).</param>
public sealed record MoneyAccount(
    Guid Id, string Name, MoneyKind Kind, long BalanceCents, int AprBps = 0, long MinimumCents = 0,
    long? TypedCents = null, IReadOnlyList<GoalNeed>? Goals = null, int? Percent = null)
{
    public bool IsDebt => Kind != MoneyKind.Savings;
}

/// <param name="PlannedCents">A card's minimum or a loan's payment, plus the extra you set; or what you typed for savings (nothing, for savings on Auto).</param>
/// <param name="ExtraCents">Its share of the money left over, by the percentages.</param>
/// <param name="Why">This month's amount in words: "The $115 minimum, plus $152 of the money left over."</param>
/// <param name="Note">Short: "Waits for your cards". Null when there's nothing to say.</param>
public sealed record AccountAmount(
    Guid Id, string Name, MoneyKind Kind, bool Auto, long PlannedCents, long ExtraCents, string Why, string? Note)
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
/// Each month's money for your cards, loans and savings (DECISIONS.md 344, 349), from your predicted income and budget:
/// what's left after bills and spending pays, first, the amounts you typed (always, even beyond the month's money: that's
/// shown, never cut), every card's minimum and every loan's payment. The rest is the money left over, shared by the
/// percentages: yours, or Auto's (the highest-APR card while any card carries a balance, then savings goals by how much
/// each still needs). So an Auto card gets its minimum plus its share, and Auto savings gets its share. There are no
/// target dates: the amounts follow from the money, not the other way round. A paid-off card's percent goes to the others
/// in proportion, and no card gets more than it owes.
/// </summary>
public static class MonthlyAmounts
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static MonthlyAmountsResult Plan(long availableCents, IReadOnlyList<MoneyAccount> accounts, bool autoPercents)
    {
        var available = Math.Max(0, availableCents);
        var planned = new Dictionary<Guid, long>();

        // Typed amounts, minimums and loan payments.
        foreach (var a in accounts)
        {
            var minimum = a.IsDebt ? Math.Min(Math.Max(0, a.MinimumCents), Math.Max(0, a.BalanceCents)) : 0;
            planned[a.Id] = a.IsDebt
                ? Math.Min(minimum + Math.Max(0, a.TypedCents ?? 0), Math.Max(0, a.BalanceCents))
                : Math.Max(0, a.TypedCents ?? 0);
        }
        var mandatory = planned.Values.Sum();
        var over = Math.Max(0, mandatory - available);
        var left = Math.Max(0, available - mandatory);

        // The rest is the money left over, shared by the percentages.
        var percents = Percents(accounts, autoPercents);
        var (extra, unplaced) = ShareOut(left, accounts, percents, planned);

        var cardsOwe = accounts.Any(a => a.Kind == MoneyKind.Card && a.BalanceCents > 0);
        var result = accounts.Select(a =>
        {
            var (why, note) = Explain(a, planned[a.Id], extra[a.Id], left, cardsOwe);
            return new AccountAmount(a.Id, a.Name, a.Kind, a.TypedCents is null, planned[a.Id], extra[a.Id], why, note);
        }).ToList();
        return new MonthlyAmountsResult(result, available, left, over, unplaced, percents);
    }

    /// <summary>This month's amount in words, and a short note when savings waits for the cards.</summary>
    /// <param name="planned">What's planned for it before the money left over: its minimum or payment plus the extra you set, or what you typed.</param>
    /// <param name="extra">Its share of the money left over.</param>
    /// <param name="left">The money left over, all of it.</param>
    public static (string Why, string? Note) Explain(MoneyAccount a, long planned, long extra, long left, bool cardsOwe)
    {
        var plus = extra > 0 ? $", plus {Money(extra)} of the money left over" : "";
        if (a.IsDebt && a.BalanceCents <= 0) return ("Paid off.", null);
        if (a.TypedCents is not null && a.IsDebt)
        {
            // The minimum (or payment) is fixed; the extra is yours (DECISIONS.md 355).
            var minimum = Math.Min(Math.Max(0, a.MinimumCents), a.BalanceCents);
            var own = Math.Max(0, planned - minimum);
            var fixedPart = a.Kind == MoneyKind.Loan ? $"Its {Money(minimum)} payment" : $"The {Money(minimum)} minimum";
            if (minimum == 0) return ($"The {Money(own)} extra you set{plus}.", null);
            return (own > 0 ? $"{fixedPart} and the {Money(own)} extra you set{plus}." : $"{fixedPart}, with no extra set{plus}.", null);
        }
        if (a.TypedCents is not null)
            return (extra > 0 ? $"The {Money(planned)} you typed{plus}." : "The amount you typed.", null);
        return a.Kind switch
        {
            MoneyKind.Card => (planned > 0 ? $"The {Money(planned)} minimum{plus}." : extra > 0 ? $"{Money(extra)} of the money left over." : "Add its minimum payment.", null),
            MoneyKind.Loan => (planned > 0 ? $"Its {Money(planned)} payment{plus}." : extra > 0 ? $"{Money(extra)} of the money left over." : "Add its monthly payment.", null),
            _ when extra > 0 => ($"Its share of the money left over: {Money(extra)}.", null),
            _ when left == 0 => ("Nothing is left over this month after bills, spending and payments.", null),
            _ when cardsOwe => ("Your cards come first: savings starts once they're paid off.", "Waits for your cards"),
            _ => ("Nothing this month: the money left over goes to the others by your percentages.", null),
        };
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
    /// highest-APR loan. Both share only among accounts on Auto: one with an amount you set gets exactly that (DECISIONS.md
    /// 355; yours too since 409, so its percent goes to the others in proportion), unless every account has one.
    /// </summary>
    public static IReadOnlyList<AccountPercent> Percents(IReadOnlyList<MoneyAccount> accounts, bool auto)
    {
        var candidates = accounts.Where(a => !a.IsDebt || a.BalanceCents > 0).ToList();
        if (!auto)
        {
            var free = candidates.Where(a => a.TypedCents is null).ToList();
            var set = (free.Count > 0 ? free : candidates).Where(a => a.Percent > 0).ToList();
            if (set.Count > 0)
            {
                var whole = MoneySplit.Divide(100, set.Select(a => (long)a.Percent!.Value).ToList());
                return set.Select((a, i) => new AccountPercent(a.Id, (int)whole[i])).ToList();
            }
        }
        var onAuto = AutoPercents(candidates.Where(a => a.TypedCents is null).ToList());
        return onAuto.Count > 0 ? onAuto : AutoPercents(candidates);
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

    private static long Interest(long balanceCents, int aprBps) => balanceCents <= 0 ? 0 : Debt.DebtPayoff.MonthlyInterest(balanceCents, aprBps);
    private static string Money(long cents) => (cents / 100m).ToString("C", Us);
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
