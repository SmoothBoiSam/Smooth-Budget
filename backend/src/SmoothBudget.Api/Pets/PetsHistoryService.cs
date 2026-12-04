using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Pets;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Pets;

/// <summary>One record of an import as the preview shows it (DECISIONS.md 363).</summary>
/// <param name="Status">"new" (saved on confirm), "duplicate" (already in the log, or twice in the files) or "problem" (not saved).</param>
/// <param name="Note">Why it's a problem, or what to check.</param>
public sealed record ImportRowDto(
    string Table, int Line, DateOnly? On, string Kind, string Outcome, string? Prey, decimal? LengthInches, decimal? WeightGrams, string? Notes,
    string Status, string? Note);

/// <param name="Birthday">A birthday read from the files, set on the pet when it has none.</param>
/// <param name="NewRoutine">A feeding routine to be added for the feeds, when the pet has none.</param>
/// <param name="Overview">After saving: the whole overview, as every change answers.</param>
public sealed record ImportPreviewDto(
    IReadOnlyList<HistoryTable> Tables, IReadOnlyList<ImportRowDto> Rows, int New, int Duplicates, int Problems, DateOnly? Birthday, string? NewRoutine,
    bool Saved, PetsOverview? Overview);

/// <summary>A feeding guide row as typed (DECISIONS.md 365): ages in months, lengths in inches, weights in grams.</summary>
public sealed record GuideRequest(
    decimal? AgeFrom, decimal? AgeTo, decimal? LengthFrom, decimal? LengthTo, decimal? WeightFrom, decimal? WeightTo, string? Prey, string? PreyWeight,
    int? EveryFrom, int? EveryTo);

public sealed record GuidePickRequest(Guid? RowId);

/// <summary>Smooth Pets' history import and feeding guide (plan 5.1, DECISIONS.md 363, 365).</summary>
public sealed partial class PetsService
{
    public const int MaxImportFiles = 60;
    public const long MaxImportBytes = 5 * 1024 * 1024;
    public const int MaxImportRows = 5000;
    public const int MaxGuideRows = 30;

    /// <summary>The CSV files in an upload: CSVs as they are, and the CSVs inside a zip (Numbers exports a folder of them).</summary>
    public static async Task<(List<HistoryFile> Files, string? Problem)> ReadFilesAsync(IEnumerable<IFormFile> uploads, CancellationToken ct)
    {
        var files = new List<HistoryFile>();
        long total = 0;
        foreach (var u in uploads)
        {
            total += u.Length;
            if (total > MaxImportBytes) return ([], "Keep the files under 5 MB in all.");
            if (u.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                await using var stream = u.OpenReadStream();
                try
                {
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                    long unpacked = 0;
                    foreach (var e in zip.Entries)
                    {
                        var name = e.FullName.Replace('\\', '/');
                        if (!name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || name.Contains("__MACOSX") || name.Split('/')[^1].StartsWith('.')) continue;
                        unpacked += e.Length;
                        if (unpacked > MaxImportBytes || files.Count >= MaxImportFiles) return ([], "That zip holds too much: keep it to the CSVs of one pet's records.");
                        using var reader = new StreamReader(e.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                        files.Add(new HistoryFile(name, await reader.ReadToEndAsync(ct)));
                    }
                }
                catch (InvalidDataException)
                {
                    return ([], "That zip couldn't be opened.");
                }
            }
            else if (u.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || u.ContentType.Contains("csv", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(u.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                files.Add(new HistoryFile(u.FileName, await reader.ReadToEndAsync(ct)));
            }
            else return ([], $"“{u.FileName}” isn't a CSV. In Numbers, use File → Export To → CSV.");
            if (files.Count > MaxImportFiles) return ([], $"Pick up to {MaxImportFiles} files.");
        }
        return files.Count == 0 ? ([], "Pick the CSV files (or a zip of them) to read.") : (files, null);
    }

    /// <summary>
    /// Reads a pet's history and shows what would be saved; with <paramref name="confirm"/>, saves it (DECISIONS.md 363).
    /// Feeds go on the pet's feeding routine (one is added if it has none), sheds and weights on the pet. A record already
    /// in the log (same pet, kind and day) is skipped, so importing twice is safe.
    /// </summary>
    /// <returns>The preview, or null when there's no such pet; or what's wrong.</returns>
    public async Task<(ImportPreviewDto? Preview, string? Problem)> ImportAsync(Guid householdId, Guid userId, Guid petId, List<HistoryFile> files, bool confirm, CancellationToken ct)
    {
        var pet = await db.Pets.SingleOrDefaultAsync(p => p.Id == petId && p.HouseholdId == householdId, ct);
        if (pet is null) return (null, "");
        var today = await TodayAsync(householdId, ct);
        var read = PetHistory.Read(files, pet.Birthday, today);
        if (read.Problem is not null) return (null, read.Problem);
        if (read.Rows.Count > MaxImportRows) return (null, $"That's more than {MaxImportRows} records: import a pet at a time.");

        var routine = await db.CareRoutines.Where(r => r.HouseholdId == householdId && r.Template == "feed" && r.PetIds.Contains(petId))
            .OrderBy(r => r.PetIds.Count).ThenBy(r => r.CreatedUtc).FirstOrDefaultAsync(ct);
        var feedTables = read.Tables.Where(t => t.Kind == "feed").ToList();
        var every = feedTables.LastOrDefault(t => t.EveryDays is not null)?.EveryDays ?? 7;
        var addRoutine = routine is null && read.Rows.Any(r => r.Kind == "feed" && r.Problem is null);
        string? newRoutine = addRoutine ? $"Adds a Feed routine for {pet.Name}: {every} days after each feed, planned from the last one." : null;

        // What's already logged: a feed on that day for this pet, a shed or a weight.
        var feedDays = routine is null ? [] : await db.CareLogs.Where(l => l.RoutineId == routine.Id && (l.PetId == petId || l.PetId == null))
            .Select(l => l.On).Distinct().ToListAsync(ct);
        var noteDays = await db.CareLogs.Where(l => l.PetId == petId && (l.Kind == "shed" || l.Kind == "weight")).Select(l => new { l.Kind, l.On }).ToListAsync(ct);
        var seen = feedDays.Select(d => ("feed", d)).Concat(noteDays.Select(n => (n.Kind, n.On))).ToHashSet();
        var rows = read.Rows.Select(r =>
        {
            if (r.Problem is not null || r.On is not { } on) return Dto(r, "problem", r.Problem);
            return seen.Add((r.Kind, on)) ? Dto(r, "new", r.Check) : Dto(r, "duplicate", "Already in the log.");
        }).ToList();
        var preview = new ImportPreviewDto(read.Tables, rows, rows.Count(r => r.Status == "new"), rows.Count(r => r.Status == "duplicate"),
            rows.Count(r => r.Status == "problem"), read.Birthday, newRoutine, false, null);
        if (!confirm) return (preview, null);

        var now = clock.GetUtcNow().UtcDateTime;
        if (addRoutine)
        {
            routine = new CareRoutine
            {
                Id = Guid.NewGuid(), HouseholdId = householdId, Name = "Feed", Template = "feed", Repeat = RepeatKind.AfterDone, Every = every,
                FlexEarly = 3, FlexLate = 3, PetIds = [petId], CreatedUtc = now,
            };
            db.CareRoutines.Add(routine);
        }
        if (read.Birthday is { } born && pet.Birthday is null) pet.Birthday = born;
        foreach (var r in rows.Where(r => r.Status == "new"))
            db.CareLogs.Add(new CareLog
            {
                Id = Guid.NewGuid(), HouseholdId = householdId, PetId = petId, RoutineId = r.Kind == "feed" ? routine!.Id : null,
                Kind = r.Kind == "feed" ? "care" : r.Kind, On = r.On!.Value, Outcome = r.Kind == "feed" ? r.Outcome : "done", ByUserId = null,
                Prey = r.Kind == "feed" && Blank(r.Prey) is { } p ? p[..Math.Min(60, p.Length)] : null,
                LengthInches = r.Kind == "shed" ? r.LengthInches : null, WeightGrams = r.Kind == "weight" ? r.WeightGrams : null,
                Notes = Blank(r.Notes) is { } n ? n[..Math.Min(500, n.Length)] : null, CreatedUtc = now,
            });
        await db.SaveChangesAsync(ct);
        return (preview with { Saved = true, Overview = await OverviewAsync(householdId, userId, ct) }, null);

        static ImportRowDto Dto(HistoryRow r, string status, string? note) =>
            new(r.Table, r.Line, r.On, r.Kind, r.Outcome, r.Prey, r.LengthInches, r.WeightGrams, r.Notes, status, note);
    }

    // ---- Feeding guide ----

    private static GuideInput Input(GuideRequest r) =>
        new(0, r.AgeFrom, r.AgeTo, r.LengthFrom, r.LengthTo, r.WeightFrom, r.WeightTo, r.Prey?.Trim(), Blank(r.PreyWeight), r.EveryFrom, r.EveryTo, null);

    private static void Apply(FeedingGuideRow row, GuideInput r)
    {
        (row.AgeFrom, row.AgeTo, row.LengthFrom, row.LengthTo, row.WeightFrom, row.WeightTo) = (r.AgeFrom, r.AgeTo, r.LengthFrom, r.LengthTo, r.WeightFrom, r.WeightTo);
        row.Prey = r.Prey!.Trim();
        row.PreyWeight = Blank(r.PreyWeight);
        (row.EveryFrom, row.EveryTo) = (r.EveryFrom!.Value, r.EveryTo!.Value);
    }

    private static string? CheckGuide(GuideInput r) =>
        FeedingGuide.Problem(r) ?? (new[] { r.AgeFrom, r.AgeTo, r.LengthFrom, r.LengthTo, r.WeightFrom, r.WeightTo }.Any(v => v > 1_000_000) ? "That number is too big." : null);

    /// <returns>Null when saved; "" when there's no such pet; otherwise what's wrong.</returns>
    public async Task<string?> AddGuideRowAsync(Guid householdId, Guid petId, GuideRequest req, CancellationToken ct)
    {
        if (!await db.Pets.AnyAsync(p => p.Id == petId && p.HouseholdId == householdId, ct)) return "";
        var input = Input(req);
        if (CheckGuide(input) is { } problem) return problem;
        var rows = await db.FeedingGuideRows.Where(g => g.PetId == petId).Select(g => g.Sort).ToListAsync(ct);
        if (rows.Count >= MaxGuideRows) return $"A guide can have up to {MaxGuideRows} rows.";
        var row = new FeedingGuideRow { Id = Guid.NewGuid(), HouseholdId = householdId, PetId = petId, Prey = "", Sort = rows.Count == 0 ? 0 : rows.Max() + 1, CreatedUtc = clock.GetUtcNow().UtcDateTime };
        Apply(row, input);
        db.FeedingGuideRows.Add(row);
        await db.SaveChangesAsync(ct);
        return null;
    }

    public async Task<string?> UpdateGuideRowAsync(Guid householdId, Guid rowId, GuideRequest req, CancellationToken ct)
    {
        var row = await db.FeedingGuideRows.SingleOrDefaultAsync(g => g.Id == rowId && g.HouseholdId == householdId, ct);
        if (row is null) return "";
        var input = Input(req);
        if (CheckGuide(input) is { } problem) return problem;
        Apply(row, input);
        await db.SaveChangesAsync(ct);
        return null;
    }

    public async Task<bool> DeleteGuideRowAsync(Guid householdId, Guid rowId, CancellationToken ct)
    {
        var row = await db.FeedingGuideRows.SingleOrDefaultAsync(g => g.Id == rowId && g.HouseholdId == householdId, ct);
        if (row is null) return false;
        await db.Pets.Where(p => p.Id == row.PetId && p.GuideRowId == rowId).ExecuteUpdateAsync(u => u.SetProperty(p => p.GuideRowId, (Guid?)null), ct);
        db.FeedingGuideRows.Remove(row);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Picks a row by hand, or (null) goes back to picking by his age and size.</summary>
    public async Task<string?> PickGuideRowAsync(Guid householdId, Guid petId, Guid? rowId, CancellationToken ct)
    {
        var pet = await db.Pets.SingleOrDefaultAsync(p => p.Id == petId && p.HouseholdId == householdId, ct);
        if (pet is null) return "";
        if (rowId is { } id && !await db.FeedingGuideRows.AnyAsync(g => g.Id == id && g.PetId == petId, ct)) return "That row isn't in this pet's guide.";
        pet.GuideRowId = rowId;
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Replaces a pet's guide with the rows of a CSV (DECISIONS.md 365); any row it can't use stops it, saying which.</summary>
    public async Task<string?> ImportGuideAsync(Guid householdId, Guid petId, string csv, CancellationToken ct)
    {
        var pet = await db.Pets.SingleOrDefaultAsync(p => p.Id == petId && p.HouseholdId == householdId, ct);
        if (pet is null) return "";
        var all = FeedingGuide.ReadCsv(csv);
        if (all is [{ Line: 1, Problem: { } header }]) return header;
        // Blank rows at the end of a sheet are skipped; any other row it can't use stops it.
        var rows = all.Where(r => r.Problem is null || r.Prey is not null || r.EveryFrom is not null).ToList();
        if (rows.FirstOrDefault(r => r.Problem is not null) is { } bad) return $"Row {bad.Line}: {bad.Problem}";
        if (rows.Count == 0) return "There are no rows under the column names.";
        if (rows.Count > MaxGuideRows) return $"A guide can have up to {MaxGuideRows} rows.";
        if (rows.Select(CheckGuide).FirstOrDefault(p => p is not null) is { } problem) return problem;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.FeedingGuideRows.Where(g => g.PetId == petId).ExecuteDeleteAsync(ct);
        pet.GuideRowId = null;
        var now = clock.GetUtcNow().UtcDateTime;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = new FeedingGuideRow { Id = Guid.NewGuid(), HouseholdId = householdId, PetId = petId, Prey = "", Sort = i, CreatedUtc = now };
            Apply(row, rows[i]);
            db.FeedingGuideRows.Add(row);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return null;
    }
}
