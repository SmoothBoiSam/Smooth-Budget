using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FlightsRework : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LookedUpUtc",
                table: "Overnights",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Rating",
                table: "Overnights",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FiledFeet",
                table: "LegWatches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GateDestination",
                table: "LegWatches",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GateOrigin",
                table: "LegWatches",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HoldingMinutes",
                table: "LegWatches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Ident",
                table: "LegWatches",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Personal",
                table: "LegWatches",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "TerminalDestination",
                table: "LegWatches",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TerminalOrigin",
                table: "LegWatches",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FriendFollows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    FriendId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FriendFollows", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FriendFollows_Friends_FriendId",
                        column: x => x.FriendId,
                        principalTable: "Friends",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FriendFollows_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LegTrackPoints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LegWatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    SeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AltitudeFeet = table.Column<int>(type: "integer", nullable: false),
                    Lat = table.Column<double>(type: "double precision", nullable: false),
                    Lon = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegTrackPoints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LegTrackPoints_LegWatches_LegWatchId",
                        column: x => x.LegWatchId,
                        principalTable: "LegWatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PersonalFlights",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    TripId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Ident = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Origin = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    Destination = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    Departure = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    Arrival = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    Chosen = table.Column<bool>(type: "boolean", nullable: false),
                    Note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonalFlights", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PersonalFlights_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VanTimes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    Night = table.Column<DateOnly>(type: "date", nullable: false),
                    OvernightId = table.Column<Guid>(type: "uuid", nullable: false),
                    VanUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    MinutesBeforeReport = table.Column<int>(type: "integer", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VanTimes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VanTimes_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_VanTimes_Overnights_OvernightId",
                        column: x => x.OvernightId,
                        principalTable: "Overnights",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FriendFollows_FriendId",
                table: "FriendFollows",
                column: "FriendId");

            migrationBuilder.CreateIndex(
                name: "IX_FriendFollows_HouseholdId_FriendId",
                table: "FriendFollows",
                columns: new[] { "HouseholdId", "FriendId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LegTrackPoints_LegWatchId_SeenUtc",
                table: "LegTrackPoints",
                columns: new[] { "LegWatchId", "SeenUtc" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PersonalFlights_HouseholdId_Date",
                table: "PersonalFlights",
                columns: new[] { "HouseholdId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_VanTimes_HouseholdId_Night",
                table: "VanTimes",
                columns: new[] { "HouseholdId", "Night" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VanTimes_OvernightId",
                table: "VanTimes",
                column: "OvernightId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FriendFollows");

            migrationBuilder.DropTable(
                name: "LegTrackPoints");

            migrationBuilder.DropTable(
                name: "PersonalFlights");

            migrationBuilder.DropTable(
                name: "VanTimes");

            migrationBuilder.DropColumn(
                name: "LookedUpUtc",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "Rating",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "FiledFeet",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "GateDestination",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "GateOrigin",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "HoldingMinutes",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "Ident",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "Personal",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "TerminalDestination",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "TerminalOrigin",
                table: "LegWatches");
        }
    }
}
