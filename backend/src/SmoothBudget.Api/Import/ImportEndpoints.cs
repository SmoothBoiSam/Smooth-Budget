using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;

namespace SmoothBudget.Api.Import;

/// <param name="BankSynced">True when the account syncs from the bank through Plaid.</param>
public record AccountDto(Guid Id, string Name, string Type, string? Mask, string Source, bool IncludedInBudget, bool BankSynced = false, DateOnly? ClosedOn = null);
/// <param name="BalanceCents">For an account you track yourself (DECISIONS.md 319): its balance today. It's then yours to update.</param>
/// <param name="OwedCents">For a card: what it owes today, as if typed on Debt (DECISIONS.md 324). The add form asks for it.</param>
/// <param name="CreditLimitCents">A card's credit limit, if you know it (DECISIONS.md 356): kept on its Debt details.</param>
/// <param name="AprBps">A card's APR in basis points (2499 = 24.99%), if you know it (DECISIONS.md 358): kept on its Debt details.</param>
public record CreateAccountRequest(string Name, AccountType Type, string? Mask, long? BalanceCents = null, long? OwedCents = null, long? CreditLimitCents = null,
    int? AprBps = null);
public record ImportBatchDto(Guid Id, Guid AccountId, string AccountName, string FileName, string Format, DateTime ImportedUtc,
    int RowCount, int ImportedCount, int DuplicateCount, int ErrorCount);

public static partial class ImportEndpoints
{
    public static void MapImportEndpoints(this IEndpointRouteBuilder app)
    {
        var accounts = app.MapGroup("/api/accounts").RequireAuthorization();

        accounts.MapGet("", async (HttpContext ctx, AppDbContext db, CancellationToken ct) =>
            await db.Accounts.Where(a => a.HouseholdId == ctx.User.HouseholdId())
                .OrderBy(a => a.Type).ThenBy(a => a.Name)
                .Select(a => new AccountDto(a.Id, a.Nickname ?? a.Name, a.Type.ToString(), a.Nickname == null ? a.Mask : null, a.Source.ToString(), a.IncludedInBudget, a.PlaidItemId != null, a.ClosedOn))
                .ToListAsync(ct));

        accounts.MapPost("", async (CreateAccountRequest req, HttpContext ctx, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var name = req.Name?.Trim() ?? "";
            if (name.Length is 0 or > 100)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required (up to 100 characters)."] });
            var mask = string.IsNullOrWhiteSpace(req.Mask) ? null : req.Mask.Trim();
            if (mask is not null && !FourDigits().IsMatch(mask))
                // Full account numbers are never stored (CLAUDE.md, Safety).
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["mask"] = ["Enter only the last 4 digits."] });
            if (!Enum.IsDefined(req.Type))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["type"] = ["Unknown account type."] });

            if (req.BalanceCents is { } b && (req.Type == AccountType.CreditCard || Math.Abs(b) > Accounts.AccountManagement.MaxCents))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["balanceCents"] =
                    [req.Type == AccountType.CreditCard ? "For a card, enter what it owes instead." : "Enter the balance in dollars."] });
            if (req.OwedCents is { } o && (req.Type != AccountType.CreditCard || o < 0 || o > Accounts.AccountManagement.MaxCents))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["owedCents"] =
                    [req.Type != AccountType.CreditCard ? "Only a card owes." : "Enter what it owes in dollars, like 1250.00."] });
            if (req.CreditLimitCents is { } lim && (req.Type != AccountType.CreditCard || lim <= 0 || lim > Accounts.AccountManagement.MaxCents))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["creditLimitCents"] =
                    [req.Type != AccountType.CreditCard ? "Only a card has a credit limit." : "Enter the credit limit in dollars, like 5000."] });
            if (req.AprBps is { } apr && (req.Type != AccountType.CreditCard || apr is < 0 or > 10_000))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["aprBps"] =
                    [req.Type != AccountType.CreditCard ? "Only a card has an APR here." : "Enter the APR as a percentage, like 24.99."] });
            var account = new Account
            {
                Id = Guid.NewGuid(), HouseholdId = ctx.User.HouseholdId(), Name = name, Type = req.Type, Mask = mask,
                Source = req.BalanceCents is null ? DataSource.Csv : DataSource.Manual, CreatedUtc = clock.GetUtcNow().UtcDateTime,
            };
            if (req.BalanceCents is { } start)
            {
                var zone = await db.Households.Where(h => h.Id == account.HouseholdId).Select(h => h.TimeZoneId).SingleAsync(ct);
                (account.CurrentBalanceCents, account.BalanceAsOf) = (start, Home.HomeSummaryService.TodayIn(zone, clock));
            }
            db.Accounts.Add(account);
            // A card starts with what it owes today, as if you'd typed it on Debt: its charges and payments follow from there
            // (DECISIONS.md 253, 324).
            if (req.OwedCents is { } owed)
            {
                var zone = await db.Households.Where(h => h.Id == account.HouseholdId).Select(h => h.TimeZoneId).SingleAsync(ct);
                var today = Home.HomeSummaryService.TodayIn(zone, clock);
                db.DebtAccounts.Add(new DebtAccount
                {
                    Id = Guid.NewGuid(), HouseholdId = account.HouseholdId, AccountId = account.Id, Name = name, BalanceCents = owed,
                    StartingBalanceCents = owed, StartedOn = today, TypedBalanceCents = owed, TypedOn = today, CreatedUtc = account.CreatedUtc,
                    CreditLimitCents = req.CreditLimitCents, AprBps = req.AprBps,
                });
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new AccountDto(account.Id, account.Name, account.Type.ToString(), account.Mask, account.Source.ToString(), account.IncludedInBudget));
        });

        var import = app.MapGroup("/api/import").RequireAuthorization();

        // Multipart form posts skip ASP.NET's antiforgery token. The auth cookie is SameSite=Lax, so a
        // cross-site form post arrives without it and is rejected as unauthenticated (DECISIONS.md).
        import.MapPost("/csv", async (IFormFile file, [Microsoft.AspNetCore.Mvc.FromForm] Guid accountId, HttpContext ctx,
            ImportService importer, CancellationToken ct) =>
        {
            if (file.Length == 0)
                return Results.Problem("The file is empty.", statusCode: StatusCodes.Status400BadRequest);
            if (file.Length > ImportService.MaxFileBytes)
                return Results.Problem("The file is larger than 5 MB.", statusCode: StatusCodes.Status400BadRequest);

            string text;
            using (var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                text = await reader.ReadToEndAsync(ct);

            try
            {
                return Results.Ok(await importer.ImportAsync(ctx.User.HouseholdId(), accountId, file.FileName, text, ct));
            }
            catch (ImportException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
            }
        }).DisableAntiforgery();

        import.MapGet("/batches", async (HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            var rows = await db.ImportBatches.Where(b => b.HouseholdId == ctx.User.HouseholdId())
                .OrderByDescending(b => b.ImportedUtc).Take(50)
                .Select(b => new { b.Id, b.AccountId, AccountName = b.Account.Nickname ?? b.Account.Name, b.FileName, b.Format, b.ImportedUtc, b.RowCount, b.ImportedCount, b.DuplicateCount, b.ErrorCount })
                .ToListAsync(ct);
            return rows.Select(b => new ImportBatchDto(b.Id, b.AccountId, b.AccountName, b.FileName, ImportService.Describe(b.Format), b.ImportedUtc,
                b.RowCount, b.ImportedCount, b.DuplicateCount, b.ErrorCount));
        });

        import.MapDelete("/batches/{id:guid}", async (Guid id, HttpContext ctx, ImportService importer, CancellationToken ct) =>
            await importer.UndoAsync(ctx.User.HouseholdId(), id, ct) ? Results.NoContent() : Results.NotFound());
    }

    [GeneratedRegex(@"^\d{4}$")]
    private static partial Regex FourDigits();
}
