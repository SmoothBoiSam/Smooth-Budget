using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmoothBudget.Api.Data.Migrations
{
    /// <summary>
    /// A card's or loan's typed monthly amount becomes the extra on top of its minimum or payment (DECISIONS.md 355): each
    /// one already set keeps this month's total, as the part above today's minimum (none, if it was at or below it).
    /// </summary>
    public partial class DebtAmountIsExtra : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "DebtAccounts"
                SET "MonthlyCents" = GREATEST(0, "MonthlyCents" - LEAST(COALESCE("MinimumPaymentCents", 0), GREATEST("BalanceCents", 0)))
                WHERE "MonthlyCents" IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "DebtAccounts"
                SET "MonthlyCents" = "MonthlyCents" + LEAST(COALESCE("MinimumPaymentCents", 0), GREATEST("BalanceCents", 0))
                WHERE "MonthlyCents" IS NOT NULL;
                """);
        }
    }
}
