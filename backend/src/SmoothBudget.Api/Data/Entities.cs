using Microsoft.AspNetCore.Identity;
using SmoothBudget.Core.Budgeting;
using SmoothBudget.Core.Import;
using SmoothBudget.Core.Transactions;

namespace SmoothBudget.Api.Data;

/// <summary>
/// A login. Every user belongs to exactly one household; all financial data hangs off the household,
/// so a partner login can be added later by creating a second user in the same household.
/// </summary>
public class AppUser : IdentityUser<Guid>
{
    public Guid HouseholdId { get; set; }
    public Household Household { get; set; } = null!;
}

public class Household
{
    public Guid Id { get; set; }
    public required string Name { get; set; }

    /// <summary>Nominal start day of the budget month (SPEC: the 7th). Weekend shifts are applied by BudgetMonthCalendar.</summary>
    public int BudgetMonthStartDay { get; set; } = BudgetMonthCalendar.DefaultStartDay;

    /// <summary>IANA time zone used to decide what "today" is. The owner is Denver-based.</summary>
    public string TimeZoneId { get; set; } = "America/Denver";

    /// <summary>No longer used (DECISIONS.md 344): the extra money's percentages replaced the savings/debt split. Kept so old rows load.</summary>
    public SweepTarget SweepTarget { get; set; } = SweepTarget.Debt;

    /// <summary>No longer used (DECISIONS.md 344). Kept so old rows load.</summary>
    public int SweepSavingsPercent { get; set; } = 50;

    /// <summary>
    /// The extra money's percentages are on Auto (DECISIONS.md 344): the highest-APR card while a card carries a balance,
    /// then savings goals by how much each still needs. Off: each card's, loan's and savings account's own percent.
    /// </summary>
    public bool ExtraAuto { get; set; } = true;

    /// <summary>
    /// No longer used: the name on a friend's transfers is now kept on each friend (<see cref="Friend.TransferName"/>,
    /// DECISIONS.md 211), and migration FriendMoneyPerFriend copied it there. Kept so the old value isn't lost.
    /// </summary>
    public string? PartnerName { get; set; }

    /// <summary>Your name as a linked partner sees it ("Sam asks for $800…", DECISIONS.md 205).</summary>
    public string? DisplayName { get; set; }
    /// <summary>
    /// No longer used (now <see cref="Friend.LabelsStartAfter"/>, DECISIONS.md 211).
    /// Labeling transfers between you starts after this day (DECISIONS.md 92, 100): the day before you first named your
    /// partner. Money from her on or before it is her contribution, as it always was; after it, transfers wait for a label.
    /// </summary>
    public DateOnly? PartnerLabelsStartAfter { get; set; }
    /// <summary>No longer used (DECISIONS.md 344): the extra money's percentages replaced Avalanche and Snowball. Kept so old rows load.</summary>
    public SmoothBudget.Core.Debt.DebtStrategy DebtStrategy { get; set; }
    /// <summary>No longer used (DECISIONS.md 321): the extra is the split's debt share. Kept so old rows load.</summary>
    public long? ExtraDebtPaymentCents { get; set; }
    /// <summary>No longer used (DECISIONS.md 321): the savings/debt split replaced the order. Kept so old rows load.</summary>
    public string SavingsPriority { get; set; } = "StarterFund,Debt,Savings";
    /// <summary>The budget updates itself whenever anything it depends on changes (DECISIONS.md 135).</summary>
    public bool AutoBudget { get; set; } = true;
    /// <summary>
    /// Notification types you turned off in More → Settings (DECISIONS.md 163), and apps as "app:pets" (DECISIONS.md 423).
    /// Everything else is on.
    /// </summary>
    public List<string> NotificationsOff { get; set; } = [];
    /// <summary>Home's app widgets in your order (DECISIONS.md 423); an app missing from it goes after the rest.</summary>
    public List<string> HomeAppOrder { get; set; } = [];
    /// <summary>Home's app widgets you hid.</summary>
    public List<string> HomeAppsHidden { get; set; } = [];

    /// <summary>No longer used (DECISIONS.md 344): one bill per line is checked on every refresh now. Kept so old rows load.</summary>
    public DateTime? BillLinesSplitUtc { get; set; }

    /// <summary>
    /// Pets (DECISIONS.md 340): a trip's first day still counts as home when you report at or after this time. Null: noon.
    /// </summary>
    public TimeOnly? HomeReportAfter { get; set; }
    /// <summary>Pets (DECISIONS.md 340): a trip's last day still counts as home when you're released by this time. Null: 6 PM.</summary>
    public TimeOnly? HomeReleaseBefore { get; set; }

    /// <summary>A copy of the demo started from the sign-in screen (DECISIONS.md 213): deleted after this time. Null for real households.</summary>
    public DateTime? DemoUntilUtc { get; set; }

    public DateTime CreatedUtc { get; set; }

    public List<AppUser> Users { get; set; } = [];
}

public enum AccountType { Checking = 0, Savings = 1, CreditCard = 2 }

/// <summary>Where an account's data comes from. CSV and Plaid accounts must behave identically everywhere.</summary>
public enum DataSource { Manual = 0, Csv = 1, Plaid = 2, Seed = 3 }

/// <summary>What money in is, when you said so in Review (DECISIONS.md 254): a paycheck, other income (a bonus, a rebate), or a
/// friend's contribution. Unset: the app decides.</summary>
public enum IncomeType { Paycheck = 1, Other = 2, Friend = 3 }

public class Account
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Name { get; set; }
    public AccountType Type { get; set; }

    /// <summary>Last four digits only. Full account numbers are never stored.</summary>
    public string? Mask { get; set; }

    /// <summary>
    /// What you call it (More → Account nicknames, DECISIONS.md 310), shown everywhere instead of its name from the bank
    /// and its last four digits. <see cref="Name"/> stays what the bank or the import called it.
    /// </summary>
    public string? Nickname { get; set; }

    /// <summary>No longer used (DECISIONS.md 344): replaced by <see cref="ExtraPercent"/>. Kept so old rows load.</summary>
    public int? SavingsPercent { get; set; }

    /// <summary>A savings account's monthly amount (DECISIONS.md 344). Null: Auto, from its goals.</summary>
    public long? MonthlyCents { get; set; }
    /// <summary>A savings account's percent of the extra money, when the percentages aren't on Auto (DECISIONS.md 344).</summary>
    public int? ExtraPercent { get; set; }

    /// <summary>From the owner's point of view: money in a bank account is positive, a card balance owed is negative.</summary>
    public long CurrentBalanceCents { get; set; }
    /// <summary>
    /// For an account the bank doesn't sync: the day <see cref="CurrentBalanceCents"/> was true (a CSV's newest line, or
    /// the day you typed it). Transactions after it move the balance; with none ever given, all of them do (DECISIONS.md 189).
    /// </summary>
    public DateOnly? BalanceAsOf { get; set; }
    /// <summary>A credit card's limit, from the bank when it reports one (for utilization).</summary>
    public long? CreditLimitCents { get; set; }
    public bool IncludedInBudget { get; set; } = true;
    /// <summary>
    /// The day you said it's closed (More → Accounts, DECISIONS.md 318). A closed account keeps its history (past months,
    /// transfers, bills) but leaves everything about now: balances, cash, debt, savings, the payday tasks and choices.
    /// </summary>
    public DateOnly? ClosedOn { get; set; }
    /// <summary>The account that took over from this closed one: what a bill, a sweep or a task naming this one goes to now.</summary>
    public Guid? ReplacedById { get; set; }
    public DataSource Source { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>Set when the account is linked through Plaid. An account can start as CSV and be linked later.</summary>
    public string? PlaidAccountId { get; set; }
    public Guid? PlaidItemId { get; set; }
    public PlaidItem? PlaidItem { get; set; }
}

public enum PlaidItemStatus
{
    /// <summary>Linked, waiting for the user to say which accounts to import.</summary>
    PendingSetup = 0,
    Active = 1,
    /// <summary>The bank needs the user to sign in again (Plaid update mode).</summary>
    LoginRequired = 2,
    Error = 3,
}

/// <summary>One Plaid connection to one bank login.</summary>
public class PlaidItem
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string PlaidItemId { get; set; }
    public string? InstitutionId { get; set; }
    public string? InstitutionName { get; set; }

    /// <summary>AES-GCM encrypted with PLAID_TOKEN_KEY. Never logged, never returned by the API.</summary>
    public required string AccessTokenEncrypted { get; set; }

    /// <summary>Plaid /transactions/sync cursor; null until the first sync.</summary>
    public string? Cursor { get; set; }

    public PlaidItemStatus Status { get; set; }
    public string? StatusMessage { get; set; }
    public DateTime? LastSyncedUtc { get; set; }
    public DateTime? LastAttemptUtc { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>"Update bank data" (DECISIONS.md 242): Plaid charges for each, so they're counted per UTC calendar month.</summary>
    public DateTime? LastBankCheckUtc { get; set; }
    public DateOnly? BankCheckMonth { get; set; }
    public int BankChecksThisMonth { get; set; }
}

public class Category
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Name { get; set; }
    public CategoryType Type { get; set; }
    public long MonthlyLimitCents { get; set; }
    /// <summary>You set this limit yourself, so the automatic budget leaves it alone (until you put it back to automatic).</summary>
    public bool LimitSetByUser { get; set; }

    /// <summary>
    /// When the month's money runs short, the automatic budget squeezes low priority spending first, then medium, then
    /// high (DECISIONS.md 182). It replaced "nice-to-have" (which became low).
    /// </summary>
    public SmoothBudget.Core.Budgeting.CategoryPriority Priority { get; set; } = SmoothBudget.Core.Budgeting.CategoryPriority.Medium;

    public bool IsSplit { get; set; }
    public decimal SplitPercent { get; set; } = 50m;
    public int SortOrder { get; set; }
    public bool IsHidden { get; set; }

    /// <summary>
    /// Names of categories merged into this one (DECISIONS.md 144). Transactions the app would have filed under one of
    /// them land here instead, so merging "Groceries" into "Food" keeps catching groceries.
    /// </summary>
    public List<string> MergedNames { get; set; } = [];

    /// <summary>When it was added. Categories from before this was kept read as long ago (DECISIONS.md 180).</summary>
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>"Keep it" on the suggestion to archive it: it isn't suggested again for a while (DECISIONS.md 180).</summary>
    public DateTime? KeptUnusedUtc { get; set; }
}

public class Transaction
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid AccountId { get; set; }
    public Account Account { get; set; } = null!;
    public Guid? CategoryId { get; set; }
    public Category? Category { get; set; }

    public DateOnly Date { get; set; }

    /// <summary>Integer cents. Positive = money out (purchase), negative = money in (refund, paycheck, transfer in).</summary>
    public long AmountCents { get; set; }

    /// <summary>Normalized merchant key used for rules and display (e.g. "KING SOOPERS DENVER CO").</summary>
    public required string Merchant { get; set; }

    /// <summary>The bank's description, with long digit runs masked.</summary>
    public string Description { get; set; } = "";

    public TransactionKind Kind { get; set; }
    public CategorySource CategorySource { get; set; }

    /// <summary>The most specific bank category label: Plaid's detailed category, or a CSV's category column.</summary>
    public string? BankCategory { get; set; }

    /// <summary>Plaid's primary category (e.g. FOOD_AND_DRINK), when known.</summary>
    public string? BankCategoryPrimary { get; set; }

    /// <summary>Plaid's confidence in its category (VERY_HIGH, HIGH, MEDIUM, LOW, UNKNOWN), when known.</summary>
    public string? BankConfidence { get; set; }

    /// <summary>Filed automatically and not yet confirmed by the user. It still counts in the budget.</summary>
    public bool NeedsReview { get; set; }

    /// <summary>The automatic category is a real guess (ambiguous or low confidence), not just "likely right".</summary>
    public bool CategoryUnsure { get; set; }

    /// <summary>Why it has this category, in plain words ("The bank calls it ...").</summary>
    public string? CategoryReason { get; set; }

    public bool Pending { get; set; }
    public bool IsTransfer { get; set; }

    /// <summary>Shared by the two sides of a detected card payment or own-account transfer.</summary>
    public Guid? TransferGroupId { get; set; }

    /// <summary>
    /// The other account (DECISIONS.md 259): for a transfer, the one it went to or came from (null with <see cref="IsTransfer"/>
    /// set: an account not in the app, or a loan you track by hand, in <see cref="DebtAccountId"/>); for interest earned,
    /// the savings account that paid it.
    /// </summary>
    public Guid? TransferAccountId { get; set; }
    public Account? TransferAccount { get; set; }

    /// <summary>Date|amount|description key used to skip rows already imported into this account.</summary>
    public string? Fingerprint { get; set; }

    public Guid? ImportBatchId { get; set; }

    /// <summary>Plaid's transaction_id. When a pending transaction posts, this changes to the posted id on the same row.</summary>
    public string? PlaidTransactionId { get; set; }

    /// <summary>Owner's share, 0..1. 1 = all of it.</summary>
    public decimal SplitFactor { get; set; } = 1m;
    /// <summary>Money to or from the partner (by the name in Settings): it waits for you to say what it was for (DECISIONS.md 100).</summary>
    public bool IsPartnerTransfer { get; set; }
    /// <summary>Which friend the money is to or from, when <see cref="IsPartnerTransfer"/> (DECISIONS.md 211).</summary>
    public Guid? FriendId { get; set; }
    public Friend? Friend { get; set; }
    /// <summary>The debt this money was paid toward, or the card or loan an interest charge was for (DECISIONS.md 232).</summary>
    public Guid? DebtAccountId { get; set; }
    public DebtAccount? DebtAccount { get; set; }
    /// <summary>For a transfer waiting for a label: the category the app thinks it was for (shown pre-selected, counted nowhere).</summary>
    public Guid? SuggestedCategoryId { get; set; }
    /// <summary>Her contribution sent early: it counts for the budget month starting on this date, not the one it landed in (DECISIONS.md 166).</summary>
    public DateOnly? CountsForMonthStart { get; set; }
    /// <summary>Income you marked in Review as a paycheck or other income (DECISIONS.md 254). Null: the app decides from your pay dates.</summary>
    public IncomeType? IncomeType { get; set; }

    /// <summary>
    /// A credit card purchase or refund you pay back from this month's money (DECISIONS.md 397). Null: the default, Payback
    /// off, except for charges dated before the switch (see Transactions.PaybackRule).
    /// </summary>
    public bool? Payback { get; set; }

    /// <summary>
    /// A one-time expense (DECISIONS.md 404): it counts this month like any other, but the budgets planned from your history
    /// leave it out, so one big charge doesn't raise a category's limit for the months after.
    /// </summary>
    public bool OneTime { get; set; }

    public long PartnerOffsetCents { get; set; }
    public DataSource Source { get; set; }
    public DateTime CreatedUtc { get; set; }
}


/// <summary>One CSV upload. Lets the user see what an import did and undo it.</summary>
public class ImportBatch
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid AccountId { get; set; }
    public Account Account { get; set; } = null!;
    public required string FileName { get; set; }
    public BankCsvFormat Format { get; set; }
    public DateTime ImportedUtc { get; set; }
    public int RowCount { get; set; }
    public int ImportedCount { get; set; }
    public int DuplicateCount { get; set; }
    public int ErrorCount { get; set; }
}

public class BudgetMonth
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    /// <summary>The owner's own expected income this month (not partner money).</summary>
    public long IncomeExpectedCents { get; set; }

    /// <summary>Expected partner contributions this month.</summary>
    public long PartnerExpectedCents { get; set; }
    /// <summary>You typed this month's income yourself, so the automatic budget doesn't replace it with the Payday forecast.</summary>
    public bool IncomeSetByUser { get; set; }
    /// <summary>What the plan still needs beyond the month's money after the automatic budget squeezed everything it can.</summary>
    public long AutoShortCents { get; set; }
    /// <summary>Left out of the automatic budget because the bank accounts can't cover it this month (DECISIONS.md 233).</summary>
    public long AutoHeldBackCents { get; set; }
    /// <summary>The automatic budget's last change, in plain words, and when.</summary>
    public string? AutoNote { get; set; }
    public DateTime? AutoNoteUtc { get; set; }

    /// <summary>
    /// Net overspend carried in, as a positive number of cents. For the first month on record this is the
    /// starting value; for later months it's derived from the previous month's close and frozen when this
    /// month closes.
    /// </summary>
    public long CarriedInDeficitCents { get; set; }

    /// <summary>The month's final Left to Spend; set when the month closes. Negative = deficit carried forward.</summary>
    public long? ClosingNetCents { get; set; }

    /// <summary>When the month was closed (frozen). Null while it's open or still in its grace period.</summary>
    public DateTime? ClosedUtc { get; set; }

    /// <summary>
    /// What this month's card payments (the card lines plus Card interest) are held to once the pay tasks have started
    /// sending them (DECISIONS.md 362): at least this much while a check later in the month can still carry a change, or
    /// exactly this much (<see cref="DebtHeldFixed"/>) once the month's last check is paying them. Null: the lines as set.
    /// </summary>
    public long? DebtHeldCents { get; set; }
    public bool DebtHeldFixed { get; set; }
    /// <summary>The same for the savings lines.</summary>
    public long? SavingsHeldCents { get; set; }
    public bool SavingsHeldFixed { get; set; }

    public List<BudgetMonthCategory> Categories { get; set; } = [];
}

/// <summary>
/// One category in one budget month: a "this month only" limit override while the month runs; the limit
/// frozen when the month ends (<see cref="ClosingLimitCents"/>, so later limit changes never rewrite it);
/// and the amount spent, frozen when it closes (so each category's own over/under stays on record).
/// </summary>
public class BudgetMonthCategory
{
    public Guid Id { get; set; }
    public Guid BudgetMonthId { get; set; }
    public Guid CategoryId { get; set; }
    public Category Category { get; set; } = null!;
    public long? LimitOverrideCents { get; set; }
    public long? ClosingLimitCents { get; set; }
    public long? ClosingSpentCents { get; set; }
}

/// <summary>A "send $X to …" item from a month's surplus. The app can't move money, so the user marks it done.</summary>
public class SweepTask
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid BudgetMonthId { get; set; }
    public BudgetMonth BudgetMonth { get; set; } = null!;
    public SweepKind Kind { get; set; }
    public long AmountCents { get; set; }
    public required string Destination { get; set; }
    public DateTime? DoneUtc { get; set; }
}

/// <summary>
/// A debt for the payoff plan (SPEC 4.4): a credit card (linked to its account, whose balance it follows) or a
/// loan entered by hand. APR and minimum come from the bank when it shares them (Plaid Liabilities) and are always editable.
/// </summary>
public class DebtAccount
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    /// <summary>The credit card account this debt follows. Null for a loan entered by hand.</summary>
    public Guid? AccountId { get; set; }
    public Account? Account { get; set; }
    public required string Name { get; set; }
    /// <summary>What's owed, positive. For a linked card it's refreshed from the account's balance.</summary>
    public long BalanceCents { get; set; }
    /// <summary>APR in basis points (2499 = 24.99%). Null until you (or the bank) fill it in.</summary>
    public int? AprBps { get; set; }
    public long? MinimumPaymentCents { get; set; }
    /// <summary>Day of the month the payment is due (1-31; months shorter than that use their last day).</summary>
    public int? DueDay { get; set; }
    /// <summary>For cards without a limit from the bank, or loans with an original amount.</summary>
    public long? CreditLimitCents { get; set; }
    /// <summary>What was owed when tracking started, for "paid down so far".</summary>
    public long StartingBalanceCents { get; set; }
    public DateOnly StartedOn { get; set; }
    /// <summary>
    /// For a card that isn't bank-linked (DECISIONS.md 253): the balance you typed and the day you typed it. What's owed
    /// is that, plus what the card was charged and less what it was paid on later days.
    /// </summary>
    public long? TypedBalanceCents { get; set; }
    public DateOnly? TypedOn { get; set; }
    /// <summary>The APR and minimum came from the bank (Plaid Liabilities) and you haven't changed them.</summary>
    public bool FromBank { get; set; }
    /// <summary>Left out of the plan (e.g. a card you pay in full every month).</summary>
    public bool IsHidden { get; set; }
    /// <summary>The extra you set on top of its minimum or payment, which you can't change (DECISIONS.md 344, 355). Null: Auto
    /// (the minimum or payment, plus its share of the money left over).</summary>
    public long? MonthlyCents { get; set; }
    /// <summary>Unused since Auto stopped taking dates (DECISIONS.md 349); kept so nothing typed is lost.</summary>
    public DateOnly? PayoffBy { get; set; }
    /// <summary>Its percent of the extra money, when the percentages aren't on Auto (DECISIONS.md 344).</summary>
    public int? ExtraPercent { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// What you decided about one detected bill or subscription (SPEC 4.7). Detection itself runs fresh from the
/// transactions each time; this only keeps your choices, matched by the series' key (merchant, plus amount when
/// one merchant bills several).
/// </summary>
public class RecurringItem
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Key { get; set; }
    /// <summary>Your name for it (null = the detected name).</summary>
    public string? Name { get; set; }
    /// <summary>Bill or subscription, when you changed it (null = the detected guess).</summary>
    public SmoothBudget.Core.Transactions.RecurringKind? Kind { get; set; }
    /// <summary>The day of the month it's due, when you set one.</summary>
    public int? DueDay { get; set; }
    /// <summary>You said yes, it's recurring.</summary>
    public bool Confirmed { get; set; }
    /// <summary>You said it isn't recurring (a false positive): hidden from the list and totals.</summary>
    public bool Dismissed { get; set; }
    /// <summary>You said you canceled it. A charge after this day brings it back.</summary>
    public DateOnly? CanceledOn { get; set; }
    /// <summary>The price you acknowledged after a change, so the flag clears until it changes again.</summary>
    public long? AcknowledgedAmountCents { get; set; }
    /// <summary>You said this is the same bill as another one (its price changed), so its charges join that one (DECISIONS.md 181).</summary>
    public string? MergedIntoKey { get; set; }
    /// <summary>You said it isn't the same bill as this one, so the app stops asking.</summary>
    public string? NotSameAsKey { get; set; }
    /// <summary>You said it's still going ("keep looking", DECISIONS.md 200): the day you said so. Its later charges are found even at a new price.</summary>
    public DateOnly? KeepLookingOn { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// A fixed contribution from the partner toward one category (SPEC 3 and 4.8; the data model's PartnerArrangement).
/// It belongs to the household, so a partner login can be added later without moving it.
/// </summary>
/// <summary>
/// Your answer when a friend's contribution for a budget month didn't come in its window (DECISIONS.md 458): it's still
/// coming, by <see cref="ComingBy"/>, or it isn't (<see cref="Declined"/>). One per contribution and month.
/// </summary>
public class ContributionDelay
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid ArrangementId { get; set; }
    /// <summary>The budget month it's for (its first day).</summary>
    public DateOnly MonthStart { get; set; }
    public DateOnly? ComingBy { get; set; }
    public bool Declined { get; set; }
    /// <summary>
    /// Said "No" after that month had closed counting it as still coming: the missing amount comes out of the month you
    /// said it in (<see cref="DeclinedOn"/>), so it isn't lost.
    /// </summary>
    public long CarryCents { get; set; }
    public DateOnly? DeclinedOn { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public class PartnerArrangement
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    /// <summary>The friend who sends it (DECISIONS.md 211). Their transfers are the ones matched to it.</summary>
    public Guid FriendId { get; set; }
    public Friend Friend { get; set; } = null!;
    public Guid CategoryId { get; set; }
    public Category Category { get; set; } = null!;
    public long AmountCents { get; set; }
    /// <summary>When it usually arrives in the budget month (Appendix D: the 18th to the 24th).</summary>
    public int WindowFromDay { get; set; } = 18;
    public int WindowToDay { get; set; } = 24;
    /// <summary>The first budget month it applies to; earlier months aren't changed.</summary>
    public DateOnly StartsOn { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// A savings goal (SPEC 4.5; the data model's SavingsGoal). Progress is its savings account's balance (goals sharing an
/// account fill in priority order) or an amount you track by hand.
/// </summary>
public class SavingsGoal
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Name { get; set; }
    public long TargetCents { get; set; }
    /// <summary>The savings account whose balance is this goal's progress. Null: tracked by hand.</summary>
    public Guid? AccountId { get; set; }
    public Account? Account { get; set; }
    /// <summary>Saved so far, for a goal tracked by hand.</summary>
    public long? ManualSavedCents { get; set; }
    /// <summary>No longer used (DECISIONS.md 321): a goal's monthly amount comes from the split. Kept so old rows load.</summary>
    public long? MonthlyCents { get; set; }
    /// <summary>The starter emergency fund (the rainy-day fund): first in the default priority.</summary>
    public bool IsStarter { get; set; }
    /// <summary>When you want it reached (DECISIONS.md 344): its account's Auto amount is what's left over the months to then.</summary>
    public DateOnly? TargetDate { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// The pay profile (SPEC 5.1), with the pay rules table and any edits to the learned withholding model stored as JSON
/// (null = the defaults from Appendix A, and the model learned from your stubs).
/// </summary>
public class PayProfile
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    /// <summary>Completed years of service, used only when no date of hire is set.</summary>
    public int YearsOfService { get; set; }
    /// <summary>The InFlight date of hire: years of service (and the rate) follow from it, advancing on each anniversary.</summary>
    public DateOnly? HireDate { get; set; }
    public bool FullTime { get; set; } = true;
    /// <summary>Eligible for holiday pay (full-time, past 90 days).</summary>
    public bool HolidayPay { get; set; } = true;
    /// <summary>With fewer than 2 stubs: net pay as a percent of gross (the flat, low-confidence estimate).</summary>
    public int FlatNetPercent { get; set; } = 80;
    public string? RulesJson { get; set; }
    public string? ModelJson { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One month's imported schedule (SPEC 5.2). Re-importing replaces it. Only what the pay engine needs is kept.</summary>
public class ScheduleMonth
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    /// <summary>"text" (printed values) or "csv" (estimated).</summary>
    public required string Source { get; set; }
    /// <summary>The parsed pairings, days and legs (SmoothBudget.Core.Pay.ParsedSchedule).</summary>
    public required string Json { get; set; }
    /// <summary>Awarded reserve this month: the 76-hour guarantee replaces trip credit for base pay.</summary>
    public bool Reserve { get; set; }
    /// <summary>Pairing keys you flew as overtime, newline-separated.</summary>
    public string OvertimeKeys { get; set; } = "";
    /// <summary>Non-flying entries you switched on as paid, newline-separated.</summary>
    public string PaidEntryKeys { get; set; } = "";
    /// <summary>Trips you dropped after importing (left out of pay), newline-separated.</summary>
    public string DroppedKeys { get; set; } = "";
    public DateTime ImportedUtc { get; set; }
}

/// <summary>A confirmed pay stub's numbers (SPEC 5.3). Never the file, name, address, SSN or bank account.</summary>
public class PayStub
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public DateOnly PayDate { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public long GrossCents { get; set; }
    public long NetCents { get; set; }
    /// <summary>Every parsed line (SmoothBudget.Core.Pay.PayStubData).</summary>
    public required string Json { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>Predicted vs actual for one check (SPEC 5.5). The prediction is kept as it stood on payday.</summary>
public class PayPeriodForecast
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public DateOnly PayDate { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public long PredictedGrossCents { get; set; }
    public long PredictedNetCents { get; set; }
    public long LowNetCents { get; set; }
    public long HighNetCents { get; set; }
    public long? ActualGrossCents { get; set; }
    public long? ActualNetCents { get; set; }
    /// <summary>"deposit" (matched in your checking account) or "stub" (from the uploaded pay stub, which wins).</summary>
    public string? ActualSource { get; set; }
    public Guid? DepositTransactionId { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// Income you expect apart from your paychecks, like a bonus (DECISIONS.md 256): what you think it'll be after taxes and
/// the day it should land. The budget counts it in its month until the deposit arrives, then the deposit itself.
/// </summary>
public class ExpectedIncome
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Name { get; set; }
    public long AmountCents { get; set; }
    public DateOnly ExpectedDate { get; set; }
    /// <summary>The deposit it arrived as, once matched.</summary>
    public Guid? DepositTransactionId { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>A payday plan item you checked off.</summary>
public class PaydayChecklistItem
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public DateOnly PayDate { get; set; }
    public required string Key { get; set; }
    public DateTime CreatedUtc { get; set; }
    /// <summary>For a move's lock (DECISIONS.md 357): its amount when the check's tasks first showed. Null otherwise.</summary>
    public long? Cents { get; set; }
    /// <summary>For a lock, the why it showed with; for a move seen done, what showed it was done.</summary>
    public string? Note { get; set; }
}

/// <summary>A phone or browser that asked for notifications (DECISIONS.md 151). Only the push service's address and keys.</summary>
public class PushDevice
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Endpoint { get; set; }
    public required string P256dh { get; set; }
    public required string Auth { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>A notification already sent, so the same news never arrives twice ("bills:2026-12-03").</summary>
public class NotificationLog
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Key { get; set; }
    public DateTime SentUtc { get; set; }
}

/// <summary>
/// Someone you share costs with (DECISIONS.md 205): a partner, a roommate, a friend. As many as you like. Without an
/// account they're just a name you keep a tab with; once they link their own account (LinkId), what you send each other
/// shows up on both sides. Unlinking makes them a name again, keeping the history.
/// </summary>
public class Friend
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Name { get; set; }
    public Guid? LinkId { get; set; }

    /// <summary>
    /// Their name as your bank shows it on their transfers ("Zelle payment from …"). Money from that name is theirs, not
    /// your income, and their fixed contributions count toward your bills (DECISIONS.md 207, 211). Any number of friends can
    /// have one; no two the same.
    /// </summary>
    public string? TransferName { get; set; }
    /// <summary>
    /// Labeling their transfers starts after this day (DECISIONS.md 92, 100): the day before you first added the name.
    /// Money from them on or before it is their contribution, as it always was; after it, transfers wait for a label.
    /// </summary>
    public DateOnly? LabelsStartAfter { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// A one-time link inviting a friend to link their own account (DECISIONS.md 205). Only a hash of the token is stored;
/// the token itself is shown once, in the link. It works for 7 days, once. One per friend at a time.
/// </summary>
public class FriendInvite
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid FriendId { get; set; }
    public required string TokenHash { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? UsedUtc { get; set; }
}

/// <summary>
/// Two accounts linked to share a tab (DECISIONS.md 205); each side has a Friend pointing at it. Each keeps its own budget; only what you send each other
/// crosses over. Unlinking ends it (EndedUtc) without deleting it, so what was shared keeps its history.
/// </summary>
public class HouseholdLink
{
    public Guid Id { get; set; }
    public Guid HouseholdAId { get; set; }
    public Guid HouseholdBId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
}

/// <summary>Where a share stands with the person it's for (Smooth Life plan 4.4, DECISIONS.md 335).</summary>
public enum ShareStatus { Requested, Accepted, Declined }

/// <summary>
/// One thing a linked account shares with the other (Smooth Life plan 4.4, DECISIONS.md 335): a whole sub app, or one
/// item in it. Each side controls only what it shares, and nothing is shared until its owner turns it on and the other
/// side accepts. Unlinking deletes every share between the two, both ways.
/// </summary>
public class ConnectionShare
{
    public Guid Id { get; set; }
    public Guid LinkId { get; set; }
    /// <summary>The sharing side: it's this household's data.</summary>
    public Guid HouseholdId { get; set; }
    /// <summary>The side it's shared with.</summary>
    public Guid ToHouseholdId { get; set; }
    /// <summary>The sub app ("flights": your trip schedule; later "days", "pets", "quests").</summary>
    public required string App { get; set; }
    /// <summary>One item in that sub app (a pet, a quest). Null: the whole sub app.</summary>
    public string? ItemId { get; set; }
    /// <summary>How much, where a sub app has levels ("busy" or "details" for Days, "see" or "care" for a pet). Null: on.</summary>
    public string? Level { get; set; }
    public ShareStatus Status { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? AnsweredUtc { get; set; }
}

/// <summary>A pet in Smooth Pets (Smooth Life plan 5.1, DECISIONS.md 340).</summary>
public class Pet
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Name { get; set; }
    /// <summary>"cat", "dog", "snake" or "other". Picks the icon and the weight unit (pounds for cats and dogs, grams otherwise).</summary>
    public required string Species { get; set; }
    public DateOnly? Birthday { get; set; }
    public string? Notes { get; set; }
    /// <summary>
    /// How many days after a feed not to handle the pet (DECISIONS.md 364). Null: the default, 2 for a snake and none for
    /// anything else; 0 turns it off.
    /// </summary>
    public int? NoHandleDays { get; set; }
    /// <summary>The feeding guide row you picked by hand (DECISIONS.md 365); it wins until changed. Null: picked from his age and size.</summary>
    public Guid? GuideRowId { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// One row of a pet's feeding guide (plan 5.1, DECISIONS.md 365), the owner's own chart typed in or read from a CSV: for
/// this age, length or weight, this prey size, every so many days. Rows run smallest first, by <see cref="Sort"/>.
/// </summary>
public class FeedingGuideRow
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid PetId { get; set; }
    public int Sort { get; set; }
    /// <summary>Age in months.</summary>
    public decimal? AgeFrom { get; set; }
    public decimal? AgeTo { get; set; }
    /// <summary>Length in inches.</summary>
    public decimal? LengthFrom { get; set; }
    public decimal? LengthTo { get; set; }
    /// <summary>Weight in grams.</summary>
    public decimal? WeightFrom { get; set; }
    public decimal? WeightTo { get; set; }
    public required string Prey { get; set; }
    /// <summary>As written ("25-35 g").</summary>
    public string? PreyWeight { get; set; }
    /// <summary>How often, in days: the low end is the ideal day, the high end the latest.</summary>
    public int EveryFrom { get; set; }
    public int EveryTo { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// Something you do for one or more pets on a schedule (plan 5.1, DECISIONS.md 340): scooping litter, clipping nails,
/// feeding the snake. Its next date is worked out every time from the rule and the care log, planned on a day you're home.
/// </summary>
public class CareRoutine
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Name { get; set; }
    /// <summary>The template it started from ("scoop", "litter", "nails", "feed", "vet", "meds") or "custom".</summary>
    public required string Template { get; set; }
    /// <summary>Fixed dates (EveryDays, Weekly, Monthly, Yearly) or counted from the last time it was done (AfterDone).</summary>
    public SmoothBudget.Core.Recurrence.RepeatKind Repeat { get; set; }
    /// <summary>Every N days (EveryDays, AfterDone).</summary>
    public int Every { get; set; } = 1;
    /// <summary>Where an every-N-days schedule counts from.</summary>
    public DateOnly? Anchor { get; set; }
    /// <summary>Weekly: the days of the week (0 = Sunday).</summary>
    public List<int> Weekdays { get; set; } = [];
    /// <summary>Monthly or yearly: the day of the month (-1 = the last day).</summary>
    public int Day { get; set; } = 1;
    /// <summary>Yearly: the month.</summary>
    public int Month { get; set; } = 1;
    /// <summary>How many days early or late it can be done (plan 4.1.1).</summary>
    public int FlexEarly { get; set; }
    public int FlexLate { get; set; }
    /// <summary>The pets it's for. Empty: the household (a shared litter box).</summary>
    public List<Guid> PetIds { get; set; } = [];
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// One entry in the care log (plan 5.1, DECISIONS.md 340): a routine done, refused (a snake that wouldn't eat) or skipped,
/// or something you noted about a pet (a shed, a weight). Done entries move the routine's next date; a refusal doesn't.
/// </summary>
public class CareLog
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    /// <summary>The routine it's for. Null: a note about a pet (a shed or a weight).</summary>
    public Guid? RoutineId { get; set; }
    /// <summary>The pet it's about. Null: a routine done for all its pets at once.</summary>
    public Guid? PetId { get; set; }
    /// <summary>"care" (a routine), "shed" or "weight".</summary>
    public required string Kind { get; set; }
    public DateOnly On { get; set; }
    /// <summary>"done", "refused" or "skipped".</summary>
    public required string Outcome { get; set; }
    /// <summary>Who logged it (shown as "you" or their name). Null: imported.</summary>
    public Guid? ByUserId { get; set; }
    /// <summary>
    /// For care a connection logged on a pet shared with them (DECISIONS.md 368): their name as the pet's owner knows them,
    /// kept so the log still says who did it after they unlink. Null: someone in this household.
    /// </summary>
    public string? ByName { get; set; }
    /// <summary>What was offered, for a feed ("small rat").</summary>
    public string? Prey { get; set; }
    public decimal? LengthInches { get; set; }
    public decimal? WeightGrams { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// A connection covering a care routine while you're away (Smooth Life plan 4.1.1 and 5.1, DECISIONS.md 369): every time
/// it falls due from <see cref="From"/> to <see cref="To"/>, it's theirs. It counts only while they can still care for
/// every pet the routine is for.
/// </summary>
public class CareAssignment
{
    public Guid Id { get; set; }
    /// <summary>The routine's household: the pets' owner.</summary>
    public Guid HouseholdId { get; set; }
    public Guid RoutineId { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    /// <summary>The connection it's assigned to.</summary>
    public Guid ToHouseholdId { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// An event you add in Smooth Days (Smooth Life plan 5.2, DECISIONS.md 370). Times are the household's local time, like
/// the timeline's. It can repeat from its first day; marked <see cref="Away"/>, pet care plans around it as it does
/// around a trip.
/// </summary>
public class CalendarEvent
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public required string Title { get; set; }
    public DateTime Start { get; set; }
    /// <summary>When it ends. For an all-day event: the last day's midnight (a one-day event ends the day it starts).</summary>
    public DateTime End { get; set; }
    public bool AllDay { get; set; }
    public string? Place { get; set; }
    public string? Notes { get; set; }
    /// <summary>"none", "daily", "weekly", "biweekly", "monthly" or "yearly", counted from the first day.</summary>
    public string Repeat { get; set; } = "none";
    /// <summary>The last day a repeat may start. Null: it keeps going.</summary>
    public DateOnly? RepeatUntil { get; set; }
    /// <summary>You're away: pet care plans around it, like a trip.</summary>
    public bool Away { get; set; }
    /// <summary>Never shared, even with someone who sees your calendar.</summary>
    public bool Private { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// A task in Smooth Quests ("Renew passport"; Smooth Life plan 4.3 and 5.3, DECISIONS.md 384, 420): a to-do on its own,
/// or one of a quest's tasks (under one of its milestones, or not). It can have a due day and repeat from it; a dated
/// one shows on Days. Ticking a repeating one moves it to its next day.
/// </summary>
public class UserTask
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public required string Title { get; set; }
    public string? Notes { get; set; }
    /// <summary>The day it's due; for a repeating one, the next one to do. Null: whenever.</summary>
    public DateOnly? Due { get; set; }
    /// <summary>"none", "daily", "weekly", "biweekly", "monthly" or "yearly", counted from <see cref="RepeatFrom"/>.</summary>
    public string Repeat { get; set; } = "none";
    /// <summary>The first day it was due, which its repeats are counted from (a monthly one on the 31st keeps the 31st).</summary>
    public DateOnly? RepeatFrom { get; set; }
    /// <summary>A one-off: when it was done (null: still to do). A repeating one: when it was last ticked.</summary>
    public DateTime? DoneUtc { get; set; }
    /// <summary>A repeating one: the day it was due before the last tick, so the tick can be undone.</summary>
    public DateOnly? PreviousDue { get; set; }
    /// <summary>The quest it's part of. Null: a to-do on its own.</summary>
    public Guid? QuestId { get; set; }
    /// <summary>The milestone it leads to, in its quest. Null: not under one.</summary>
    public Guid? MilestoneId { get; set; }
    /// <summary>Its place in its quest.</summary>
    public int Order { get; set; }
    /// <summary>A pay period quest's task: the payday plan step it follows ("save:…"), ticked from your accounts.</summary>
    public string? AutoKey { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// A goal in Smooth Quests (Smooth Life plan 5.3, DECISIONS.md 387, 420): a name, why it matters, a target day, and
/// milestones and tasks on the way. <see cref="Kind"/> says how it moves: "manual" (you tick its tasks and milestones),
/// or tracked by itself: "savings" (a savings goal), "debt" (paying off a card or loan) or "payperiod" (a paycheck's
/// steps, made on each payday).
/// </summary>
public class Quest
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public required string Name { get; set; }
    public string? Why { get; set; }
    public string Kind { get; set; } = "manual";
    public DateOnly StartedOn { get; set; }
    public DateOnly? TargetDate { get; set; }
    /// <summary>A "savings" quest's goal.</summary>
    public Guid? SavingsGoalId { get; set; }
    /// <summary>A "debt" quest's card or loan.</summary>
    public Guid? DebtId { get; set; }
    /// <summary>A "debt" quest: what was owed when it started, which its milestones are fractions of.</summary>
    public long? StartCents { get; set; }
    /// <summary>A "payperiod" quest: the payday its check came on.</summary>
    public DateOnly? PayDate { get; set; }
    /// <summary>No longer used (DECISIONS.md 420): a habit's check-ins a week and weeks. Kept so old rows load.</summary>
    public int? PerWeek { get; set; }
    public int? Weeks { get; set; }
    public DateTime? DoneUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// One step of a quest, with its own day. A quest made from Budget sets <see cref="Percent"/>: saved (or paid off) that
/// far, it ticks itself off, and stays ticked.
/// </summary>
public class Milestone
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid QuestId { get; set; }
    public required string Title { get; set; }
    public DateOnly? Due { get; set; }
    public int Order { get; set; }
    public int? Percent { get; set; }
    public DateTime? DoneUtc { get; set; }
}

/// <summary>A day you did a habit quest's thing. No longer used (DECISIONS.md 420): habits became repeating tasks.</summary>
public class QuestCheckIn
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid QuestId { get; set; }
    public DateOnly Day { get; set; }
}

/// <summary>
/// Points earned (DECISIONS.md 389), one row per thing done, keyed so nothing counts twice: a to-do ticked, a milestone
/// reached, a check-in, a quest finished. Taking one back takes its points back. There are no penalties.
/// </summary>
public class XpEntry
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Key { get; set; }
    public int Points { get; set; }
    public required string Label { get; set; }
    public DateTime Utc { get; set; }
}

/// <summary>
/// A task someone put off (plan 5.3, DECISIONS.md 385): kept per person, by the task's source and key, until the day it
/// comes back. The task itself isn't touched; it shows as snoozed on that person's list until then.
/// </summary>
public class TaskSnooze
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid UserId { get; set; }
    /// <summary>"source:key", as the task list has it ("budget:review").</summary>
    public required string TaskKey { get; set; }
    /// <summary>The day it comes back.</summary>
    public DateOnly Until { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// A person's private calendar feed (Smooth Life plan 5.2, DECISIONS.md 376): the link a phone's calendar subscribes to.
/// Only a hash of its token is kept, like an invite's, so the link is shown once; a new one replaces it.
/// </summary>
public class CalendarFeed
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid UserId { get; set; }
    public required string TokenHash { get; set; }
    public DateTime CreatedUtc { get; set; }
    /// <summary>When a calendar app last read it.</summary>
    public DateTime? LastReadUtc { get; set; }
}

/// <summary>
/// Someone you've flown with (plan D1, DECISIONS.md 390), read from your schedule's crew list. Only the name, encrypted at
/// rest; never an employee number. Owner-only: never shared with linked people, never logged. Kept across months so
/// crew review (L6) can match them.
/// </summary>
public class CrewMember
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    /// <summary>The name, sealed with the app's key (SecretBox).</summary>
    public required string NameEncrypted { get; set; }
    /// <summary>A keyed hash of the name (case and spacing ignored), to match the same person across months without decrypting.</summary>
    public required string NameKey { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>A crew member's seat on one of a month's trips: their position and the legs they're on ("1,2,3").</summary>
public class TripCrewSeat
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public required string PairingKey { get; set; }
    public Guid CrewMemberId { get; set; }
    public required string Position { get; set; }
    public required string Legs { get; set; }
}

/// <summary>
/// Your review of one crew member on one trip (plan 5.4, L6; DECISIONS.md 394): quick tags and notes, sealed together with
/// the app's key, and an optional private rating from 1 to 5. Skipped means you chose not to; it still counts as done.
/// Owner-only, like every crew row.
/// </summary>
public class CrewReview
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public required string PairingKey { get; set; }
    public Guid CrewMemberId { get; set; }
    /// <summary>The tags and notes as JSON, sealed (SecretBox). Null when skipped.</summary>
    public string? ContentEncrypted { get; set; }
    public int? Rating { get; set; }
    public bool Skipped { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>Another name's keyed hash that means this crew member, kept when two entries are merged so later schedules match.</summary>
public class CrewAlias
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid CrewMemberId { get; set; }
    public required string NameKey { get; set; }
}

/// <summary>Flights settings (plan 5.4): how long before report you leave home, for "Leave by".</summary>
public class FlightSettings
{
    public Guid HouseholdId { get; set; }
    public int? LeaveMinutes { get; set; }
    /// <summary>The airline's ICAO code (three letters) that goes before your flight numbers for live flight data (L7).</summary>
    public string? OperatorCode { get; set; }
    /// <summary>What you do when the plane stays overnight (L7). Null means the default list.</summary>
    public List<string>? RonChecklist { get; set; }
    /// <summary>Was the hour from which a day's last leg away from base was "RON likely" (L7); no longer used (DECISIONS.md 465).</summary>
    public int RonAfterHour { get; set; } = 20;
    /// <summary>
    /// Taxi out and in when no data says (L8, DECISIONS.md 471). Boarding, climb and descent are no longer used: boarding
    /// isn't shown, and climb and descent come from the altitude.
    /// </summary>
    public int BoardingMinutes { get; set; } = 30;
    public int TaxiOutMinutes { get; set; } = 15;
    public int ClimbMinutes { get; set; } = 20;
    public int DescentMinutes { get; set; } = 25;
    public int TaxiInMinutes { get; set; } = 8;
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// The commute planner's settings (plan 5.4, L10, DECISIONS.md 416): your station and the minutes around it. No home
/// address is ever stored: the station and the minutes are all the planner needs.
/// </summary>
public class CommuteSettings
{
    public Guid HouseholdId { get; set; }
    /// <summary>The station's id in the agency's schedule; null until you pick one.</summary>
    public string? StationId { get; set; }
    public string? StationName { get; set; }
    /// <summary>You leave home this long before your train leaves the station.</summary>
    public int MinutesToStation { get; set; } = 10;
    /// <summary>Your train gets to the airport this long before report (the walk from the train and security).</summary>
    public int MinutesBeforeReport { get; set; } = 20;
    /// <summary>From release to the train home (off the plane, through the terminal to the platform).</summary>
    public int MinutesAfterRelease { get; set; } = 30;
    /// <summary>Show the train before yours as a backup.</summary>
    public bool ShowBackup { get; set; } = true;
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// The transit agency's schedule (L10, DECISIONS.md 416), trimmed to the trains that reach the airport and kept as JSON:
/// public data, shared by everyone, refreshed when the agency publishes a new one.
/// </summary>
public class TransitTimetable
{
    public string Agency { get; set; } = "";
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    /// <summary>When this copy was downloaded.</summary>
    public DateTime FetchedUtc { get; set; }
    /// <summary>When the agency was last asked for a newer one.</summary>
    public DateTime CheckedUtc { get; set; }
    public string Json { get; set; } = "";
}

/// <summary>A flight number whose carrier you changed (L8): any other is United Express. Kept for next month's schedule too.</summary>
public class CarrierOverride
{
    public Guid HouseholdId { get; set; }
    public required string Flight { get; set; }
    /// <summary>"UA", "DL", "AA" or "AS".</summary>
    public required string Carrier { get; set; }
}

/// <summary>
/// One of your legs that live flight data follows (plan 5.4, L7, DECISIONS.md 412): from the schedule, then filled in by the
/// flight-data service. Its tail (the service's, the schedule's or yours), its times as flown, the plane coming in for it,
/// and whether the plane stays overnight. Kept after the flight as your logbook's actual times.
/// </summary>
public class LegWatch
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    /// <summary>The leg's date and times as the schedule prints them (local at each airport).</summary>
    public DateOnly Date { get; set; }
    public int Seq { get; set; }
    public required string Flight { get; set; }
    public required string Origin { get; set; }
    public required string Destination { get; set; }
    public TimeOnly Departure { get; set; }
    public TimeOnly Arrival { get; set; }
    public bool Deadhead { get; set; }
    /// <summary>The duty day's last leg, and whether it ends where the trip started.</summary>
    public bool LastOfDay { get; set; }
    public bool EndsAtBase { get; set; }
    /// <summary>The day's report, about, in UTC: watching starts 12 hours before it.</summary>
    public DateTime ReportUtc { get; set; }
    public string? PlannedTail { get; set; }
    public string? LiveTail { get; set; }
    /// <summary>The tail before the latest change, for "Changed from".</summary>
    public string? TailFrom { get; set; }
    public DateTime? TailChangedUtc { get; set; }
    /// <summary>Yours: it wins until the flight leaves.</summary>
    public string? OverrideTail { get; set; }
    public string? AircraftType { get; set; }
    /// <summary>What this plane is (L13), by its tail, from the FAA registry.</summary>
    public string? TailType { get; set; }
    /// <summary>From the schedule (L8): its fleet code and block time, before any flight data.</summary>
    public string? ScheduleAircraft { get; set; }
    public int? BlockMinutes { get; set; }
    /// <summary>The gates and terminals at each end, as the flight data last had them (L13).</summary>
    public string? GateOrigin { get; set; }
    public string? TerminalOrigin { get; set; }
    public string? GateDestination { get; set; }
    public string? TerminalDestination { get; set; }
    /// <summary>The cruise altitude filed for it, in feet, when the flight data has it (L13).</summary>
    public int? FiledFeet { get; set; }
    /// <summary>
    /// The climb and descent rates its track showed once flown (feet a minute), for the next legs' timing (DECISIONS.md 471).
    /// 0 means the track couldn't tell; null not looked at yet.
    /// </summary>
    public int? ClimbFpm { get; set; }
    public int? DescentFpm { get; set; }
    /// <summary>Holding you entered (L13): unscheduled ground time over 30 minutes with passengers on board, paid flat by the minute.</summary>
    public int? HoldingMinutes { get; set; }
    /// <summary>A personal flight you're riding on (L13), not from your schedule: watched as a passenger, never paid.</summary>
    public bool Personal { get; set; }
    /// <summary>The full flight number to look up ("UA1234"), for a personal flight; your airline's code plus the number otherwise.</summary>
    public string? Ident { get; set; }
    /// <summary>The airline the flight is sold as ("UA"), from the flight data's codeshares (DECISIONS.md 465).</summary>
    public string? SoldAs { get; set; }
    /// <summary>When the top-of-descent RON reminder went (L8).</summary>
    public DateTime? RonRemindedUtc { get; set; }
    public string? FaFlightId { get; set; }
    public string? Status { get; set; }
    public bool Cancelled { get; set; }
    public string? OriginZone { get; set; }
    public string? DestinationZone { get; set; }
    public DateTime? ScheduledOutUtc { get; set; }
    public DateTime? EstimatedOutUtc { get; set; }
    public DateTime? ActualOutUtc { get; set; }
    public DateTime? ActualOffUtc { get; set; }
    /// <summary>The service's estimates for takeoff and landing (L8): the landing moves with winds and routing.</summary>
    public DateTime? EstimatedOffUtc { get; set; }
    public DateTime? EstimatedOnUtc { get; set; }
    public DateTime? ActualOnUtc { get; set; }
    public DateTime? ScheduledInUtc { get; set; }
    public DateTime? EstimatedInUtc { get; set; }
    public DateTime? ActualInUtc { get; set; }
    /// <summary>The plane's flight before this one, while it's on its way.</summary>
    public string? InboundFaFlightId { get; set; }
    public string? InboundIdent { get; set; }
    public string? InboundOrigin { get; set; }
    public DateTime? InboundScheduledInUtc { get; set; }
    public DateTime? InboundEstimatedInUtc { get; set; }
    public DateTime? InboundActualOffUtc { get; set; }
    public DateTime? InboundActualInUtc { get; set; }
    /// <summary>The arrival last told about: a new push only when it moves 15 minutes or more past this.</summary>
    public DateTime? InboundAlertedInUtc { get; set; }
    /// <summary>From the data: "yes" when the plane's next flight is the next day after 4 hours or more, "no" otherwise.</summary>
    public string? Ron { get; set; }
    public string? RonNextFlight { get; set; }
    public DateTime? RonNextOutUtc { get; set; }
    public int RonTries { get; set; }
    /// <summary>Yours: "yes" or "no", over the data and the guess.</summary>
    public string? RonMark { get; set; }
    public List<string> RonChecked { get; set; } = [];
    public DateTime? CheckedUtc { get; set; }
    public DateTime? NextCheckUtc { get; set; }
    public DateTime? RonCheckUtc { get; set; }
    /// <summary>
    /// A flight that isn't on your schedule (Flight Search): "search" (looked up, kept a day), "track" (in My Flights'
    /// Tracking until a day after it lands) or "added" (added to your flights from a search: a personal flight). Null for
    /// your schedule's legs and personal flights you typed.
    /// </summary>
    public string? Watch { get; set; }
    public DateTime? SearchedUtc { get; set; }
    /// <summary>When the path it had flown so far was loaded from the flight data, once.</summary>
    public DateTime? TrackLoadedUtc { get; set; }
    /// <summary>The filed route's waypoints as JSON ([[lat, lon], ...]), from the flight data once it's filed.</summary>
    public string? Route { get; set; }
    public DateTime? RouteCheckedUtc { get; set; }
    public int RouteTries { get; set; }
}

/// <summary>What flight data cost this month (L7), in thousandths of a dollar, for the monthly cap. One row a month.</summary>
public class FlightDataUsage
{
    /// <summary>"2027-02".</summary>
    public required string Month { get; set; }
    public int Mils { get; set; }
    public int Calls { get; set; }
}

/// <summary>
/// An overnight city and hotel (plan 5.4, DECISIONS.md 391), kept across trips: your rating, what it has (breakfast, the
/// shuttle, a microwave, a fridge, a gym, a pool; DECISIONS.md 462), notes and where it is on the map. Made the first time
/// a schedule puts you there. Every field is optional.
/// </summary>
public class Overnight
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Airport { get; set; }
    /// <summary>As the schedule prints it (cut short), or "" when it says Tbd or nothing.</summary>
    public required string Hotel { get; set; }
    /// <summary>The amenity ticks from before DECISIONS.md 462 (gym, pool, breakfast, shuttle, laundry, kitchenette): kept, no longer shown.</summary>
    public string Amenities { get; set; } = "";
    /// <summary>The front desk's phone.</summary>
    public string? HotelPhone { get; set; }
    /// <summary>"free", "paid" or "none".</summary>
    public string? Breakfast { get; set; }
    /// <summary>When it's served, as you type it ("6–9:30").</summary>
    public string? BreakfastTimes { get; set; }
    /// <summary>The breakfast, 1 to 5.</summary>
    public int? BreakfastRating { get; set; }
    /// <summary>"hotel" (the hotel runs it: call the hotel) or "third" (a company: ShuttleName and ShuttlePhone).</summary>
    public string? ShuttleBy { get; set; }
    public string? ShuttleName { get; set; }
    public string? ShuttlePhone { get; set; }
    /// <summary>"room" (in the room), "hotel" (somewhere in the hotel: see MicrowaveWhere) or "none".</summary>
    public string? Microwave { get; set; }
    public string? MicrowaveWhere { get; set; }
    /// <summary>"room" or "none".</summary>
    public string? Fridge { get; set; }
    /// <summary>"yes" (see GymEquipment) or "none".</summary>
    public string? Gym { get; set; }
    public string? GymEquipment { get; set; }
    /// <summary>"yes" or "none".</summary>
    public string? Pool { get; set; }
    public string? Notes { get; set; }
    public double? Lat { get; set; }
    public double? Lon { get; set; }
    /// <summary>Your own rating of the hotel, 1 to 5 (L13).</summary>
    public int? Rating { get; set; }
    /// <summary>When the hotel was looked up on OpenStreetMap (L13): once, found or not.</summary>
    public DateTime? LookedUpUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// A flight you're taking for yourself (L13): by its number and date, with where and when. Shown in Flights and Days,
/// watched live as a passenger, and never in pay or work stats. TripId and Chosen are left from standby options, removed
/// (DECISIONS.md 467): each flight is its own trip and chosen now.
/// </summary>
public class PersonalFlight
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid TripId { get; set; }
    public DateOnly Date { get; set; }
    /// <summary>Airline code and number, like "UA1234".</summary>
    public required string Ident { get; set; }
    public required string Origin { get; set; }
    public required string Destination { get; set; }
    /// <summary>Local at each airport, as the airline posts them.</summary>
    public TimeOnly Departure { get; set; }
    public TimeOnly Arrival { get; set; }
    public bool Chosen { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>A friend whose flights you follow (L13): a push when each one lands, while they share their flights with you.</summary>
public class FriendFollow
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid FriendId { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// Where your plane was, each time the app looked while your flight was in the air (L13): the live line on the altitude
/// graph. Kept with the leg and gone with it.
/// </summary>
public class LegTrackPoint
{
    public Guid Id { get; set; }
    public Guid LegWatchId { get; set; }
    public DateTime SeenUtc { get; set; }
    public int AltitudeFeet { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
}

/// <summary>
/// When the hotel van leaves on one night away (L13): you find out at check-in, so it's typed after you land. Kept with how
/// long before the next report it was, so the next stay at that hotel is prefilled with the same gap.
/// </summary>
/// <summary>
/// What a plane is, by tail (L13): the FAA registry's model, looked up once, and the app's type for it. A failed lookup
/// (no model) is tried again after a day.
/// </summary>
public class TailAircraft
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public required string Tail { get; set; }
    /// <summary>The registry's model ("CL-600-2C11"), or null when it couldn't be had.</summary>
    public string? Model { get; set; }
    /// <summary>The app's type for the model ("CRJ550"), or null for one it doesn't know.</summary>
    public string? Type { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public class VanTime
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    /// <summary>The duty day the night follows.</summary>
    public DateOnly Night { get; set; }
    public Guid OvernightId { get; set; }
    public DateTime VanUtc { get; set; }
    /// <summary>Minutes from the van to the next day's report.</summary>
    public int MinutesBeforeReport { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>A place you saved on an overnight: food, coffee, gym, a walk, a shop. Pinned on the map if you placed it.</summary>
public class OvernightPlace
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid OvernightId { get; set; }
    public required string Name { get; set; }
    /// <summary>food, coffee, gym, walk, shop or other. No longer asked or shown (DECISIONS.md 462): new places are "other".</summary>
    public required string Kind { get; set; }
    public string? Notes { get; set; }
    public double? Lat { get; set; }
    public double? Lon { get; set; }
    /// <summary>Go back? yes, maybe or no. No longer asked or shown (DECISIONS.md 462); kept as it was.</summary>
    public string? GoBack { get; set; }
    public DateTime CreatedUtc { get; set; }
}
