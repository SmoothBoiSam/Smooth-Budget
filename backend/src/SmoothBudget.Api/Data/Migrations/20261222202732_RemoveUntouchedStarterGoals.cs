using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveUntouchedStarterGoals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The rainy-day fund isn't made for you any more (DECISIONS.md 459). One the app made and nobody touched (still
            // $1,000, tracked by hand at $0, no account, no date, not a demo's) goes, with its Savings Quest.
            const string untouched = """
                select g."Id" from "SavingsGoals" g join "Households" h on h."Id" = g."HouseholdId"
                where g."IsStarter" and g."Name" = 'Rainy-day fund' and g."TargetCents" = 100000 and g."AccountId" is null
                  and g."ManualSavedCents" = 0 and g."TargetDate" is null and h."DemoUntilUtc" is null
                """;
            migrationBuilder.Sql($"""delete from "Quests" where "Kind" = 'savings' and "SavingsGoalId" in ({untouched});""");
            migrationBuilder.Sql($"""delete from "SavingsGoals" where "Id" in ({untouched});""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
