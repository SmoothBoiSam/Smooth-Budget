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
            await Answer(ctx, pets, await pets.DeleteLogAsync(ctx.User.HouseholdId(), id, ct) ? null : "", ct));

        g.MapPut("/settings", async (SettingsRequest req, HttpContext ctx, PetsService pets, CancellationToken ct) =>
            await Answer(ctx, pets, await pets.SetSettingsAsync(ctx.User.HouseholdId(), req, ct), ct));
    }

    /// <summary>Null: done, here's the overview. "": not found. Anything else: what's wrong with the request.</summary>
    private static async Task<IResult> Answer(HttpContext ctx, PetsService pets, string? problem, CancellationToken ct) => problem switch
    {
        null => Results.Ok(await pets.OverviewAsync(ctx.User.HouseholdId(), ctx.User.UserId(), ct)),
        "" => Results.NotFound(),
        _ => Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest),
    };
}
