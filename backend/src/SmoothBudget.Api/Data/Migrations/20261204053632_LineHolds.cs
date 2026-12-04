using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class LineHolds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "DebtHeldCents",
                table: "BudgetMonths",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DebtHeldFixed",
                table: "BudgetMonths",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "SavingsHeldCents",
                table: "BudgetMonths",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SavingsHeldFixed",
                table: "BudgetMonths",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DebtHeldCents",
                table: "BudgetMonths");

            migrationBuilder.DropColumn(
                name: "DebtHeldFixed",
                table: "BudgetMonths");

            migrationBuilder.DropColumn(
                name: "SavingsHeldCents",
                table: "BudgetMonths");

            migrationBuilder.DropColumn(
                name: "SavingsHeldFixed",
                table: "BudgetMonths");
        }
    }
}
