using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class QuestsRework : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AutoKey",
                table: "UserTasks",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "MilestoneId",
                table: "UserTasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Order",
                table: "UserTasks",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "QuestId",
                table: "UserTasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PayDate",
                table: "Quests",
                type: "date",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserTasks_MilestoneId",
                table: "UserTasks",
                column: "MilestoneId");

            migrationBuilder.CreateIndex(
                name: "IX_UserTasks_QuestId",
                table: "UserTasks",
                column: "QuestId");

            migrationBuilder.CreateIndex(
                name: "IX_Quests_HouseholdId_PayDate",
                table: "Quests",
                columns: new[] { "HouseholdId", "PayDate" },
                unique: true,
                filter: "\"PayDate\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_UserTasks_Milestones_MilestoneId",
                table: "UserTasks",
                column: "MilestoneId",
                principalTable: "Milestones",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_UserTasks_Quests_QuestId",
                table: "UserTasks",
                column: "QuestId",
                principalTable: "Quests",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // Quests rework (DECISIONS.md 420): a habit becomes a quest you made with a weekly repeating task; a quest from
            // a card or loan is a debt quest. Savings goals get their quests the first time Quests looks.
            migrationBuilder.Sql("""
                INSERT INTO "UserTasks" ("Id", "HouseholdId", "CreatedByUserId", "Title", "Repeat", "Due", "RepeatFrom", "QuestId", "Order", "CreatedUtc")
                SELECT gen_random_uuid(), "HouseholdId", "CreatedByUserId", left("Name", 80), 'weekly', CURRENT_DATE, CURRENT_DATE, "Id", 0, now() at time zone 'utc'
                FROM "Quests" WHERE "Kind" = 'habit' AND "DoneUtc" IS NULL;
                UPDATE "Quests" SET "Kind" = 'manual' WHERE "Kind" IN ('custom', 'habit');
                UPDATE "Quests" SET "Kind" = 'debt' WHERE "Kind" = 'payoff';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_UserTasks_Milestones_MilestoneId",
                table: "UserTasks");

            migrationBuilder.DropForeignKey(
                name: "FK_UserTasks_Quests_QuestId",
                table: "UserTasks");

            migrationBuilder.DropIndex(
                name: "IX_UserTasks_MilestoneId",
                table: "UserTasks");

            migrationBuilder.DropIndex(
                name: "IX_UserTasks_QuestId",
                table: "UserTasks");

            migrationBuilder.DropIndex(
                name: "IX_Quests_HouseholdId_PayDate",
                table: "Quests");

            migrationBuilder.DropColumn(
                name: "AutoKey",
                table: "UserTasks");

            migrationBuilder.DropColumn(
                name: "MilestoneId",
                table: "UserTasks");

            migrationBuilder.DropColumn(
                name: "Order",
                table: "UserTasks");

            migrationBuilder.DropColumn(
                name: "QuestId",
                table: "UserTasks");

            migrationBuilder.DropColumn(
                name: "PayDate",
                table: "Quests");

            migrationBuilder.Sql("""UPDATE "Quests" SET "Kind" = 'custom' WHERE "Kind" = 'manual'; UPDATE "Quests" SET "Kind" = 'payoff' WHERE "Kind" = 'debt'; DELETE FROM "Quests" WHERE "Kind" = 'payperiod';""");
        }
    }
}
