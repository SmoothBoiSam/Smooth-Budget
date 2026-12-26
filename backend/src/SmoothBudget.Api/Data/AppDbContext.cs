using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace SmoothBudget.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options), IDataProtectionKeyContext
{
    /// <summary>The keys that sign login cookies, kept in the database so you stay signed in across deploys.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<Household> Households => Set<Household>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<BudgetMonth> BudgetMonths => Set<BudgetMonth>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<PlaidItem> PlaidItems => Set<PlaidItem>();
    public DbSet<BudgetMonthCategory> BudgetMonthCategories => Set<BudgetMonthCategory>();
    public DbSet<SweepTask> SweepTasks => Set<SweepTask>();
    public DbSet<DebtAccount> DebtAccounts => Set<DebtAccount>();
    public DbSet<RecurringItem> RecurringItems => Set<RecurringItem>();
    public DbSet<PartnerArrangement> PartnerArrangements => Set<PartnerArrangement>();
    public DbSet<ContributionDelay> ContributionDelays => Set<ContributionDelay>();
    public DbSet<SavingsGoal> SavingsGoals => Set<SavingsGoal>();
    public DbSet<PayProfile> PayProfiles => Set<PayProfile>();
    public DbSet<ScheduleMonth> ScheduleMonths => Set<ScheduleMonth>();
    public DbSet<PayStub> PayStubs => Set<PayStub>();
    public DbSet<PayPeriodForecast> PayPeriodForecasts => Set<PayPeriodForecast>();
    public DbSet<ExpectedIncome> ExpectedIncomes => Set<ExpectedIncome>();
    public DbSet<PaydayChecklistItem> PaydayChecklistItems => Set<PaydayChecklistItem>();
    public DbSet<PushDevice> PushDevices => Set<PushDevice>();
    public DbSet<NotificationLog> NotificationLogs => Set<NotificationLog>();
    public DbSet<Friend> Friends => Set<Friend>();
    public DbSet<FriendInvite> FriendInvites => Set<FriendInvite>();
    public DbSet<HouseholdLink> HouseholdLinks => Set<HouseholdLink>();
    public DbSet<ConnectionShare> ConnectionShares => Set<ConnectionShare>();
    public DbSet<Pet> Pets => Set<Pet>();
    public DbSet<CareRoutine> CareRoutines => Set<CareRoutine>();
    public DbSet<CareLog> CareLogs => Set<CareLog>();
    public DbSet<FeedingGuideRow> FeedingGuideRows => Set<FeedingGuideRow>();
    public DbSet<CareAssignment> CareAssignments => Set<CareAssignment>();
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();
    public DbSet<CalendarFeed> CalendarFeeds => Set<CalendarFeed>();
    public DbSet<UserTask> UserTasks => Set<UserTask>();
    public DbSet<TaskSnooze> TaskSnoozes => Set<TaskSnooze>();
    public DbSet<Quest> Quests => Set<Quest>();
    public DbSet<Milestone> Milestones => Set<Milestone>();
    public DbSet<QuestCheckIn> QuestCheckIns => Set<QuestCheckIn>();
    public DbSet<XpEntry> XpEntries => Set<XpEntry>();
    public DbSet<CrewMember> CrewMembers => Set<CrewMember>();
    public DbSet<TripCrewSeat> TripCrewSeats => Set<TripCrewSeat>();
    public DbSet<CrewReview> CrewReviews => Set<CrewReview>();
    public DbSet<CrewAlias> CrewAliases => Set<CrewAlias>();
    public DbSet<FlightSettings> FlightSettings => Set<FlightSettings>();
    public DbSet<Overnight> Overnights => Set<Overnight>();
    public DbSet<LegWatch> LegWatches => Set<LegWatch>();
    public DbSet<FlightDataUsage> FlightDataUsage => Set<FlightDataUsage>();
    public DbSet<CarrierOverride> CarrierOverrides => Set<CarrierOverride>();
    public DbSet<CommuteSettings> CommuteSettings => Set<CommuteSettings>();
    public DbSet<TransitTimetable> TransitTimetables => Set<TransitTimetable>();
    public DbSet<OvernightPlace> OvernightPlaces => Set<OvernightPlace>();
    public DbSet<VanTime> VanTimes => Set<VanTime>();
    public DbSet<TailAircraft> TailAircraft => Set<TailAircraft>();
    public DbSet<LegTrackPoint> LegTrackPoints => Set<LegTrackPoint>();
    public DbSet<PersonalFlight> PersonalFlights => Set<PersonalFlight>();
    public DbSet<FriendFollow> FriendFollows => Set<FriendFollow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<Household>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.TimeZoneId).HasMaxLength(64);
            e.Property(x => x.PartnerName).HasMaxLength(100);
            e.Property(x => x.DisplayName).HasMaxLength(60);
            e.HasMany(x => x.Users).WithOne(u => u.Household).HasForeignKey(u => u.HouseholdId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Account>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Mask).HasMaxLength(4);
            e.Property(x => x.Nickname).HasMaxLength(AccountNames.MaxNickname);
            e.Property(x => x.PlaidAccountId).HasMaxLength(100);
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.PlaidItem).WithMany().HasForeignKey(x => x.PlaidItemId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.PlaidAccountId).IsUnique().HasFilter("\"PlaidAccountId\" IS NOT NULL");
        });

        b.Entity<PlaidItem>(e =>
        {
            e.Property(x => x.PlaidItemId).HasMaxLength(100);
            e.Property(x => x.InstitutionId).HasMaxLength(50);
            e.Property(x => x.InstitutionName).HasMaxLength(200);
            e.Property(x => x.StatusMessage).HasMaxLength(500);
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.PlaidItemId).IsUnique();
        });

        b.Entity<Category>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.SplitPercent).HasPrecision(5, 2);
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.HouseholdId, x.Name }).IsUnique();
        });

        b.Entity<Transaction>(e =>
        {
            e.Property(x => x.Merchant).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(300);
            e.Property(x => x.BankCategory).HasMaxLength(100);
            e.Property(x => x.BankCategoryPrimary).HasMaxLength(60);
            e.Property(x => x.BankConfidence).HasMaxLength(20);
            e.Property(x => x.CategoryReason).HasMaxLength(200);
            e.Property(x => x.Fingerprint).HasMaxLength(64);
            e.Property(x => x.SplitFactor).HasPrecision(5, 4);
            e.HasIndex(x => new { x.AccountId, x.Fingerprint });
            e.Property(x => x.PlaidTransactionId).HasMaxLength(100);
            e.HasIndex(x => x.PlaidTransactionId).IsUnique().HasFilter("\"PlaidTransactionId\" IS NOT NULL");
            e.HasOne(x => x.Friend).WithMany().HasForeignKey(x => x.FriendId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.DebtAccount).WithMany().HasForeignKey(x => x.DebtAccountId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.TransferAccount).WithMany().HasForeignKey(x => x.TransferAccountId).OnDelete(DeleteBehavior.SetNull);
            // No cascade: undoing an import deletes its rows explicitly (and keeps SQL Server's single-cascade-path rule happy).
            e.HasOne<ImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.SetNull);
            // The Home summary reads one household's transactions for one budget month.
            e.HasIndex(x => new { x.HouseholdId, x.Date });
        });

        b.Entity<ImportBatch>(e =>
        {
            e.Property(x => x.FileName).HasMaxLength(200);
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<BudgetMonth>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.HouseholdId, x.StartDate }).IsUnique();
            e.HasMany(x => x.Categories).WithOne().HasForeignKey(x => x.BudgetMonthId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<BudgetMonthCategory>(e =>
        {
            // NoAction: categories and months both cascade from the household; one path is enough.
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.BudgetMonthId, x.CategoryId }).IsUnique();
        });

        b.Entity<SweepTask>(e =>
        {
            e.Property(x => x.Destination).HasMaxLength(120);
            e.HasOne(x => x.BudgetMonth).WithMany().HasForeignKey(x => x.BudgetMonthId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.HouseholdId, x.DoneUtc });
        });

        b.Entity<PayProfile>(e => e.HasIndex(x => x.HouseholdId).IsUnique());
        b.Entity<ScheduleMonth>(e =>
        {
            e.Property(x => x.Source).HasMaxLength(10);
            e.HasIndex(x => new { x.HouseholdId, x.Year, x.Month }).IsUnique();
        });
        b.Entity<PayStub>(e => e.HasIndex(x => new { x.HouseholdId, x.PayDate }).IsUnique());
        b.Entity<PayPeriodForecast>(e =>
        {
            e.Property(x => x.ActualSource).HasMaxLength(10);
            e.HasIndex(x => new { x.HouseholdId, x.PayDate }).IsUnique();
        });
        b.Entity<ExpectedIncome>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => new { x.HouseholdId, x.ExpectedDate });
        });
        b.Entity<PaydayChecklistItem>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(200);
            e.HasIndex(x => new { x.HouseholdId, x.PayDate, x.Key }).IsUnique();
        });

        b.Entity<PushDevice>(e =>
        {
            e.Property(x => x.Endpoint).HasMaxLength(1000);
            e.Property(x => x.P256dh).HasMaxLength(200);
            e.Property(x => x.Auth).HasMaxLength(100);
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.Endpoint).IsUnique();
        });
        b.Entity<NotificationLog>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(200);
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.HouseholdId, x.Key }).IsUnique();
        });

        b.Entity<SavingsGoal>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.HouseholdId);
        });

        b.Entity<Friend>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.TransferName).HasMaxLength(100);
            e.HasIndex(x => x.HouseholdId);
            e.HasOne<HouseholdLink>().WithMany().HasForeignKey(x => x.LinkId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<FriendInvite>(e =>
        {
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.HouseholdId);
            e.HasOne<Friend>().WithMany().HasForeignKey(x => x.FriendId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<HouseholdLink>(e =>
        {
            e.HasIndex(x => x.HouseholdAId);
            e.HasIndex(x => x.HouseholdBId);
        });

        b.Entity<ConnectionShare>(e =>
        {
            e.Property(x => x.App).HasMaxLength(20);
            e.Property(x => x.ItemId).HasMaxLength(64);
            e.Property(x => x.Level).HasMaxLength(20);
            e.HasOne<HouseholdLink>().WithMany().HasForeignKey(x => x.LinkId).OnDelete(DeleteBehavior.Cascade);
            // One row per sharer, link, sub app and item: turning it on again reuses it.
            e.HasIndex(x => new { x.LinkId, x.HouseholdId, x.App, x.ItemId }).IsUnique().AreNullsDistinct(false);
            e.HasIndex(x => x.ToHouseholdId);
        });

        b.Entity<Pet>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Species).HasMaxLength(20);
            e.Property(x => x.Notes).HasMaxLength(500);
            e.HasIndex(x => x.HouseholdId);
        });

        b.Entity<CareRoutine>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Template).HasMaxLength(20);
            e.HasIndex(x => x.HouseholdId);
        });

        b.Entity<UserTask>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Title).HasMaxLength(80);
            e.Property(x => x.Notes).HasMaxLength(500);
            e.Property(x => x.Repeat).HasMaxLength(16);
            e.HasOne<Quest>().WithMany().HasForeignKey(x => x.QuestId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Milestone>().WithMany().HasForeignKey(x => x.MilestoneId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.HouseholdId);
            e.HasIndex(x => x.QuestId);
        });

        b.Entity<Quest>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Why).HasMaxLength(300);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.HasIndex(x => x.HouseholdId);
            // One pay period quest per payday.
            e.HasIndex(x => new { x.HouseholdId, x.PayDate }).IsUnique().HasFilter("\"PayDate\" IS NOT NULL");
        });

        b.Entity<Milestone>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Quest>().WithMany().HasForeignKey(x => x.QuestId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Title).HasMaxLength(80);
            e.HasIndex(x => new { x.HouseholdId, x.QuestId });
        });

        b.Entity<QuestCheckIn>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Quest>().WithMany().HasForeignKey(x => x.QuestId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.QuestId, x.Day }).IsUnique();
            e.HasIndex(x => x.HouseholdId);
        });

        b.Entity<XpEntry>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Key).HasMaxLength(120);
            e.Property(x => x.Label).HasMaxLength(120);
            e.HasIndex(x => new { x.HouseholdId, x.Key }).IsUnique();
        });

        b.Entity<CrewMember>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.NameKey).HasMaxLength(64);
            e.Property(x => x.NameEncrypted).HasMaxLength(400);
            e.HasIndex(x => new { x.HouseholdId, x.NameKey }).IsUnique();
        });

        b.Entity<TripCrewSeat>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CrewMember>().WithMany().HasForeignKey(x => x.CrewMemberId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.PairingKey).HasMaxLength(40);
            e.Property(x => x.Position).HasMaxLength(4);
            e.Property(x => x.Legs).HasMaxLength(100);
            e.HasIndex(x => new { x.HouseholdId, x.Year, x.Month });
        });

        b.Entity<CrewReview>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CrewMember>().WithMany().HasForeignKey(x => x.CrewMemberId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.PairingKey).HasMaxLength(40);
            e.Property(x => x.ContentEncrypted).HasMaxLength(8000);
            e.HasIndex(x => new { x.HouseholdId, x.Year, x.Month, x.PairingKey, x.CrewMemberId }).IsUnique();
            e.HasIndex(x => new { x.HouseholdId, x.CrewMemberId });
        });

        b.Entity<CrewAlias>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CrewMember>().WithMany().HasForeignKey(x => x.CrewMemberId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.NameKey).HasMaxLength(64);
            e.HasIndex(x => new { x.HouseholdId, x.NameKey }).IsUnique();
        });

        b.Entity<FlightSettings>(e =>
        {
            e.HasKey(x => x.HouseholdId);
            e.HasOne<Household>().WithOne().HasForeignKey<FlightSettings>(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.OperatorCode).HasMaxLength(4);
        });

        b.Entity<LegWatch>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            foreach (var p in new[] { "Flight", "PlannedTail", "LiveTail", "TailFrom", "OverrideTail", "AircraftType", "TailType", "ScheduleAircraft", "InboundIdent", "RonNextFlight", "Ident" })
                e.Property(p).HasMaxLength(12);
            foreach (var p in new[] { "Origin", "Destination", "InboundOrigin" })
                e.Property(p).HasMaxLength(4);
            foreach (var p in new[] { "FaFlightId", "InboundFaFlightId", "OriginZone", "DestinationZone", "Status" })
                e.Property(p).HasMaxLength(64);
            e.Property(x => x.Ron).HasMaxLength(4);
            e.Property(x => x.RonMark).HasMaxLength(4);
            e.Property(x => x.Watch).HasMaxLength(8);
            e.Property(x => x.SoldAs).HasMaxLength(2);
            e.HasIndex(x => new { x.HouseholdId, x.Date, x.Flight, x.Origin }).IsUnique();
            e.HasIndex(x => x.NextCheckUtc);
        });

        b.Entity<CommuteSettings>(e =>
        {
            e.HasKey(x => x.HouseholdId);
            e.HasOne<Household>().WithOne().HasForeignKey<CommuteSettings>(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.StationId).HasMaxLength(64);
            e.Property(x => x.StationName).HasMaxLength(120);
        });

        b.Entity<TransitTimetable>(e =>
        {
            e.HasKey(x => x.Agency);
            e.Property(x => x.Agency).HasMaxLength(20);
            e.Property(x => x.ETag).HasMaxLength(200);
            e.Property(x => x.LastModified).HasMaxLength(100);
        });

        b.Entity<CarrierOverride>(e =>
        {
            e.HasKey(x => new { x.HouseholdId, x.Flight });
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Flight).HasMaxLength(12);
            e.Property(x => x.Carrier).HasMaxLength(2);
        });

        b.Entity<FlightDataUsage>(e =>
        {
            e.HasKey(x => x.Month);
            e.Property(x => x.Month).HasMaxLength(7);
        });

        b.Entity<PersonalFlight>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Ident).HasMaxLength(10);
            e.Property(x => x.Origin).HasMaxLength(4);
            e.Property(x => x.Destination).HasMaxLength(4);
            e.Property(x => x.Note).HasMaxLength(200);
            e.HasIndex(x => new { x.HouseholdId, x.Date });
        });
        b.Entity<FriendFollow>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Friend>().WithMany().HasForeignKey(x => x.FriendId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.HouseholdId, x.FriendId }).IsUnique();
        });
        b.Entity<LegTrackPoint>(e =>
        {
            e.HasOne<LegWatch>().WithMany().HasForeignKey(x => x.LegWatchId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.LegWatchId, x.SeenUtc }).IsUnique();
        });
        b.Entity<TailAircraft>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Tail).HasMaxLength(12);
            e.Property(x => x.Model).HasMaxLength(40);
            e.Property(x => x.Type).HasMaxLength(12);
            e.HasIndex(x => new { x.HouseholdId, x.Tail }).IsUnique();
        });
        b.Entity<VanTime>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Overnight>().WithMany().HasForeignKey(x => x.OvernightId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.HouseholdId, x.Night }).IsUnique();
        });
        b.Entity<Overnight>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Airport).HasMaxLength(4);
            e.Property(x => x.Hotel).HasMaxLength(60);
            e.Property(x => x.Amenities).HasMaxLength(200);
            e.Property(x => x.ShuttlePhone).HasMaxLength(30);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.Property(x => x.HotelPhone).HasMaxLength(30);
            e.Property(x => x.Breakfast).HasMaxLength(8);
            e.Property(x => x.BreakfastTimes).HasMaxLength(60);
            e.Property(x => x.ShuttleBy).HasMaxLength(8);
            e.Property(x => x.ShuttleName).HasMaxLength(60);
            e.Property(x => x.Microwave).HasMaxLength(8);
            e.Property(x => x.MicrowaveWhere).HasMaxLength(100);
            e.Property(x => x.Fridge).HasMaxLength(8);
            e.Property(x => x.Gym).HasMaxLength(8);
            e.Property(x => x.GymEquipment).HasMaxLength(300);
            e.Property(x => x.Pool).HasMaxLength(8);
            e.HasIndex(x => new { x.HouseholdId, x.Airport, x.Hotel }).IsUnique();
        });

        b.Entity<OvernightPlace>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Overnight>().WithMany().HasForeignKey(x => x.OvernightId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Kind).HasMaxLength(12);
            e.Property(x => x.Notes).HasMaxLength(1000);
            e.Property(x => x.GoBack).HasMaxLength(8);
            e.HasIndex(x => new { x.HouseholdId, x.OvernightId });
        });

        b.Entity<TaskSnooze>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.TaskKey).HasMaxLength(200);
            e.HasIndex(x => new { x.UserId, x.TaskKey }).IsUnique();
            e.HasIndex(x => x.HouseholdId);
        });

        b.Entity<CalendarFeed>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.UserId).IsUnique();
        });

        b.Entity<CalendarEvent>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Title).HasMaxLength(80);
            // Local times, like the timeline's: no offset.
            e.Property(x => x.Start).HasColumnType("timestamp without time zone");
            e.Property(x => x.End).HasColumnType("timestamp without time zone");
            e.Property(x => x.Place).HasMaxLength(120);
            e.Property(x => x.Notes).HasMaxLength(1000);
            e.Property(x => x.Repeat).HasMaxLength(16);
            e.HasIndex(x => x.HouseholdId);
        });

        b.Entity<CareAssignment>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CareRoutine>().WithMany().HasForeignKey(x => x.RoutineId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.HouseholdId, x.RoutineId });
            e.HasIndex(x => x.ToHouseholdId);
        });

        b.Entity<CareLog>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Outcome).HasMaxLength(20);
            e.Property(x => x.Prey).HasMaxLength(60);
            e.Property(x => x.Notes).HasMaxLength(500);
            e.Property(x => x.ByName).HasMaxLength(60);
            e.Property(x => x.LengthInches).HasPrecision(6, 1);
            e.Property(x => x.WeightGrams).HasPrecision(9, 1);
            // A routine or pet that's deleted takes its log with it.
            e.HasOne<CareRoutine>().WithMany().HasForeignKey(x => x.RoutineId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Pet>().WithMany().HasForeignKey(x => x.PetId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.HouseholdId, x.On });
        });

        b.Entity<FeedingGuideRow>(e =>
        {
            e.HasOne<Household>().WithMany().HasForeignKey(x => x.HouseholdId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Pet>().WithMany().HasForeignKey(x => x.PetId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Prey).HasMaxLength(60);
            e.Property(x => x.PreyWeight).HasMaxLength(30);
            foreach (var p in new[] { nameof(FeedingGuideRow.AgeFrom), nameof(FeedingGuideRow.AgeTo), nameof(FeedingGuideRow.LengthFrom),
                         nameof(FeedingGuideRow.LengthTo), nameof(FeedingGuideRow.WeightFrom), nameof(FeedingGuideRow.WeightTo) })
                e.Property(p).HasPrecision(9, 1);
            e.HasIndex(x => new { x.HouseholdId, x.PetId });
        });

        b.Entity<PartnerArrangement>(e =>
        {
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Friend).WithMany().HasForeignKey(x => x.FriendId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.HouseholdId);
        });

        b.Entity<ContributionDelay>(e =>
        {
            e.HasOne<PartnerArrangement>().WithMany().HasForeignKey(x => x.ArrangementId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ArrangementId, x.MonthStart }).IsUnique();
            e.HasIndex(x => x.HouseholdId);
        });

        b.Entity<RecurringItem>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(200);
            e.Property(x => x.Name).HasMaxLength(120);
            e.HasIndex(x => new { x.HouseholdId, x.Key }).IsUnique();
        });

        b.Entity<DebtAccount>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.HouseholdId);
            e.HasIndex(x => x.AccountId).IsUnique();
        });
    }
}
