using SmoothBudget.Core.Budgeting;
using SmoothBudget.Core.Debt;

namespace SmoothBudget.Core.Tests;

/// <summary>Each month's money for cards, loans and savings (DECISIONS.md 344).</summary>
public class MonthlyAmountsTests
{
    private static readonly DateOnly Dec = new(2026, 12, 1);

    private static MoneyAccount Card(string name, long balance, int apr = 0, long minimum = 25_00, long? typed = null, DateOnly? by = null, int? percent = null) =>
        new(Guid.NewGuid(), name, MoneyKind.Card, balance, apr, minimum, typed, by, null, percent);

    private static MoneyAccount Savings(string name, long? typed = null, int? percent = null, params GoalNeed[] goals) =>
        new(Guid.NewGuid(), name, MoneyKind.Savings, 0, TypedCents: typed, Goals: goals, Percent: percent);

    [Fact]
    public void Typed_amounts_are_always_planned_even_beyond_the_months_money()
    {
        var visa = Card("Visa", 2_000_00, 2499, 60_00, typed: 500_00);
        var saving = Savings("Savings", typed: 300_00);
        var r = MonthlyAmounts.Plan(600_00, [visa, saving], Dec, autoPercents: true);
        Assert.Equal((500_00L, 300_00L), (r.Accounts[0].PlannedCents, r.Accounts[1].PlannedCents));
        Assert.Equal((200_00L, 0L), (r.OverCents, r.SetAsideCents));
        Assert.False(r.Accounts[0].Auto);
    }

    [Fact]
    public void A_typed_amount_below_the_minimum_plans_the_minimum()
    {
        var r = MonthlyAmounts.Plan(1_000_00, [Card("Visa", 2_000_00, 2499, 60_00, typed: 10_00)], Dec, true);
        Assert.Equal(60_00, r.Accounts[0].PlannedCents);
        Assert.Equal("You typed $10.00; the minimum is $60.00, so that's planned.", r.Accounts[0].Why);
    }

    [Fact]
    public void Auto_pays_a_card_off_by_its_date_and_says_when_it_moves()
    {
        var card = Card("Store", 1_200_00, by: new DateOnly(2027, 12, 1));
        var r = MonthlyAmounts.Plan(1_000_00, [card], Dec, true);
        // 12 payments, December through November: $100 a month.
        Assert.Equal(100_00, r.Accounts[0].PlannedCents);
        Assert.Equal("Pays it off by Dec 2027 at 0% APR.", r.Accounts[0].Why);
        Assert.Null(r.Accounts[0].Note);

        var short_ = MonthlyAmounts.Plan(50_00, [card], Dec, true);
        Assert.Equal((50_00L, 100_00L), (short_.Accounts[0].PlannedCents, short_.Accounts[0].WantedCents));
        Assert.Equal("Payoff moves to Dec 2028", short_.Accounts[0].Note);
    }

    [Fact]
    public void Savings_wait_while_a_card_carries_a_balance()
    {
        var card = Card("Visa", 500_00, 2000);
        var saving = Savings("Savings", goals: new GoalNeed("Rainy day", 600_00, null, true));
        var r = MonthlyAmounts.Plan(1_000_00, [card, saving], Dec, true);
        Assert.Equal((0L, 100_00L, "Waits for your cards"), (r.Accounts[1].PlannedCents, r.Accounts[1].WantedCents, r.Accounts[1].Note));
        // The rest is set aside: the card takes what pays it off ($500 + $8.33 interest − the $25 minimum), savings the rest.
        Assert.Equal(975_00, r.SetAsideCents);
        Assert.Equal((483_33L, 491_67L, 0L), (r.Accounts[0].ExtraCents, r.Accounts[1].ExtraCents, r.UnplacedCents));
    }

    [Fact]
    public void With_no_card_owed_the_rainy_day_fund_goes_first_then_goals_by_their_dates()
    {
        var car = Savings("Car", goals: new GoalNeed("New car", 1_200_00, new DateOnly(2027, 5, 1), false));
        var rainy = Savings("Rainy day", goals: new GoalNeed("Rainy day", 600_00, null, true));
        var r = MonthlyAmounts.Plan(250_00, [car, rainy, Card("Paid", 0)], Dec, true);
        // Rainy day: $600 over 6 months. Car: $1,200 over December through May, $200 a month, but only $150 is left.
        Assert.Equal((100_00L, 150_00L, 200_00L), (r.Accounts[1].PlannedCents, r.Accounts[0].PlannedCents, r.Accounts[0].WantedCents));
        Assert.Equal("Goal moves to Jul 2027", r.Accounts[0].Note);
        Assert.Equal("New car: $200.00 a month to reach it by May 2027.", r.Accounts[0].Why);
        Assert.Equal(0, r.SetAsideCents);
    }

    [Fact]
    public void Savings_with_no_goal_get_nothing_planned()
    {
        var r = MonthlyAmounts.Plan(100_00, [Savings("Savings")], Dec, true);
        Assert.Equal((0L, "No goal here, so nothing is planned."), (r.Accounts[0].PlannedCents, r.Accounts[0].Why));
        Assert.Equal(100_00, r.Accounts[0].ExtraCents);
    }

    [Fact]
    public void A_paid_off_cards_percent_is_shared_by_the_others()
    {
        var paid = Card("Paid", 0, percent: 50);
        var visa = Card("Visa", 1_000_00, 2499, percent: 30);
        var saving = Savings("Savings", percent: 20);
        var p = MonthlyAmounts.Percents([paid, visa, saving], auto: false);
        Assert.Equal([(visa.Id, 60), (saving.Id, 40)], p.Select(x => (x.Id, x.Percent)));
    }

    [Fact]
    public void Auto_percents_go_to_the_highest_APR_card()
    {
        var low = Card("Low", 1_000_00, 999);
        var high = Card("High", 100_00, 2999);
        Assert.Equal(high.Id, MonthlyAmounts.Percents([low, high, Savings("Savings")], auto: true).Single().Id);
    }

    [Fact]
    public void What_a_card_cant_take_goes_to_savings()
    {
        var card = Card("Store", 50_00, percent: 100);
        var saving = Savings("Savings");
        var (parts, unplaced) = MonthlyAmounts.ShareOut(200_00, [card, saving], MonthlyAmounts.Percents([card, saving], false));
        Assert.Equal((50_00L, 150_00L, 0L), (parts[card.Id], parts[saving.Id], unplaced));
    }

    [Fact]
    public void Payoff_payment_matches_amortization()
    {
        // $1,000 at 12% over 12 months is $88.85 a month (standard amortization table).
        Assert.Equal(88_85, MonthlyAmounts.PayoffPayment(1_000_00, 1200, 12));
        Assert.Equal(12, MonthlyAmounts.PaidOffIn(1_000_00, 1200, 88_85));
        Assert.Null(MonthlyAmounts.PaidOffIn(1_000_00, 2400, 20_00));
    }

    [Fact]
    public void Shares_split_the_extra_by_weight_until_a_debt_is_gone()
    {
        DebtInput a = new(Guid.NewGuid(), "A", 300_00, 0, 0), b = new(Guid.NewGuid(), "B", 300_00, 0, 0);
        var r = DebtPayoff.SimulateShares([a, b], 100_00, new Dictionary<Guid, long> { [a.Id] = 3, [b.Id] = 1 });
        // $75 and $25 a month: A is gone in month 4, then B gets all $100 and is gone in month 6.
        Assert.Equal((4, 6, 6), (r.Debts[0].PaidOffInMonth!.Value, r.Debts[1].PaidOffInMonth!.Value, r.Months));
    }
}
