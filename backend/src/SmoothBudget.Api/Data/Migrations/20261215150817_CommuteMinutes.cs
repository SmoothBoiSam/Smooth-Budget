using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class CommuteMinutes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "MinutesFromAirport",
                table: "CommuteSettings",
                newName: "MinutesBeforeReport");

            migrationBuilder.RenameColumn(
                name: "BufferMinutes",
                table: "CommuteSettings",
                newName: "MinutesAfterRelease");

            // The minutes now mean: leave 10 before the train, at the airport 20 before report, 30 from release to the
            // train home (DECISIONS.md 418). Settings saved the day the planner shipped take those.
            migrationBuilder.Sql("UPDATE \"CommuteSettings\" SET \"MinutesToStation\" = 10, \"MinutesBeforeReport\" = 20, \"MinutesAfterRelease\" = 30;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "MinutesBeforeReport",
                table: "CommuteSettings",
                newName: "MinutesFromAirport");

            migrationBuilder.RenameColumn(
                name: "MinutesAfterRelease",
                table: "CommuteSettings",
                newName: "BufferMinutes");
        }
    }
}
