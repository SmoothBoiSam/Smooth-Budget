using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class CrewReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CrewAliases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    CrewMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrewAliases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CrewAliases_CrewMembers_CrewMemberId",
                        column: x => x.CrewMemberId,
                        principalTable: "CrewMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CrewAliases_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CrewReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Month = table.Column<int>(type: "integer", nullable: false),
                    PairingKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CrewMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContentEncrypted = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                    Rating = table.Column<int>(type: "integer", nullable: true),
                    Skipped = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrewReviews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CrewReviews_CrewMembers_CrewMemberId",
                        column: x => x.CrewMemberId,
                        principalTable: "CrewMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CrewReviews_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CrewAliases_CrewMemberId",
                table: "CrewAliases",
                column: "CrewMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_CrewAliases_HouseholdId_NameKey",
                table: "CrewAliases",
                columns: new[] { "HouseholdId", "NameKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CrewReviews_CrewMemberId",
                table: "CrewReviews",
                column: "CrewMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_CrewReviews_HouseholdId_CrewMemberId",
                table: "CrewReviews",
                columns: new[] { "HouseholdId", "CrewMemberId" });

            migrationBuilder.CreateIndex(
                name: "IX_CrewReviews_HouseholdId_Year_Month_PairingKey_CrewMemberId",
                table: "CrewReviews",
                columns: new[] { "HouseholdId", "Year", "Month", "PairingKey", "CrewMemberId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CrewAliases");

            migrationBuilder.DropTable(
                name: "CrewReviews");
        }
    }
}
