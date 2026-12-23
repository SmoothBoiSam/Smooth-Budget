using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class HotelPhoneAndShuttle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BreakfastTimes",
                table: "Overnights",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HotelPhone",
                table: "Overnights",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ShuttleBy",
                table: "Overnights",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            // A shuttle phone saved before the choice is kept as a third party's; you can switch it to the hotel's.
            migrationBuilder.Sql("""UPDATE "Overnights" SET "ShuttleBy" = 'third' WHERE "ShuttlePhone" IS NOT NULL OR "ShuttleName" IS NOT NULL;""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BreakfastTimes",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "HotelPhone",
                table: "Overnights");

            migrationBuilder.DropColumn(
                name: "ShuttleBy",
                table: "Overnights");
        }
    }
}
