using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class LiveFlightService : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BlockMinutes",
                table: "LegWatches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EstimatedOffUtc",
                table: "LegWatches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EstimatedOnUtc",
                table: "LegWatches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RonRemindedUtc",
                table: "LegWatches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScheduleAircraft",
                table: "LegWatches",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ServiceBand",
                table: "LegWatches",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BoardingMinutes",
                table: "FlightSettings",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "ClimbMinutes",
                table: "FlightSettings",
                type: "integer",
                nullable: false,
                defaultValue: 20);

            migrationBuilder.AddColumn<int>(
                name: "DescentMinutes",
                table: "FlightSettings",
                type: "integer",
                nullable: false,
                defaultValue: 25);

            migrationBuilder.AddColumn<int>(
                name: "TaxiInMinutes",
                table: "FlightSettings",
                type: "integer",
                nullable: false,
                defaultValue: 8);

            migrationBuilder.AddColumn<int>(
                name: "TaxiOutMinutes",
                table: "FlightSettings",
                type: "integer",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.CreateTable(
                name: "CarrierOverrides",
                columns: table => new
                {
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    Flight = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Carrier = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CarrierOverrides", x => new { x.HouseholdId, x.Flight });
                    table.ForeignKey(
                        name: "FK_CarrierOverrides_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ServiceRuleSets",
                columns: table => new
                {
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    Source = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Revision = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    RevisionDate = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Json = table.Column<string>(type: "text", nullable: false),
                    LoadedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceRuleSets", x => x.HouseholdId);
                    table.ForeignKey(
                        name: "FK_ServiceRuleSets_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CarrierOverrides");

            migrationBuilder.DropTable(
                name: "ServiceRuleSets");

            migrationBuilder.DropColumn(
                name: "BlockMinutes",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "EstimatedOffUtc",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "EstimatedOnUtc",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "RonRemindedUtc",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "ScheduleAircraft",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "ServiceBand",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "BoardingMinutes",
                table: "FlightSettings");

            migrationBuilder.DropColumn(
                name: "ClimbMinutes",
                table: "FlightSettings");

            migrationBuilder.DropColumn(
                name: "DescentMinutes",
                table: "FlightSettings");

            migrationBuilder.DropColumn(
                name: "TaxiInMinutes",
                table: "FlightSettings");

            migrationBuilder.DropColumn(
                name: "TaxiOutMinutes",
                table: "FlightSettings");
        }
    }
}
