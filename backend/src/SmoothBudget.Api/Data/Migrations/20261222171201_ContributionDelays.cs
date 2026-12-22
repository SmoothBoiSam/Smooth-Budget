using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ContributionDelays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ContributionDelays",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrangementId = table.Column<Guid>(type: "uuid", nullable: false),
                    MonthStart = table.Column<DateOnly>(type: "date", nullable: false),
                    ComingBy = table.Column<DateOnly>(type: "date", nullable: true),
                    Declined = table.Column<bool>(type: "boolean", nullable: false),
                    CarryCents = table.Column<long>(type: "bigint", nullable: false),
                    DeclinedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContributionDelays", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ContributionDelays_PartnerArrangements_ArrangementId",
                        column: x => x.ArrangementId,
                        principalTable: "PartnerArrangements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ContributionDelays_ArrangementId_MonthStart",
                table: "ContributionDelays",
                columns: new[] { "ArrangementId", "MonthStart" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContributionDelays_HouseholdId",
                table: "ContributionDelays",
                column: "HouseholdId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ContributionDelays");
        }
    }
}
