using SmoothBudget.Core.Budgeting;
using SmoothBudget.Core.Transactions;

namespace SmoothBudget.Core.Tests;

public class MonthCloseCalculatorTests
{
    private static readonly BudgetMonthRange Nov = new BudgetMonthCalendar().MonthOf(2026, 11);
    private static readonly Guid Groceries = Guid.NewGuid(), EatingOut = Guid.NewGuid(), Rent = Guid.NewGuid();
    private static readonly BudgetCategory[] Cats =
    [
        new(Groceries, CategoryType.Variable, 450_00),
        new(EatingOut, CategoryType.Variable, 150_00),
        new(Rent, CategoryType.FixedBill, 1_650_00),
    ];

    private static BudgetTransaction T(Guid c, long cents, int day = 10) => new(c, new DateOnly(2026, 11, day), cents);

    [Fact]
    public void Underspending_becomes_a_surplus_and_nothing_carries()
    {
        var r = MonthCloseCalculator.Close(Nov, Cats, [T(Groceries, 400_00), T(EatingOut, 100_00), T(Rent, 1_650_00)], 0);
        Assert.Equal((100_00L, 0L, 100_00L, 100_00L, 0L), (r.TotalUnspentCents, r.TotalOverspentCents, r.ClosingNetCents, r.SurplusCents, r.DeficitCents));
    }

    [Fact]
    public void Overspending_one_category_is_netted_against_underspending_in_another()
    {
        // Groceries 50 under, eating out 80 over: net 30 over -> carries.
        var r = MonthCloseCalculator.Close(Nov, Cats, [T(Groceries, 400_00), T(EatingOut, 230_00)], 0);
        Assert.Equal((50_00L, 80_00L, -30_00L, 0L, 30_00L), (r.TotalUnspentCents, r.TotalOverspentCents, r.ClosingNetCents, r.SurplusCents, r.DeficitCents));
        Assert.Equal(-80_00, r.Categories.Single(c => c.CategoryId == EatingOut).RemainingCents); // each category keeps its own over/under
    }

    [Fact]
    public void A_deficit_carried_in_is_paid_back_before_anything_is_a_surplus()
    {
        // 100 under this month, but 42.50 came in as a deficit: only 57.50 is truly left over.
        var r = MonthCloseCalculator.Close(Nov, Cats, [T(Groceries, 400_00), T(EatingOut, 100_00)], 42_50);
        Assert.Equal((57_50L, 0L), (r.SurplusCents, r.DeficitCents));

        var worse = MonthCloseCalculator.Close(Nov, Cats, [T(Groceries, 450_00), T(EatingOut, 150_00)], 42_50);
        Assert.Equal((0L, 42_50L), (worse.SurplusCents, worse.DeficitCents)); // an even month keeps the debt
    }

    [Fact]
    public void Closing_net_equals_the_final_left_to_spend()
    {
        BudgetTransaction[] txns = [T(Groceries, 419_52), T(EatingOut, 172_35)];
        var close = MonthCloseCalculator.Close(Nov, Cats, txns, 42_50);
        var lts = LeftToSpendCalculator.Calculate(Nov, Nov.End, Cats, txns, 42_50);
        Assert.Equal(lts.LeftToSpendCents, close.ClosingNetCents);
    }

    [Fact]
    public void The_sweep_never_sends_money_that_isnt_there()
    {
        // DECISIONS.md 177-178: 100 under, but $30 is still unfiled and rent came in 40 over a plan that used all
        // 2,250 coming in. Only 30 is truly left over, and the close still equals the final Left to Spend.
        BudgetTransaction[] txns = [T(Groceries, 400_00), T(EatingOut, 100_00), T(Rent, 1_690_00), new(null, new DateOnly(2026, 11, 12), 30_00)];
        var r = MonthCloseCalculator.Close(Nov, Cats, txns, 0, moneyInCents: 2_250_00);
        Assert.Equal((30_00L, 0L), (r.SurplusCents, r.DeficitCents));
        Assert.Equal(LeftToSpendCalculator.Calculate(Nov, Nov.End, Cats, txns, 0, moneyInCents: 2_250_00).LeftToSpendCents, r.ClosingNetCents);
    }

    [Fact]
    public void Bills_debt_and_savings_never_affect_the_close()
    {
        var r = MonthCloseCalculator.Close(Nov, Cats, [T(Rent, 1_700_00)], 0);
        Assert.Equal(600_00, r.SurplusCents);
    }
}

public class SweepPlannerTests
{
    // DECISIONS.md 344: a closed month's leftover is shared by the extra money's percentages.
    private static readonly MoneyAccount Visa = new(Guid.NewGuid(), "Demo Visa", MoneyKind.Card, 2_000_00, 2499, 60_00);
    private static readonly MoneyAccount Store = new(Guid.NewGuid(), "Demo Store", MoneyKind.Card, 50_00, 1999, 25_00);
    private static readonly MoneyAccount Saving = new(Guid.NewGuid(), "Demo Savings", MoneyKind.Savings, 250_00);

    [Fact]
    public void Auto_sends_everything_to_the_highest_APR_card()
    {
        var items = SweepPlanner.Plan(119_03, [Visa, Store, Saving], MonthlyAmounts.Percents([Visa, Store, Saving], auto: true));
        Assert.Equal((SweepKind.Debt, 119_03L, "Demo Visa"), (items.Single().Kind, items.Single().AmountCents, items.Single().Destination));
    }

    [Fact]
    public void Your_percentages_share_it_and_the_odd_cent_goes_to_the_first()
    {
        var accounts = new[] { Visa with { Percent = 75 }, Saving with { Percent = 25 } };
        var items = SweepPlanner.Plan(100_01, accounts, MonthlyAmounts.Percents(accounts, auto: false));
        Assert.Equal(25_00, items.Single(i => i.Kind == SweepKind.Savings).AmountCents);
        Assert.Equal(75_01, items.Single(i => i.Kind == SweepKind.Debt).AmountCents);
    }

    [Fact]
    public void No_card_gets_more_than_it_owes()
    {
        // The store card owes $50 (plus a month's interest): the rest of its half goes to the Visa.
        var accounts = new[] { Store with { Percent = 50 }, Visa with { Percent = 50 } };
        var items = SweepPlanner.Plan(200_00, accounts, MonthlyAmounts.Percents(accounts, auto: false));
        Assert.Equal((50_83L, 149_17L), (items.Single(i => i.Destination == "Demo Store").AmountCents, items.Single(i => i.Destination == "Demo Visa").AmountCents));
    }

    [Fact]
    public void Nowhere_to_send_it_falls_back()
    {
        Assert.Equal((SweepKind.Savings, "Savings"), (SweepPlanner.Plan(10_00, [], [], "Savings").Single().Kind, SweepPlanner.Plan(10_00, [], [], "Savings").Single().Destination));
        Assert.Equal("debt or savings", SweepPlanner.Plan(10_00, [], []).Single().Destination);
    }

    [Fact]
    public void No_surplus_no_items()
    {
        Assert.Empty(SweepPlanner.Plan(0, [Visa], MonthlyAmounts.Percents([Visa], true)));
    }
}

public class BudgetGeneratorTests
{
    private static readonly BudgetMonthCalendar Cal = new();
    private static readonly BudgetMonthRange[] ThreeMonths = [Cal.MonthOf(2026, 8), Cal.MonthOf(2026, 9), Cal.MonthOf(2026, 10)];
    private static readonly Guid Groceries = Guid.NewGuid(), EatingOut = Guid.NewGuid(), Rent = Guid.NewGuid(), Card = Guid.NewGuid(), Savings = Guid.NewGuid();

    private static readonly GeneratorCategory[] Cats =
    [
        new(Groceries, "Groceries", CategoryType.Variable, CategoryPriority.Medium, 400_00),
        new(EatingOut, "Eating out", CategoryType.Variable, CategoryPriority.Low, 150_00),
        new(Rent, "Rent", CategoryType.FixedBill, CategoryPriority.Medium, 1_650_00),
        new(Card, "Credit card payment", CategoryType.DebtPayment, CategoryPriority.Medium, 300_00),
        new(Savings, "Rainy-day fund", CategoryType.SavingsTransfer, CategoryPriority.Medium, 100_00),
    ];

    private static BudgetTransaction In(BudgetMonthRange m, Guid? cat, long cents, bool transfer = false, TransactionKind kind = TransactionKind.Purchase) =>
        new(cat, m.Start.AddDays(3), cents, transfer, false, 1m, kind);

    private static List<BudgetTransaction> History(bool oneOffSplurge = false)
    {
        var t = new List<BudgetTransaction>();
        long[] groceries = [410_25, 455_10, 438_00];
        long[] eating = [120_00, oneOffSplurge ? 600_00 : 180_00, 150_40];
        for (var i = 0; i < 3; i++)
        {
            var m = ThreeMonths[i];
            t.Add(In(m, Groceries, groceries[i]));
            t.Add(In(m, EatingOut, eating[i]));
            t.Add(In(m, Rent, 1_650_00));
            t.Add(In(m, Card, 300_00 + i * 50_00, transfer: true)); // 300, 350, 400
            t.Add(In(m, Savings, 100_00, transfer: true));
            t.Add(In(m, null, -1_700_86, kind: TransactionKind.Income));
            t.Add(In(m, null, -800_00, kind: TransactionKind.Income));
            t.Add(In(m, null, -760_00 - i * 100_00, kind: TransactionKind.Income)); // totals 3260.86, 3360.86, 3460.86
        }
        return t;
    }

    [Fact]
    public void Proposes_medians_with_explanations()
    {
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: false);

        Assert.Equal(3, p.MonthsUsed);
        var g = p.Categories.Single(c => c.CategoryId == Groceries);
        Assert.Equal((438_00L, 438_00L), (g.MedianCents, g.ProposedCents));
        Assert.Equal("Your 3-month median is $438.00.", g.Explanation);
        Assert.Equal([410_25, 455_10, 438_00], g.MonthlyCents);

        Assert.Equal(1_650_00, p.Categories.Single(c => c.CategoryId == Rent).ProposedCents);
        Assert.Equal(350_00, p.Categories.Single(c => c.CategoryId == Card).ProposedCents); // card payments count toward the debt category
        Assert.Equal(100_00, p.Categories.Single(c => c.CategoryId == Savings).ProposedCents);
    }

    [Fact]
    public void A_bill_line_plans_the_median_since_it_started_with_recent_months_counting_double()
    {
        // DECISIONS.md 402, made-up bills over six months: one that started two months ago isn't planned at $0, a price
        // that went up halfway through plans the new price (the latest 3 months count double), and one that stopped
        // three months ago plans $0, its empty recent months counting double.
        var six = Enumerable.Range(5, 6).Select(m => Cal.MonthOf(2026, m)).ToArray();
        Guid hosting = Guid.NewGuid(), gym = Guid.NewGuid(), parking = Guid.NewGuid(), water = Guid.NewGuid();
        var cats = new GeneratorCategory[]
        {
            new(hosting, "Hosting", CategoryType.FixedBill, CategoryPriority.Medium, 0),
            new(gym, "Gym", CategoryType.FixedBill, CategoryPriority.Medium, 10_00),
            new(parking, "Parking", CategoryType.FixedBill, CategoryPriority.Medium, 10_00),
            new(water, "Water", CategoryType.FixedBill, CategoryPriority.Medium, 0),
        };
        var t = new List<BudgetTransaction>();
        void Pay(Guid cat, params long[] cents) { for (var i = 0; i < 6; i++) if (cents[i] != 0) t.Add(In(six[i], cat, cents[i])); }
        Pay(hosting, 0, 0, 0, 0, 13_33, 13_33);
        Pay(gym, 10_00, 10_00, 10_00, 40_00, 40_00, 40_00);
        Pay(parking, 10_00, 10_00, 10_00, 0, 0, 0);
        Pay(water, 0, 0, 0, 0, 0, 0);
        var p = BudgetGenerator.Propose(six, cats, t, hasCardDebt: false);
        ProposedLimit L(Guid id) => p.Categories.Single(c => c.CategoryId == id);
        Assert.Equal((13_33L, "Usually $13.33 a month: the median of the 2 months since it started."), (L(hosting).ProposedCents, L(hosting).Explanation));
        Assert.Equal((40_00L, "Usually $40.00 a month: the median of the last 6 months, the latest 3 counting double."), (L(gym).ProposedCents, L(gym).Explanation));
        Assert.Equal(25_00L, L(gym).MedianCents); // the plain median, for comparison
        Assert.Equal(0L, L(parking).ProposedCents); // 10, 10, 10, then 0 six times
        Assert.Equal((0L, "Not paid in the last 6 months."), (L(water).ProposedCents, L(water).Explanation));
        Assert.Equal(13_33L, BudgetGenerator.BillUsual([0, 0, 0, 0, 0, 13_33]).Cents);
    }

    [Fact]
    public void A_one_time_expense_is_left_out_of_the_plan()
    {
        // DECISIONS.md 404, made-up amounts: a $600 vet visit marked one-time doesn't count toward the months the line is
        // planned from. Unmarked, it makes its month the highest and lifts the median.
        var three = Enumerable.Range(9, 3).Select(m => Cal.MonthOf(2026, m)).ToArray();
        var pets = Guid.NewGuid();
        var cats = new GeneratorCategory[] { new(pets, "Pets", CategoryType.Variable, CategoryPriority.Medium, 0) };
        List<BudgetTransaction> Spending(bool oneTime) =>
            [In(three[0], pets, 100_00), In(three[1], pets, 120_00), In(three[2], pets, 90_00), In(three[2], pets, 600_00) with { OneTime = oneTime }];
        ProposedLimit Plan(bool oneTime) => BudgetGenerator.Propose(three, cats, Spending(oneTime), hasCardDebt: false).Categories.Single();
        Assert.Equal(120_00L, Plan(oneTime: false).ProposedCents); // 100, 120, 690
        Assert.Equal((100_00L, "Your 3-month median is $100.00. Leaves out $600.00 of one-time expenses."), (Plan(oneTime: true).ProposedCents, Plan(oneTime: true).Explanation));
        Assert.Equal([100_00L, 120_00, 90_00], Plan(oneTime: true).MonthlyCents);
    }

    [Fact]
    public void A_one_off_splurge_does_not_inflate_the_suggestion()
    {
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, History(oneOffSplurge: true), hasCardDebt: false);
        Assert.Equal(151_00, p.Categories.Single(c => c.CategoryId == EatingOut).ProposedCents); // median 150.40, rounded up to the dollar
    }

    [Fact]
    public void Discretionary_categories_are_trimmed_while_there_is_card_debt()
    {
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: true);
        var e = p.Categories.Single(c => c.CategoryId == EatingOut);
        Assert.Equal(136_00, e.ProposedCents); // 150.40 * 90% = 135.36 -> $136
        Assert.Contains("trimmed 10% while you have card debt", e.Explanation);
        Assert.Equal(438_00, p.Categories.Single(c => c.CategoryId == Groceries).ProposedCents); // not discretionary
    }

    [Fact]
    public void Income_is_the_median_month_and_the_remainder_is_explicit()
    {
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: false);
        Assert.Equal(3_360_86, p.IncomeCents);
        Assert.Equal(438_00 + 151_00 + 1_650_00 + 350_00 + 100_00, p.AllocatedCents);
        Assert.Equal(p.IncomeCents - p.AllocatedCents, p.UnallocatedCents);
        Assert.False(p.SpendsMoreThanIncome);
    }

    [Fact]
    public void With_known_cards_debt_is_the_minimums_plus_whats_left_to_the_highest_APR()
    {
        var visa = new SmoothBudget.Core.Debt.DebtInput(Guid.NewGuid(), "Visa", 2_000_00, 2499, 60_00);
        var mc = new SmoothBudget.Core.Debt.DebtInput(Guid.NewGuid(), "Mastercard", 800_00, 1999, 35_00);
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: true, cardDebts: [mc, visa]);

        // Everything else: groceries 438 + eating out 136 (trimmed) + rent 1,650 + savings 100 = 2,324.00.
        // Income 3,360.86 − 2,324.00 − minimums 95.00 = 941.86 extra.
        var card = p.Categories.Single(c => c.CategoryId == Card);
        Assert.Equal(95_00 + 941_86, card.ProposedCents);
        Assert.Equal("Mastercard $35.00, Visa $1,001.86. That includes $941.86 of the money left over, shared by your percentages.", card.Explanation);
        Assert.Equal(0, p.UnallocatedCents);
    }

    [Fact]
    public void A_bill_whose_price_rose_is_proposed_at_the_new_price()
    {
        // Rent was $1,650 for three months; the detected bill says it's $1,700 now.
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: false, currentBills: [new CurrentBill(Rent, "Maple Court", 1_700_00)]);
        var rent = p.Categories.Single(c => c.CategoryId == Rent);
        Assert.Equal((1_650_00L, 1_700_00L), (rent.MedianCents, rent.ProposedCents));
        Assert.Equal("Current price: Maple Court $1,700.00 a month (your 3-month median was $1,650.00).", rent.Explanation);
    }

    [Fact]
    public void A_bill_that_stopped_is_no_longer_planned()
    {
        // DECISIONS.md 174: rent was $1,650 a month and that bill has stopped, so the line drops to what's left of the usual.
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: false, currentBills: [new CurrentBill(Rent, "Maple Court", 1_650_00, Stopped: true)]);
        var rent = p.Categories.Single(c => c.CategoryId == Rent);
        Assert.Equal(0, rent.ProposedCents);
        Assert.Equal("Maple Court has stopped, so nothing is planned here.", rent.Explanation);

        // A stopped bill next to one still running: only the running one counts.
        var both = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: false,
            currentBills: [new CurrentBill(Rent, "Maple Court", 1_650_00, Stopped: true), new CurrentBill(Rent, "Oak Street", 1_500_00)]);
        Assert.Equal(1_500_00, both.Categories.Single(c => c.CategoryId == Rent).ProposedCents);

        // DECISIONS.md 406: one that stopped before the months planned from was never in the usual, so nothing comes off.
        var long_ago = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: false,
            currentBills: [new CurrentBill(Rent, "Old Place", 900_00, Stopped: true, LastDate: ThreeMonths[0].Start.AddMonths(-4))]);
        var r = long_ago.Categories.Single(c => c.CategoryId == Rent);
        Assert.Equal((1_650_00L, "Old Place has stopped since before the months this plans from, so it plans your usual $1,650.00."), (r.ProposedCents, r.Explanation));
    }

    // DECISIONS.md 344: what's left is shared by your percentages. Everything else: groceries 438 + eating out 136 (trimmed)
    // + rent 1,650 = 2,224.00; income 3,360.86 − 2,224.00 − Visa minimum 60.00 = 1,076.86 left.
    private static readonly SmoothBudget.Core.Debt.DebtInput Visa = new(Guid.NewGuid(), "Visa", 2_000_00, 2499, 60_00);
    private static readonly Guid SavingsAccount = Guid.NewGuid();
    private static MoneyPlan Plan(int savingsPercent, bool card = true, bool auto = false) => new(new DateOnly(2026, 12, 1),
        [.. card ? [new MoneyAccount(Visa.Id, "Visa", MoneyKind.Card, Visa.BalanceCents, Visa.AprBps, Visa.MinimumCents, Percent: 100 - savingsPercent)] : Array.Empty<MoneyAccount>(),
         new MoneyAccount(SavingsAccount, "Test Savings", MoneyKind.Savings, 500_00, Percent: savingsPercent)], auto);

    [Fact]
    public void Whats_left_after_the_minimums_is_shared_by_your_percentages()
    {
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: true, cardDebts: [Visa], money: Plan(10));
        var savings = p.Categories.Single(c => c.CategoryId == Savings);
        var card = p.Categories.Single(c => c.CategoryId == Card);
        // 10% of 1,076.86 is 107.686: savings gets 107.68 and the card (listed first) the odd cent.
        Assert.Equal((107_68L, 60_00L + 969_18L), (savings.ProposedCents, card.ProposedCents));
        Assert.Equal("Test Savings $107.68. That includes $107.68 of the money left over, shared by your percentages.", savings.Explanation);
        Assert.Equal("Visa $1,029.18. That includes $969.18 of the money left over, shared by your percentages.", card.Explanation);
        Assert.Equal(0, p.UnallocatedCents);
    }

    [Theory]
    [InlineData(0, 0L, 1_076_86L)]
    [InlineData(100, 1_076_86L, 0L)]
    public void All_to_debt_or_all_to_savings_are_percentages_too(int percent, long toSavings, long extra)
    {
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: true, cardDebts: [Visa], money: Plan(percent));
        Assert.Equal((toSavings, 60_00L + extra), (p.Categories.Single(c => c.CategoryId == Savings).ProposedCents, p.Categories.Single(c => c.CategoryId == Card).ProposedCents));
    }

    [Fact]
    public void Without_card_debt_everything_left_goes_to_savings()
    {
        // No card debt: eating out isn't trimmed (151) and the card line keeps its median (350), so
        // 3,360.86 − (438 + 151 + 1,650 + 350) = 771.86 left, all of it to savings.
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, History(), hasCardDebt: false, money: Plan(10, card: false, auto: true));
        Assert.Equal(771_86, p.Categories.Single(c => c.CategoryId == Savings).ProposedCents);
        Assert.Equal(0, p.UnallocatedCents);
    }

    [Fact]
    public void When_nothing_is_left_the_debt_proposal_is_just_the_minimums()
    {
        var visa = new SmoothBudget.Core.Debt.DebtInput(Guid.NewGuid(), "Visa", 2_000_00, 2499, 60_00);
        var lowIncome = History().Where(t => t.Kind != TransactionKind.Income).ToList();
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, lowIncome, hasCardDebt: true, cardDebts: [visa]);
        Assert.Equal(60_00, p.Categories.Single(c => c.CategoryId == Card).ProposedCents);
        Assert.True(p.SpendsMoreThanIncome);
    }

    [Fact]
    public void Warns_when_the_budget_spends_more_than_income()
    {
        var lowIncome = History().Where(t => t.Kind != TransactionKind.Income).ToList();
        var p = BudgetGenerator.Propose(ThreeMonths, Cats, lowIncome, hasCardDebt: false);
        Assert.True(p.SpendsMoreThanIncome);
        Assert.True(p.UnallocatedCents < 0);
    }

    [Fact]
    public void Uncategorized_purchases_in_the_history_are_counted_so_the_user_can_fix_them()
    {
        var t = History();
        t.Add(In(ThreeMonths[1], null, 25_00));
        Assert.Equal(1, BudgetGenerator.Propose(ThreeMonths, Cats, t, false).UncategorizedCount);
    }

    [Fact]
    public void Without_history_current_limits_are_kept()
    {
        var p = BudgetGenerator.Propose([], Cats, [], false);
        Assert.Equal(0, p.MonthsUsed);
        Assert.All(p.Categories, c => Assert.Equal(c.CurrentLimitCents, c.ProposedCents));
    }

    [Theory]
    [InlineData(new long[] { 3, 1, 2 }, 2)]
    [InlineData(new long[] { 1, 2, 3, 4 }, 3)] // 2.5 rounds half up
    [InlineData(new long[] { 0, 0, 100 }, 0)]
    [InlineData(new long[] { }, 0)]
    public void Median(long[] values, long expected)
    {
        Assert.Equal(expected, BudgetGenerator.Median(values));
    }
}
