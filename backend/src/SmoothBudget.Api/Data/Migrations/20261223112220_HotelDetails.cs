using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class HotelDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Breakfast",
                table: "Overnights",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BreakfastRating",
                table: "Overnights",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Fridge",
                table: "Overnights",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Gym",
                table: "Overnights",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GymEquipment",
                table: "Overnights",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Microwave",
                table: "Overnights",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MicrowaveWhere",
                table: "Overnights",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Pool",
                table: "Overnights",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ShuttleName",
                table: "Overnights",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            // The old amenity ticks that still mean something: a ticked gym or pool is one (DECISIONS.md 462).
            migrationBuilder.Sql("""
                UPDATE "Overnights" SET "Gym" = 'yes' WHERE ',' || "Amenities" || ',' LIKE '%,gym,%';
                UPDATE "Overnights" SET "Pool" = 'yes' WHERE ',' || "Amenities" || ',' LIKE '%,pool,%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Breakfast",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "BreakfastRating",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "Fridge",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "Gym",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "GymEquipment",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "Microwave",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "MicrowaveWhere",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "Pool",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "ShuttleName",
                table: "Overnights");
        }
    }
}
