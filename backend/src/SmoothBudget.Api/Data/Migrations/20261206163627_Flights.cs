using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Flights : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CrewMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameEncrypted = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    NameKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrewMembers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CrewMembers_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FlightSettings",
                columns: table => new
                {
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    LeaveMinutes = table.Column<int>(type: "integer", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FlightSettings", x => x.HouseholdId);
                    table.ForeignKey(
                        name: "FK_FlightSettings_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Overnights",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    Airport = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    Hotel = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Amenities = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ShuttlePhone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Lat = table.Column<double>(type: "double precision", nullable: true),
                    Lon = table.Column<double>(type: "double precision", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Overnights", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Overnights_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TripCrewSeats",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Month = table.Column<int>(type: "integer", nullable: false),
                    PairingKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CrewMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    Legs = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TripCrewSeats", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TripCrewSeats_CrewMembers_CrewMemberId",
                        column: x => x.CrewMemberId,
                        principalTable: "CrewMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TripCrewSeats_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OvernightPlaces",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HouseholdId = table.Column<Guid>(type: "uuid", nullable: false),
                    OvernightId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Kind = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Lat = table.Column<double>(type: "double precision", nullable: true),
                    Lon = table.Column<double>(type: "double precision", nullable: true),
                    GoBack = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OvernightPlaces", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OvernightPlaces_Households_HouseholdId",
                        column: x => x.HouseholdId,
                        principalTable: "Households",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_OvernightPlaces_Overnights_OvernightId",
                        column: x => x.OvernightId,
                        principalTable: "Overnights",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CrewMembers_HouseholdId_NameKey",
                table: "CrewMembers",
                columns: new[] { "HouseholdId", "NameKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OvernightPlaces_HouseholdId_OvernightId",
                table: "OvernightPlaces",
                columns: new[] { "HouseholdId", "OvernightId" });

            migrationBuilder.CreateIndex(
                name: "IX_OvernightPlaces_OvernightId",
                table: "OvernightPlaces",
                column: "OvernightId");

            migrationBuilder.CreateIndex(
                name: "IX_Overnights_HouseholdId_Airport_Hotel",
                table: "Overnights",
                columns: new[] { "HouseholdId", "Airport", "Hotel" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TripCrewSeats_CrewMemberId",
                table: "TripCrewSeats",
                column: "CrewMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_TripCrewSeats_HouseholdId_Year_Month",
                table: "TripCrewSeats",
                columns: new[] { "HouseholdId", "Year", "Month" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FlightSettings");

            migrationBuilder.DropTable(
                name: "OvernightPlaces");

            migrationBuilder.DropTable(
                name: "TripCrewSeats");

            migrationBuilder.DropTable(
                name: "Overnights");

            migrationBuilder.DropTable(
                name: "CrewMembers");
        }
    }
}
