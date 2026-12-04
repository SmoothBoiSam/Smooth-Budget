using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Life;

namespace SmoothBudget.Api.Pets;

/// <summary>
/// Smooth Pets (DECISIONS.md 340) under /api/pets. Every change answers with the whole overview, so the app shows the
/// new plan straight away.
/// </summary>
public static class PetsEndpoints
{
    public static void MapPetsEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/pets").RequireAuthorization();

        g.MapGet("", async (HttpContext ctx, PetsService pets, CancellationToken ct) =>
            Results.Ok(await pets.OverviewAsync(ctx.User.HouseholdId(), ctx.User.UserId(), ct)));

        g.MapPost("/pets", async (PetRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, (await pets.AddPetAsync(ctx.User.HouseholdId(), req, ct)).Problem, ct));

        g.MapPut("/pets/{id:guid}", async (Guid id, PetRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.UpdatePetAsync(ctx.User.HouseholdId(), id, req, ct), ct));

        g.MapDelete("/pets/{id:guid}", async (Guid id, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.DeletePetAsync(ctx.User.HouseholdId(), id, ct) ? null : "", ct));

        g.MapPost("/routines", async (RoutineRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, (await pets.AddRoutineAsync(ctx.User.HouseholdId(), ctx.User.UserId(), req, ct)).Problem, ct));

        g.MapPut("/routines/{id:guid}", async (Guid id, RoutineRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.UpdateRoutineAsync(ctx.User.HouseholdId(), id, req, ct), ct));

        g.MapDelete("/routines/{id:guid}", async (Guid id, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.DeleteRoutineAsync(ctx.User.HouseholdId(), id, ct) ? null : "", ct));

        g.MapPost("/log", async (LogRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, (await pets.AddLogAsync(ctx.User.HouseholdId(), ctx.User.UserId(), req, ct)).Problem, ct));

        g.MapDelete("/log/{id:guid}", async (Guid id, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.DeleteLogAsync(ctx.User.HouseholdId(), ctx.User.UserId(), id, ct) ? null : "", ct));

        g.MapPut("/settings", async (SettingsRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.SetSettingsAsync(ctx.User.HouseholdId(), req, ct), ct));

        // A pet's history from CSV files or a zip of them (DECISIONS.md 363): a preview first, saved with confirm=true.
        g.MapPost("/pets/{id:guid}/import", async (Guid id, IFormFileCollection files, [Microsoft.AspNetCore.Mvc.FromForm] bool? confirm, HttpContext ctx,
            PetsService pets, CancellationToken ct) =>
        {
            var (read, problem) = await PetsService.ReadFilesAsync(files, ct);
            if (problem is not null) return Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest);
            var (preview, wrong) = await pets.ImportAsync(ctx.User.HouseholdId(), ctx.User.UserId(), id, read, confirm == true, ct);
            return wrong switch
            {
                null => Results.Ok(preview),
                "" => Results.NotFound(),
                _ => Results.Problem(wrong, statusCode: StatusCodes.Status400BadRequest),
            };
        }).DisableAntiforgery();

        // Sharing a pet with a connection, and answering a pet shared with you (DECISIONS.md 367).
        g.MapPut("/pets/{id:guid}/share", async (Guid id, PetShareRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.SharePetAsync(ctx.User.HouseholdId(), id, req, ct), ct));

        g.MapPost("/shared/{id:guid}/answer", async (Guid id, PetShareAnswerRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.AnswerPetShareAsync(ctx.User.HouseholdId(), id, req.Accept, ct), ct));

        // A connection covering care while you're away (DECISIONS.md 369).
        g.MapPost("/assign", async (AssignRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.AssignAsync(ctx.User.HouseholdId(), req, ct), ct));

        g.MapDelete("/assign/{id:guid}", async (Guid id, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.UnassignAsync(ctx.User.HouseholdId(), id, ct) ? null : "", ct));

        // The feeding guide (DECISIONS.md 365): rows typed one at a time, a CSV that replaces it, and a row picked by hand.
        g.MapPost("/pets/{id:guid}/guide", async (Guid id, GuideRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.AddGuideRowAsync(ctx.User.HouseholdId(), id, req, ct), ct));

        g.MapPut("/guide/{id:guid}", async (Guid id, GuideRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.UpdateGuideRowAsync(ctx.User.HouseholdId(), id, req, ct), ct));

        g.MapDelete("/guide/{id:guid}", async (Guid id, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.DeleteGuideRowAsync(ctx.User.HouseholdId(), id, ct) ? null : "", ct));

        g.MapPut("/pets/{id:guid}/guide/pick", async (Guid id, GuidePickRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.PickGuideRowAsync(ctx.User.HouseholdId(), id, req.RowId, ct), ct));

        g.MapPost("/pets/{id:guid}/guide/import", async (Guid id, IFormFile file, HttpContext ctx, PetsService pets, CancellationToken ct) =>
        {
            if (file.Length is 0 or > 256 * 1024) return Results.Problem("Choose a guide CSV up to 256 KB.", statusCode: StatusCodes.Status400BadRequest);
            using var reader = new StreamReader(file.OpenReadStream(), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return await Answer(ctx, pets, await pets.ImportGuideAsync(ctx.User.HouseholdId(), id, await reader.ReadToEndAsync(ct), ct), ct);
        }).DisableAntiforgery();
    }

    /// <summary>Null: done, here's the overview. "": not found. Anything else: what's wrong with the request.</summary>
    private static async Task<IResult> Answer(HttpContext ctx, PetsService pets, string? problem, CancellationToken ct) => problem switch
    {
        null => Results.Ok(await pets.OverviewAsync(ctx.User.HouseholdId(), ctx.User.UserId(), ct)),
        "" => Results.NotFound(),
        _ => Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest),
    };
}
