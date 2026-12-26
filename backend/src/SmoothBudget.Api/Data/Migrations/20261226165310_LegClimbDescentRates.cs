using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class LegClimbDescentRates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ClimbFpm",
                table: "LegWatches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DescentFpm",
                table: "LegWatches",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClimbFpm",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "DescentFpm",
                table: "LegWatches");
        }
    }
}
