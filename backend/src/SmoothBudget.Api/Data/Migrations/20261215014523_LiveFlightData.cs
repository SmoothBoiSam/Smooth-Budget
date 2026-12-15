using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class LiveFlightData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OperatorCode",
                table: "FlightSettings",
                type: "character varying(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RonAfterHour",
                table: "FlightSettings",
                type: "integer",
                nullable: false,
                defaultValue: 20);

            migrationBuilder.AddColumn<List<string>>(
                name: "RonChecklist",
                table: "FlightSettings",
                type: "text[]",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FlightDataUsage",
                columns: table => new
                {
                    Month = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Mils = table.Column<int>(type: "integer", nullable: false),
                    Calls = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FlightDataUsage", x => x.Month);
                });

            migrationBuilder.CreateTable(
                name: "LegWatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Seq = table.Column<int>(type: "integer", nullable: false),
                    Flight = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Origin = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    Destination = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    Departure = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    Arrival = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    Deadhead = table.Column<bool>(type: "boolean", nullable: false),
                    LastOfDay = table.Column<bool>(type: "boolean", nullable: false),
                    EndsAtBase = table.Column<bool>(type: "boolean", nullable: false),
                    ReportUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PlannedTail = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    LiveTail = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    TailFrom = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    TailChangedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OverrideTail = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    AircraftType = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    FaFlightId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Cancelled = table.Column<bool>(type: "boolean", nullable: false),
                    OriginZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    DestinationZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ScheduledOutUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EstimatedOutUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ActualOutUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ActualOffUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ActualOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ScheduledInUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EstimatedInUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ActualInUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    InboundFaFlightId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    InboundIdent = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    InboundOrigin = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    InboundScheduledInUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    InboundEstimatedInUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    InboundActualOffUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    InboundActualInUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    InboundAlertedInUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Ron = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    RonNextFlight = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    RonNextOutUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RonTries = table.Column<int>(type: "integer", nullable: false),
                    RonMark = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    RonChecked = table.Column<List<string>>(type: "text[]", nullable: false),
                    CheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NextCheckUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RonCheckUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegWatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LegWatches_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LegWatches_HouseholdId_Date_Flight_Origin",
                table: "LegWatches",
                columns: new[] { "HouseholdId", "Date", "Flight", "Origin" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LegWatches_NextCheckUtc",
                table: "LegWatches",
                column: "NextCheckUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FlightDataUsage");

            migrationBuilder.DropTable(
                name: "LegWatches");

            migrationBuilder.DropColumn(
                name: "OperatorCode",
                table: "FlightSettings");

            migrationBuilder.DropColumn(
                name: "RonAfterHour",
                table: "FlightSettings");

            migrationBuilder.DropColumn(
                name: "RonChecklist",
                table: "FlightSettings");
        }
    }
}
