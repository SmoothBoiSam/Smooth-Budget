using System.Globalization;
using SmoothBudget.Core.Transactions;

namespace SmoothBudget.Core.Budgeting;

public sealed record GeneratorCategory(Guid Id, string Name, CategoryType Type, CategoryPriority Priority, long CurrentLimitCents);

/// <param name="MonthlyCents">What was spent (or paid) in each history month, oldest first.</param>
/// <param name="Explanation">Why this number, in plain words (SPEC 6.1 step 7: every suggestion is explainable).</param>
public sealed record ProposedLimit(
    Guid CategoryId, string Name, CategoryType Type, long CurrentLimitCents, long MedianCents, long ProposedCents,
    string Explanation, IReadOnlyList<long> MonthlyCents, CategoryPriority Priority = CategoryPriority.Medium);

/// <summary>A detected bill or subscription filed in a category, at its current price per month (milestone 6).</summary>
/// <param name="Stopped">Canceled, or missed enough charges that it looks canceled: it no longer counts.</param>
/// <param name="LastDate">Its last charge; a stopped bill whose last charge came before the months planned from isn't in them.</param>
public sealed record CurrentBill(Guid CategoryId, string Name, long MonthlyCents, bool Stopped = false, DateOnly? LastDate = null);

/// <summary>
/// What the automatic budget feeds the generator (DECISIONS.md 135): this month's income from the Payday forecast instead of
/// a median, and limits you set yourself, which it never changes.
/// </summary>
public sealed record BudgetOverrides(long? IncomeCents = null, string? IncomeExplanation = null, IReadOnlyDictionary<Guid, long>? LockedLimits = null);

public sealed record BudgetProposal(
    int MonthsUsed,
    long IncomeCents,
    string IncomeExplanation,
    IReadOnlyList<long> MonthlyIncomeCents,
    IReadOnlyList<ProposedLimit> Categories,
    long AllocatedCents,
    // Income plus partner contributions, minus everything allocated.
    long UnallocatedCents,
    bool SpendsMoreThanIncome,
    int UncategorizedCount,
    // The partner's contributions, kept apart from the owner's income (median month).
    long PartnerCents = 0,
    IReadOnlyList<long>? MonthlyPartnerCents = null,
    // Every card's minimum payment this month (interest included), when the minimums are known: in a tight month the card
    // lines can drop to this and no lower (DECISIONS.md 226). Loan payments and amounts you typed are in it too (344).
    long? CardMinimumsCents = null,
    // Each card's, loan's and savings account's part of the month (DECISIONS.md 344).
    MonthlyAmountsResult? Amounts = null);

/// <summary>
/// Proposes a budget from the last few complete budget months (SPEC section 6.1):
/// <list type="number">
/// <item>Spending per category per month uses the same rules as the Budget screen (transfers excluded,
/// refunds netted, owner's share of splits).</item>
/// <item>The median month is used, so a one-off purchase doesn't skew it. Months with no spending count as $0.</item>
/// <item>Fixed bills: the current price of the bills found in them, or else the median of the months since the line's first
/// charge, the latest 3 counting double (DECISIONS.md 402), to the cent. Spending categories: the median rounded up to the whole dollar,
/// trimmed by <see cref="DiscretionaryTrimPercent"/>% for nice-to-have ones (low priority: eating out, shopping,
/// entertainment) while there's card debt. Debt payments and savings: the median paid.</item>
/// <item>Income is the median monthly income from paychecks and other deposits; partner contributions are a
/// separate median. What isn't allocated (income plus partner money, minus the plan) is shown
/// as an explicit remainder, never silently spread around.</item>
/// </list>
/// <para>
/// PLANNED (DECISIONS.md, "Planned: budget generator hookups by milestone"): later milestones replace parts
/// of this with better inputs: card minimums plus extra to the highest-APR card (5), detected recurring
/// bills (6), partner offsets and split shares with partner money removed from income (7), savings goals
/// (8), and the Payday forecast as income plus the shortfall adjustment (9). Each comes with its own test.
/// </para>
/// </summary>
public static class BudgetGenerator
{
    public const int MaxMonths = 6;
    public const int DiscretionaryTrimPercent = 10;
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static BudgetProposal Propose(
        IReadOnlyList<BudgetMonthRange> history,
        IReadOnlyList<GeneratorCategory> categories,
        IReadOnlyList<BudgetTransaction> transactions,
        bool hasCardDebt,
        IReadOnlyList<Debt.DebtInput>? cardDebts = null,
        IReadOnlyList<CurrentBill>? currentBills = null,
        long? fixedPartnerCents = null,
        MoneyPlan? money = null,
        BudgetOverrides? overrides = null)
    {
        var locked = overrides?.LockedLimits ?? new Dictionary<Guid, long>();
        var months = history.OrderBy(m => m.Start).TakeLast(MaxMonths).ToList();
        var n = months.Count;
        var calcCategories = categories.Select(c => new BudgetCategory(c.Id, c.Type, 0)).ToList();

        // Spending left on a card is still spending to plan for (DECISIONS.md 397). One-time expenses aren't (404): spending
        // and bill lines plan from the months without them. Card payment and savings lines count everything, or a card
        // payment for a one-time charge would look like paying extra on the card.
        var everything = months.Select(m => CategoryBreakdownCalculator.Calculate(m, calcCategories, transactions)
            .ToDictionary(l => l.CategoryId, l => l.SpentCents + l.CardKeptCents)).ToList();
        var usualOnly = transactions.Where(t => !t.OneTime).ToList();
        var withoutOneTime = usualOnly.Count == transactions.Count ? everything : months.Select(m => CategoryBreakdownCalculator.Calculate(m, calcCategories, usualOnly)
            .ToDictionary(l => l.CategoryId, l => l.SpentCents + l.CardKeptCents)).ToList();
        var spentByMonth = everything.Select((all, i) => all.ToDictionary(x => x.Key,
            x => categories.Any(c => c.Id == x.Key && c.Type is CategoryType.Variable or CategoryType.FixedBill) ? withoutOneTime[i][x.Key] : x.Value)).ToList();
        long OneTimeLeftOut(Guid id) => everything.Zip(spentByMonth).Sum(p => Math.Max(0, p.First[id] - p.Second[id]));

        var incomeByMonth = months.Select(m => transactions
            .Where(t => m.Contains(t.Date) && !t.IsTransfer && t.Kind == TransactionKind.Income && t.AmountCents < 0)
            .Sum(t => -t.AmountCents)).ToList();
        var income = overrides?.IncomeCents ?? Median(incomeByMonth);

        // Partner money is tracked on its own, not as the owner's income.
        var partnerByMonth = months.Select(m => transactions
            .Where(t => m.Contains(t.Date) && !t.IsTransfer && t.Kind == TransactionKind.PartnerContribution && t.AmountCents < 0)
            .Sum(t => -t.AmountCents)).ToList();
        // Milestone 7: with fixed contributions set up, partner money is exactly those (DECISIONS.md 97).
        var partner = fixedPartnerCents ?? Median(partnerByMonth);

        var proposals = categories.Select(c =>
        {
            var monthly = spentByMonth.Select(s => s[c.Id]).ToList();
            var median = Median(monthly);
            long proposed;
            string why;
            if (locked.TryGetValue(c.Id, out var mine))
            {
                proposed = mine;
                why = "You set this limit, so it stays as you set it.";
            }
            else if (CardInterest.IsInterestCategory(c.Name, c.Type) && (cardDebts is { Count: > 0 } || !hasCardDebt))
            {
                // DECISIONS.md 159: interest is a bill planned from what you owe now, not from what you spent.
                var expected = CardInterest.Expected(cardDebts ?? []);
                proposed = expected.Sum(x => x.Cents);
                why = proposed == 0
                    ? "None of your cards carries a balance at interest, so no interest is expected."
                    : "Expected from what you owe now: " + string.Join(" + ", expected.Where(x => x.Cents > 0)
                        .Select(x => $"{x.Card.Name} {Money(x.Card.BalanceCents)} at {x.Card.AprBps / 100m:0.##}% ≈ {Money(x.Cents)}")) + ".";
            }
            else if (CardInterest.IsInterestCategory(c.Name, c.Type) && n > 0)
            {
                proposed = median;
                why = $"Usually {Money(median)} a month (median of {Months(n)}). Add your cards' APRs on the Debt tab to plan it from your balances instead.";
            }
            else if (n == 0)
            {
                proposed = c.CurrentLimitCents;
                why = "No complete months of history yet; keeping the current limit.";
            }
            else if (c.Type == CategoryType.Variable)
            {
                var trim = c.Priority == CategoryPriority.Low && hasCardDebt;
                var basis = trim ? median * (100 - DiscretionaryTrimPercent) / 100 : median;
                proposed = RoundUpToDollar(basis);
                why = median == 0
                    ? $"No spending here in the last {Months(n)}."
                    : $"Your {n}-month median is {Money(median)}" + (trim ? $", trimmed {DiscretionaryTrimPercent}% while you have card debt." : ".");
            }
            else if (c.Type == CategoryType.FixedBill && (currentBills ?? []).Where(b => b.CategoryId == c.Id).ToList() is { Count: > 0 } found && found.All(b => b.Stopped))
            {
                // DECISIONS.md 174: every bill found here has stopped, so the usual amount no longer applies; what's left of
                // it (charges that aren't those bills) still does.
                // Only what's in the months planned from comes off (DECISIONS.md 406): a bill that stopped before them
                // was never part of the usual amount.
                var stopped = found.Where(b => b.LastDate is not { } last || n == 0 || last >= months[0].Start).Sum(b => b.MonthlyCents);
                var usual = BillUsual(monthly).Cents;
                proposed = RoundUpToDollar(Math.Max(0, usual - stopped));
                why = string.Join(" and ", found.Select(b => b.Name)) + (found.Count == 1 ? " has" : " have") + " stopped"
                      + (proposed == 0 ? ", so nothing is planned here."
                          : stopped == 0 ? $" since before the months this plans from, so it plans your usual {Money(usual)}."
                          : $", so {Money(proposed)} is planned: your usual {Money(usual)} less {Money(stopped)} for {(found.Count == 1 ? "it" : "them")}.");
            }
            else if (c.Type == CategoryType.FixedBill && (currentBills ?? []).Where(b => b.CategoryId == c.Id && !b.Stopped).ToList() is { Count: > 0 } bills)
            {
                // Milestone 6 (DECISIONS.md 95): the bill's current price, so a price increase is picked up right away.
                proposed = bills.Sum(b => b.MonthlyCents);
                why = "Current price: " + string.Join(" + ", bills.Select(b => $"{b.Name} {Money(b.MonthlyCents)}")) + " a month"
                      + (median != proposed ? $" (your {n}-month median was {Money(median)})." : ".");
            }
            else if (c.Type == CategoryType.FixedBill)
            {
                // DECISIONS.md 402 (replacing 400): a bill line with no bill found in it plans the median of the months
                // since its first charge, so a bill that only just started isn't planned at $0, with the latest 3 counting
                // double, so a new price weighs more than the old one.
                var (usual, since) = BillUsual(monthly);
                proposed = usual;
                why = usual == 0 ? $"Not paid in the last {Months(n)}."
                    : since == 1 ? $"Started last month at {Money(usual)}."
                    : $"Usually {Money(usual)} a month: the median of " + (since < n ? $"the {Months(since)} since it started" : $"the last {Months(n)}")
                      + (since > RecentCount ? $", the latest {RecentCount} counting double." : ".");
            }
            else
            {
                proposed = median;
                why = c.Type switch
                {
                    CategoryType.DebtPayment => median == 0 ? $"Nothing paid beyond your card purchases in the last {Months(n)}." : $"You paid a median of {Money(median)} a month beyond what you bought on the cards (the purchases already count in their categories).",
                    _ => median == 0 ? $"No transfers to savings in the last {Months(n)}." : $"You moved a median of {Money(median)} a month to savings.",
                };
            }
            if (!locked.ContainsKey(c.Id) && n > 0 && OneTimeLeftOut(c.Id) is > 0 and var oneTime)
                why += $" Leaves out {Money(oneTime)} of one-time expenses.";
            return new ProposedLimit(c.Id, c.Name, c.Type, c.CurrentLimitCents, median, proposed, why, monthly, c.Priority);
        }).ToList();

        // DECISIONS.md 344 (replacing 89 and 321): every card, loan and savings account has a monthly amount, one you typed
        // or Auto (a card's minimum, or enough to pay it off by its date; a loan's payment; a goal's pace once the cards are
        // paid off). What's left is set aside and shared by your percentages. The card line is the cards' and loans' part,
        // the savings line the savings accounts'. See MonthlyAmounts. Without a plan of accounts (the tests, and a household
        // with nothing set up), the cards are all Auto with the percentages on Auto: the minimums plus the rest to the
        // highest APR, as before.
        var cardCategory = proposals.FirstOrDefault(p => p.Type == CategoryType.DebtPayment && !locked.ContainsKey(p.CategoryId));
        var savingsCategory = money is null ? null : proposals.FirstOrDefault(p => p.Type == CategoryType.SavingsTransfer && !locked.ContainsKey(p.CategoryId));
        var plan = money ?? new MoneyPlan(months.Count > 0 ? months[^1].Start.AddMonths(1) : default,
            (cardDebts ?? []).Select(d => new MoneyAccount(d.Id, d.Name, MoneyKind.Card, d.BalanceCents, d.AprBps, d.MinimumCents)).ToList(), true);
        // A line you set yourself (or none at all) isn't the plan's to fill: its accounts sit this month out.
        var accounts = plan.Accounts.Where(a => a.IsDebt ? cardCategory is not null : savingsCategory is not null).ToList();
        var debtStep = cardCategory is not null && accounts.Any(a => a.IsDebt && a.BalanceCents > 0);
        long? cardMinimums = null;
        MonthlyAmountsResult? amounts = null;
        if ((n > 0 || overrides?.IncomeCents is not null) && (debtStep || savingsCategory is not null))
        {
            var owedCards = (cardDebts ?? []).Where(d => d.BalanceCents > 0).ToList();
            var allMinimums = accounts.Where(a => a.Kind == MoneyKind.Card).Sum(a => Math.Min(Math.Max(0, a.MinimumCents), Math.Max(0, a.BalanceCents)));
            // DECISIONS.md 172: a card's minimum payment includes the month's interest, and that interest already has its own
            // bill line (Card interest). Counting it in both would plan it twice, so the card line leaves it out; the payday
            // plan adds it back when it sends the payment to the card.
            var interestLine = proposals.FirstOrDefault(p => CardInterest.IsInterestCategory(p.Name, p.Type));
            var interestInMinimums = debtStep && interestLine is not null
                ? Math.Min(allMinimums, Math.Min(interestLine.ProposedCents, CardInterest.Expected(owedCards).Sum(x => x.Cents)))
                : 0;
            // With no card owed, the card line keeps what it had (its usual amount) and counts like any other line.
            var others = proposals.Where(p => p != savingsCategory && (p != cardCategory || !debtStep)).Sum(p => p.ProposedCents);
            amounts = MonthlyAmounts.Plan(income + partner - others + interestInMinimums, accounts, plan.AutoPercents);
            var byId = accounts.ToDictionary(a => a.Id);
            // In a tight month the card lines come down to this and no lower: minimums, loan payments and amounts you typed.
            if (debtStep)
                cardMinimums = amounts.Accounts.Where(a => a.Kind != MoneyKind.Savings)
                    .Sum(a => a.Auto ? Math.Min(Math.Max(0, byId[a.Id].MinimumCents), Math.Max(0, byId[a.Id].BalanceCents)) : a.PlannedCents);

            string Parts(IEnumerable<AccountAmount> list) => string.Join(", ", list.Where(a => a.TotalCents > 0).Select(a => $"{a.Name} {Money(a.TotalCents)}"));
            string SetAside(long cents) => cents > 0 ? $" That includes {Money(cents)} of the money left over, shared by your percentages." : "";
            if (debtStep)
            {
                var debts = amounts.Accounts.Where(a => a.Kind != MoneyKind.Savings).ToList();
                var line = Math.Max(0, amounts.DebtCents - interestInMinimums);
                var why = (line + interestInMinimums == 0 ? "Nothing to pay this month." : $"{Parts(debts)}.")
                          + (interestInMinimums > 0 ? $" {Money(interestInMinimums)} of the minimums is interest, already on the {interestLine!.Name} line, so it's left out here." : "")
                          + SetAside(debts.Sum(a => a.ExtraCents));
                proposals[proposals.IndexOf(cardCategory!)] = cardCategory! with { ProposedCents = line, Explanation = why };
            }
            if (savingsCategory is not null)
            {
                var saving = amounts.Accounts.Where(a => a.Kind == MoneyKind.Savings).ToList();
                var why = amounts.SavingsCents > 0 ? $"{Parts(saving)}.{SetAside(saving.Sum(a => a.ExtraCents))}"
                    : saving.Any(a => a.Note == "Waits for your cards") ? "Nothing this month: your cards come first, and savings starts once they're paid off."
                    : amounts.SetAsideCents == 0 ? "Nothing is left for savings this month after bills, spending and your cards."
                    : "Nothing planned for savings this month.";
                proposals[proposals.IndexOf(savingsCategory)] = savingsCategory with { ProposedCents = amounts.SavingsCents, Explanation = why };
            }
        }

        var allocated = proposals.Sum(p => p.ProposedCents);
        var uncategorized = transactions.Count(t => months.Any(m => m.Contains(t.Date))
            && TransactionRules.NeedsCategory(t.CategoryId is { } id && categories.Any(c => c.Id == id), t.IsTransfer, t.Kind, t.AmountCents));

        return new BudgetProposal(
            n, income,
            overrides?.IncomeExplanation ?? (n == 0 ? "No complete months of history yet." : $"Your median monthly income over {Months(n)}: paychecks and other deposits."),
            incomeByMonth, proposals, allocated, income + partner - allocated, allocated > income + partner, uncategorized,
            partner, partnerByMonth, cardMinimums, amounts);
    }

    /// <summary>The middle value; for an even count, the average of the two middle values rounded half up.</summary>
    public static long Median(IReadOnlyList<long> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        if (sorted.Count % 2 == 1) return sorted[mid];
        var sum = sorted[mid - 1] + sorted[mid];
        return sum >= 0 ? (sum + 1) / 2 : -((-sum + 1) / 2);
    }

    /// <summary>How many of the latest values count double in <see cref="RecentMedian"/> (DECISIONS.md 402).</summary>
    public const int RecentCount = 3;

    /// <summary>
    /// The median with the latest <see cref="RecentCount"/> values counting double, so recent ones weigh a bit more
    /// (DECISIONS.md 402). Oldest first.
    /// </summary>
    public static long RecentMedian(IReadOnlyList<long> oldestFirst) =>
        Median(oldestFirst.SelectMany((v, i) => i >= oldestFirst.Count - RecentCount ? new[] { v, v } : [v]).ToList());

    /// <summary>
    /// A bill line's usual month (DECISIONS.md 402): <see cref="RecentMedian"/> of the months since its first charge, so the
    /// months before a bill started don't count as $0. Also how many months that is.
    /// </summary>
    public static (long Cents, int Months) BillUsual(IReadOnlyList<long> monthly)
    {
        var first = monthly.ToList().FindIndex(x => x != 0);
        if (first < 0) return (0, monthly.Count);
        var since = monthly.Skip(first).ToList();
        return (RecentMedian(since), since.Count);
    }

    public static long RoundUpToDollar(long cents) => cents <= 0 ? 0 : (cents + 99) / 100 * 100;

    private static string Months(int n) => n == 1 ? "1 month" : $"{n} months";
    private static string Money(long cents) => (cents / 100m).ToString("C", Us);
}
