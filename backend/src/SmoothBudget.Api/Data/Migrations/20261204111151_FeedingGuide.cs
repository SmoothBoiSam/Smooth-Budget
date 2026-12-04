using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FeedingGuide : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "GuideRowId",
                table: "Pets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NoHandleDays",
                table: "Pets",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FeedingGuideRows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    PetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sort = table.Column<int>(type: "integer", nullable: false),
                    AgeFrom = table.Column<decimal>(type: "numeric(9,1)", precision: 9, scale: 1, nullable: true),
                    AgeTo = table.Column<decimal>(type: "numeric(9,1)", precision: 9, scale: 1, nullable: true),
                    LengthFrom = table.Column<decimal>(type: "numeric(9,1)", precision: 9, scale: 1, nullable: true),
                    LengthTo = table.Column<decimal>(type: "numeric(9,1)", precision: 9, scale: 1, nullable: true),
                    WeightFrom = table.Column<decimal>(type: "numeric(9,1)", precision: 9, scale: 1, nullable: true),
                    WeightTo = table.Column<decimal>(type: "numeric(9,1)", precision: 9, scale: 1, nullable: true),
                    Prey = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    PreyWeight = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    EveryFrom = table.Column<int>(type: "integer", nullable: false),
                    EveryTo = table.Column<int>(type: "integer", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedingGuideRows", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FeedingGuideRows_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FeedingGuideRows_Pets_PetId",
                        column: x => x.PetId,
                        principalTable: "Pets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FeedingGuideRows_HouseholdId_PetId",
                table: "FeedingGuideRows",
                columns: new[] { "HouseholdId", "PetId" });

            migrationBuilder.CreateIndex(
                name: "IX_FeedingGuideRows_PetId",
                table: "FeedingGuideRows",
                column: "PetId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FeedingGuideRows");

            migrationBuilder.DropColumn(
                name: "GuideRowId",
                table: "Pets");

            migrationBuilder.DropColumn(
                name: "NoHandleDays",
                table: "Pets");
        }
    }
}
