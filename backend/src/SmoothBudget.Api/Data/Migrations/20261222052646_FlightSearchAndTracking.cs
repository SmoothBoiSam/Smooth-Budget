using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FlightSearchAndTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Route",
                table: "LegWatches",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RouteCheckedUtc",
                table: "LegWatches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RouteTries",
                table: "LegWatches",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "SearchedUtc",
                table: "LegWatches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TrackLoadedUtc",
                table: "LegWatches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Watch",
                table: "LegWatches",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Route",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "RouteCheckedUtc",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "RouteTries",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "SearchedUtc",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "TrackLoadedUtc",
                table: "LegWatches");

            migrationBuilder.DropColumn(
                name: "Watch",
                table: "LegWatches");
        }
    }
}
