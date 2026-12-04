using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class MonthlyAmounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "TargetDate",
                table: "SavingsGoals",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ExtraAuto",
                table: "Households",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "ExtraPercent",
                table: "DebtAccounts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MonthlyCents",
                table: "DebtAccounts",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PayoffBy",
                table: "DebtAccounts",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ExtraPercent",
                table: "Accounts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MonthlyCents",
                table: "Accounts",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TargetDate",
                table: "SavingsGoals");

            migrationBuilder.DropColumn(
                name: "ExtraAuto",
                table: "Households");

            migrationBuilder.DropColumn(
                name: "ExtraPercent",
                table: "DebtAccounts");

            migrationBuilder.DropColumn(
                name: "MonthlyCents",
                table: "DebtAccounts");

            migrationBuilder.DropColumn(
                name: "PayoffBy",
                table: "DebtAccounts");

            migrationBuilder.DropColumn(
                name: "ExtraPercent",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "MonthlyCents",
                table: "Accounts");
        }
    }
}
