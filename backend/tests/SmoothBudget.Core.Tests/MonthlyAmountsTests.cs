using SmoothBudget.Core.Budgeting;
using SmoothBudget.Core.Debt;

namespace SmoothBudget.Core.Tests;

/// <summary>Each month's money for cards, loans and savings (DECISIONS.md 344, 349).</summary>
public class MonthlyAmountsTests
{
    private static MoneyAccount Card(string name, long balance, int apr = 0, long minimum = 25_00, long? typed = null, int? percent = null) =>
        new(Guid.NewGuid(), name, MoneyKind.Card, balance, apr, minimum, typed, null, percent);

    private static MoneyAccount Savings(string name, long? typed = null, int? percent = null, params GoalNeed[] goals) =>
        new(Guid.NewGuid(), name, MoneyKind.Savings, 0, TypedCents: typed, Goals: goals, Percent: percent);

    [Fact]
    public void Typed_amounts_are_always_planned_even_beyond_the_months_money()
    {
        var visa = Card("Visa", 2_000_00, 2499, 60_00, typed: 500_00);
        var saving = Savings("Savings", typed: 300_00);
        var r = MonthlyAmounts.Plan(600_00, [visa, saving], autoPercents: true);
        Assert.Equal((500_00L, 300_00L), (r.Accounts[0].PlannedCents, r.Accounts[1].PlannedCents));
        Assert.Equal((200_00L, 0L), (r.OverCents, r.SetAsideCents));
        Assert.False(r.Accounts[0].Auto);
    }

    [Fact]
    public void A_typed_amount_below_the_minimum_plans_the_minimum()
    {
        var r = MonthlyAmounts.Plan(1_000_00, [Card("Visa", 2_000_00, 2499, 60_00, typed: 10_00)], true);
        Assert.Equal(60_00, r.Accounts[0].PlannedCents);
        Assert.Equal("You typed $10.00; the minimum is $60.00, so that's planned, plus $940.00 of the money left over.", r.Accounts[0].Why);
    }

    [Fact]
    public void Auto_is_the_minimum_plus_a_share_of_the_money_left_over()
    {
        var visa = Card("Visa", 2_000_00, 2499, 115_00);
        var store = Card("Store", 500_00, 1999, 40_00);
        var r = MonthlyAmounts.Plan(400_00, [visa, store], true);
        // $400 less the two minimums leaves $245, all to the highest APR.
        Assert.Equal((115_00L, 245_00L, 360_00L), (r.Accounts[0].PlannedCents, r.Accounts[0].ExtraCents, r.Accounts[0].TotalCents));
        Assert.Equal("The $115.00 minimum, plus $245.00 of the money left over.", r.Accounts[0].Why);
        Assert.Equal((40_00L, "The $40.00 minimum."), (r.Accounts[1].TotalCents, r.Accounts[1].Why));

        // Less money, less extra: nothing is planned beyond what the month has.
        var tight = MonthlyAmounts.Plan(100_00, [visa, store], true);
        Assert.Equal((0L, 55_00L, 0L), (tight.SetAsideCents, tight.OverCents, tight.Accounts[0].ExtraCents));
    }

    [Fact]
    public void Savings_wait_while_a_card_carries_a_balance()
    {
        var card = Card("Visa", 500_00, 2000);
        var saving = Savings("Savings", goals: new GoalNeed("Rainy day", 600_00));
        var r = MonthlyAmounts.Plan(400_00, [card, saving], true);
        Assert.Equal((0L, "Waits for your cards"), (r.Accounts[1].TotalCents, r.Accounts[1].Note));
        Assert.Equal(375_00, r.Accounts[0].ExtraCents);

        // More than the card can take: it takes what pays it off, and savings gets the rest.
        r = MonthlyAmounts.Plan(1_000_00, [card, saving], true);
        // The rest is set aside: the card takes what pays it off ($500 + $8.33 interest − the $25 minimum), savings the rest.
        Assert.Equal(975_00, r.SetAsideCents);
        Assert.Equal((483_33L, 491_67L, 0L), (r.Accounts[0].ExtraCents, r.Accounts[1].ExtraCents, r.UnplacedCents));
    }

    [Fact]
    public void With_no_card_owed_savings_share_the_money_left_over_by_what_their_goals_need()
    {
        var car = Savings("Car", goals: new GoalNeed("New car", 900_00));
        var rainy = Savings("Rainy day", goals: new GoalNeed("Rainy day", 300_00));
        var r = MonthlyAmounts.Plan(300_00, [car, rainy, Card("Paid", 0)], true);
        Assert.Equal((225_00L, 75_00L), (r.Accounts[0].TotalCents, r.Accounts[1].TotalCents));
        Assert.Equal("Its share of the money left over: $225.00.", r.Accounts[0].Why);
        Assert.Null(r.Accounts[0].Note);
    }

    [Fact]
    public void Savings_with_no_goal_still_get_the_money_left_over()
    {
        var r = MonthlyAmounts.Plan(100_00, [Savings("Savings")], true);
        Assert.Equal((0L, 100_00L), (r.Accounts[0].PlannedCents, r.Accounts[0].ExtraCents));
        r = MonthlyAmounts.Plan(0, [Savings("Savings")], true);
        Assert.Equal("Nothing is left over this month after bills, spending and payments.", r.Accounts[0].Why);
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
    public void Shares_split_the_extra_by_weight_until_a_debt_is_gone()
    {
        DebtInput a = new(Guid.NewGuid(), "A", 300_00, 0, 0), b = new(Guid.NewGuid(), "B", 300_00, 0, 0);
        var r = DebtPayoff.SimulateShares([a, b], 100_00, new Dictionary<Guid, long> { [a.Id] = 3, [b.Id] = 1 });
        // $75 and $25 a month: A is gone in month 4, then B gets all $100 and is gone in month 6.
        Assert.Equal((4, 6, 6), (r.Debts[0].PaidOffInMonth!.Value, r.Debts[1].PaidOffInMonth!.Value, r.Months));
    }
}
