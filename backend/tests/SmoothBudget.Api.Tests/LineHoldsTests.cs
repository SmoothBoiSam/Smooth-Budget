using SmoothBudget.Api.Budget;
using SmoothBudget.Core.Budgeting;

namespace SmoothBudget.Api.Tests;

/// <summary>How a hold on the month's card payments or savings changes its lines (DECISIONS.md 362).</summary>
public class LineHoldsTests
{
    private static readonly Guid Card = Guid.NewGuid(), Interest = Guid.NewGuid(), Save = Guid.NewGuid(), Food = Guid.NewGuid();

    private static List<BudgetMonthService.HeldLine> Lines(long card = 200_00, long interest = 30_00, long save = 100_00) =>
    [
        new(Interest, "Card interest", CategoryType.FixedBill, interest, 0),
        new(Card, "Card payment", CategoryType.DebtPayment, card, 5),
        new(Save, "Savings", CategoryType.SavingsTransfer, save, 6),
        new(Food, "Groceries", CategoryType.Variable, 400_00, 1),
    ];

    [Fact]
    public void A_hold_at_least_raises_the_card_payment_line_only_when_the_lines_hold_less()
    {
        var held = BudgetMonthService.Held(Lines(), owed: true, (new BudgetMonthService.LineHold(250_00, false), null));
        Assert.Equal(250_00 - 30_00, Assert.Single(held).Value.Cents);
        Assert.Equal(Card, held.Single().Key);
        Assert.StartsWith("Held at $250.00 this month", held[Card].Note);
        Assert.Empty(BudgetMonthService.Held(Lines(), owed: true, (new BudgetMonthService.LineHold(150_00, false), null)));
    }

    [Fact]
    public void A_fixed_hold_below_the_lines_comes_off_the_card_payment_first_then_card_interest()
    {
        var held = BudgetMonthService.Held(Lines(), owed: true, (new BudgetMonthService.LineHold(20_00, true), null), "in March");
        Assert.Equal((0L, 20_00L), (held[Card].Cents, held[Interest].Cents));
        Assert.Equal("Stays at $20.00 this month: this month's card payments are already underway, so your change starts in March.", held[Card].Note);
    }

    [Fact]
    public void Card_interest_counts_only_while_a_card_is_owed_and_savings_has_its_own_hold()
    {
        var held = BudgetMonthService.Held(Lines(), owed: false, (new BudgetMonthService.LineHold(200_00, true), new BudgetMonthService.LineHold(80_00, true)));
        Assert.False(held.ContainsKey(Card)); // $200 is the card payment line alone
        Assert.Equal(80_00, held[Save].Cents);
        Assert.False(held.ContainsKey(Food));
    }
}
