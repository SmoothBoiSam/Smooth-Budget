using System.Globalization;
using System.Text.RegularExpressions;
using SmoothBudget.Core.Import;

namespace SmoothBudget.Core.Pets;

/// <summary>A file to read: its name (for a table exported from Numbers, "Sheet 1-Hopper.csv") and its text.</summary>
public sealed record HistoryFile(string Name, string Text);

/// <summary>One table as read (plan 5.1, DECISIONS.md 363).</summary>
/// <param name="Kind">"feed", "shed", "weight", or "mixed" for the app's own format.</param>
/// <param name="Prey">For a feeding table: the prey size its feeds get (its name).</param>
/// <param name="EveryDays">How often its feeds were, when the table says.</param>
public sealed record HistoryTable(string Name, string Kind, string? Prey, int? EveryDays, int Rows);

/// <summary>One record as read.</summary>
/// <param name="Kind">"feed", "shed" or "weight".</param>
/// <param name="Outcome">For a feed: "done" or "refused".</param>
/// <param name="Problem">Why it can't be saved (no date, or one that can't be right). Null: it's saved.</param>
/// <param name="Check">Saved, but worth a look: a long gap before it, so its year may be off.</param>
public sealed record HistoryRow(
    string Table, int Line, DateOnly? On, string Kind, string Outcome, string? Prey, decimal? LengthInches, decimal? WeightGrams, string? Notes,
    string? Problem, string? Check);

/// <param name="Birthday">A birthday found at the top of a table, when the pet has none.</param>
/// <param name="Problem">Why nothing could be read at all.</param>
public sealed record HistoryRead(IReadOnlyList<HistoryTable> Tables, IReadOnlyList<HistoryRow> Rows, DateOnly? Birthday, string? Problem);

/// <summary>
/// Reads a pet's history (plan 5.1, DECISIONS.md 363) from CSV files: the tables a Numbers sheet exports (one per prey
/// size, each row a feed date, plus a sheds table with lengths), or a CSV in the app's own format (date, type, prey,
/// length, weight, notes). Dates with no year get one by walking forward from the birthday: each table is in date order,
/// each prey size comes after the one before it, and each date is the next time that day comes round. Nothing is saved
/// here: the caller shows the rows first.
/// </summary>
public static partial class PetHistory
{
    /// <summary>The longest gap before a record that doesn't get a "check its year" note.</summary>
    public static int GapDays(string kind) => kind switch { "feed" => 60, "shed" => 120, _ => 180 };

    public static HistoryRead Read(IReadOnlyList<HistoryFile> files, DateOnly? birthday, DateOnly today)
    {
        var tables = new List<(HistoryTable Table, List<Pending> Rows, double? Rank, int Order)>();
        DateOnly? foundBirthday = null;
        for (var i = 0; i < files.Count; i++)
        {
            var rows = CsvReader.Parse(files[i].Text).Select(r => r.Select(c => c.Trim()).ToArray()).ToList();
            if (rows.Count == 0) continue;
            var (table, pending, born) = Own(files[i].Name, rows) ?? Numbers(files[i].Name, rows);
            foundBirthday ??= born;
            tables.Add((table, pending, table.Kind == "feed" ? Rank(table.Prey ?? table.Name) : null, i));
        }
        if (tables.Count == 0 || tables.All(t => t.Rows.Count == 0))
            return new HistoryRead([], [], null, "Nothing in those files looks like a feed, shed or weight with a date.");

        var start = birthday ?? foundBirthday;
        if (start is null && tables.Any(t => t.Rows.Any(r => r.Date is { Year: null })))
            return new HistoryRead(tables.Select(t => t.Table).ToList(), [], null,
                "These dates have no year, and the years are counted from the birthday. Add the birthday (or about when) first.");

        // Feeds walk through the feeding tables smallest prey first; sheds, weights and the app's own files each walk alone.
        var result = new List<HistoryRow>();
        var feeds = tables.Where(t => t.Table.Kind == "feed").OrderBy(t => t.Rank ?? 1000 + t.Order).ThenBy(t => t.Order).SelectMany(t => t.Rows).ToList();
        result.AddRange(Walk(feeds, start, today));
        foreach (var t in tables.Where(t => t.Table.Kind != "feed").OrderBy(t => t.Order))
            result.AddRange(Walk(t.Rows, start, today));
        var ordered = tables.Where(t => t.Table.Kind == "feed").OrderBy(t => t.Rank ?? 1000 + t.Order).ThenBy(t => t.Order)
            .Concat(tables.Where(t => t.Table.Kind != "feed").OrderBy(t => t.Order)).Select(t => t.Table).ToList();
        return new HistoryRead(ordered, result, birthday is null ? foundBirthday : null, null);
    }

    /// <summary>A row read, with its date before the year is worked out.</summary>
    private sealed record Pending(string Table, int Line, PartDate? Date, string Kind, string Outcome, string? Prey, decimal? Length, decimal? Weight, string? Notes, string? Problem);

    /// <summary>A date as written: the year may be missing.</summary>
    public readonly record struct PartDate(int Month, int Day, int? Year);

    private static IEnumerable<HistoryRow> Walk(List<Pending> rows, DateOnly? start, DateOnly today)
    {
        var prev = start;
        var first = true;
        foreach (var r in rows)
        {
            if (r.Problem is not null || r.Date is not { } d)
            {
                yield return Row(r, null, r.Problem ?? "Couldn't read a date.", null);
                continue;
            }
            var on = d.Year is { } y ? Full(y, d.Month, d.Day) : NextOnOrAfter(d.Month, d.Day, prev!.Value);
            if (on is null)
            {
                yield return Row(r, null, "That date doesn't exist.", null);
                continue;
            }
            if (on > today)
            {
                yield return Row(r, on, "That's after today, so its year doesn't fit.", null);
                continue;
            }
            if (start is { } born && on < born)
            {
                yield return Row(r, on, "That's before the birthday.", null);
                continue;
            }
            string? check = null;
            if (prev is { } p && on < p) check = "Out of order with the one before it.";
            else if (prev is { } q && (on.Value.DayNumber - q.DayNumber) > (first ? 366 : GapDays(r.Kind)))
                check = $"{on.Value.DayNumber - q.DayNumber} days after the {(first ? "birthday" : "one before it")}: check its year.";
            yield return Row(r, on, null, check);
            prev = on;
            first = false;
        }
    }

    private static HistoryRow Row(Pending r, DateOnly? on, string? problem, string? check) =>
        new(r.Table, r.Line, on, r.Kind, r.Outcome, r.Prey, r.Length, r.Weight, r.Notes, problem, check);

    private static DateOnly? Full(int year, int month, int day) =>
        month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateOnly(year, month, day) : null;

    /// <summary>The first time a month and day comes round on or after a date (a Feb 29 waits for a leap year).</summary>
    public static DateOnly? NextOnOrAfter(int month, int day, DateOnly from)
    {
        for (var y = from.Year; y <= from.Year + 8; y++)
            if (Full(y, month, day) is { } d && d >= from) return d;
        return null;
    }

    // ---- The app's own format ----

    private static (HistoryTable, List<Pending>, DateOnly?)? Own(string fileName, List<string[]> rows)
    {
        var header = rows[0].Select(c => c.ToLowerInvariant()).ToArray();
        int Col(Func<string, bool> pick) => Array.FindIndex(header, c => pick(c));
        var date = Col(c => c.Contains("date") || c == "on");
        var type = Col(c => c.Contains("type") || c == "kind" || c == "what");
        if (date < 0 || type < 0) return null;
        var prey = Col(c => c.Contains("prey") || c.Contains("food"));
        var length = Col(c => c.Contains("length"));
        var weight = Col(c => c.Contains("weight") && !c.Contains("prey"));
        var notes = Col(c => c.Contains("note"));
        var weightUnit = weight < 0 ? "g" : header[weight].Contains("lb") ? "lb" : header[weight].Contains("oz") ? "oz" : header[weight].Contains("kg") ? "kg" : "g";
        var name = TableName(fileName) ?? "Your file";
        string? Cell(string[] r, int i) => i >= 0 && i < r.Length && r[i].Length > 0 ? r[i] : null;
        var pending = new List<Pending>();
        for (var i = 1; i < rows.Count; i++)
        {
            var r = rows[i];
            var what = (Cell(r, type) ?? "").ToLowerInvariant();
            var (kind, outcome) = what switch
            {
                _ when what.StartsWith("refus") => ("feed", "refused"),
                _ when what is "fed" or "feed" or "ate" or "eat" or "feeding" => ("feed", "done"),
                _ when what.StartsWith("shed") => ("shed", "done"),
                _ when what.StartsWith("weigh") => ("weight", "done"),
                _ => ("", ""),
            };
            var on = Cell(r, date) is { } d && TryDate(d, out var part) ? part : (PartDate?)null;
            var len = Cell(r, length) is { } l ? Length(l) : null;
            var wt = Cell(r, weight) is { } w ? Weight(w, weightUnit) : null;
            string? problem = kind == "" ? $"Type is “{Cell(r, type) ?? ""}”: use fed, refused, shed or weight."
                : on is null ? "Couldn't read the date."
                : kind == "weight" && wt is null ? "No weight given."
                : null;
            pending.Add(new Pending(name, i + 1, on, kind == "" ? "feed" : kind, outcome == "" ? "done" : outcome, kind == "feed" ? Cell(r, prey) : null,
                kind == "shed" ? len : null, kind == "weight" ? wt : null, Cell(r, notes), problem));
        }
        return (new HistoryTable(name, "mixed", null, null, pending.Count), pending, null);
    }

    // ---- A table exported from Numbers ----

    private static (HistoryTable, List<Pending>, DateOnly?) Numbers(string fileName, List<string[]> rows)
    {
        var fromFile = TableName(fileName);
        string? title = null;
        DateOnly? born = null;
        int? every = Every(fromFile ?? "");
        var pending = new List<(int Line, PartDate Date, string[] Cells)>();
        var unread = new List<int>();
        for (var i = 0; i < rows.Count; i++)
        {
            var cells = rows[i].Where(c => c.Length > 0).ToArray();
            if (cells.Length == 0) continue;
            // The birthday at the top: "Birthday, Jun 3, 2023".
            var bornAt = Array.FindIndex(cells, c => BirthdayLabel().IsMatch(c));
            if (bornAt >= 0)
            {
                // The date in one cell, or split over two when the comma in "Sep 20, 2024" wasn't quoted.
                var after = cells.Skip(bornAt).Select(c => BirthdayLabel().Replace(c, "").Trim(' ', ':')).Where(c => c.Length > 0).ToList();
                var tries = after.Concat(after.Zip(after.Skip(1), (a, b) => $"{a}, {b}"));
                foreach (var c in tries)
                    if (TryDate(c, out var b) && b.Year is { } y && Full(y, b.Month, b.Day) is { } full)
                    {
                        born = full;
                        break;
                    }
                continue;
            }
            if (TryDate(cells[0], out var date))
            {
                pending.Add((i + 1, date, cells));
                continue;
            }
            // Before the records: a title or a column header, which may say how often ("Every 7 days").
            every ??= cells.Select(Every).FirstOrDefault(n => n is not null);
            if (pending.Count == 0)
            {
                if (cells.Length == 1 && title is null) title = cells[0];
            }
            else if (cells.Any(c => c.Any(char.IsDigit))) unread.Add(i + 1);
        }
        var name = fromFile is null || GenericName().IsMatch(fromFile) ? Clean(title) ?? fromFile ?? "Table" : fromFile;
        var label = $"{name} {title}".ToLowerInvariant();
        var kind = label.Contains("shed") ? "shed" : label.Contains("weigh") ? "weight" : "feed";
        var prey = kind == "feed" && !GenericName().IsMatch(name) ? Clean(name) : null;

        var list = pending.Select(p =>
        {
            var rest = p.Cells.Skip(1).ToArray();
            var refused = kind == "feed" && rest.Any(c => c.Contains("refus", StringComparison.OrdinalIgnoreCase));
            var len = kind == "shed" ? rest.Select(Length).FirstOrDefault(x => x is not null) : null;
            var wt = kind == "weight" ? rest.Select(c => Weight(c, "g")).FirstOrDefault(x => x is not null) : null;
            return new Pending(name, p.Line, p.Date, kind, refused ? "refused" : "done", prey, len, wt, null,
                kind == "weight" && wt is null ? "No weight given." : null);
        }).ToList();
        list.AddRange(unread.Select(line => new Pending(name, line, null, kind, "done", prey, null, null, null, "Couldn't read the date.")));
        list = list.OrderBy(p => p.Line).ToList();
        return (new HistoryTable(name, kind, prey, kind == "feed" ? every : null, list.Count), list, born);
    }

    /// <summary>"Sheet 1-Double Pinky.csv" → "Double Pinky"; "history.csv" → "history".</summary>
    private static string? TableName(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName.Replace('\\', '/').Split('/').Last()).Trim();
        if (name.Length == 0) return null;
        var dash = name.LastIndexOf('-');
        return (dash >= 0 && dash < name.Length - 1 ? name[(dash + 1)..] : name).Trim();
    }

    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = EveryText().Replace(s, "").Trim(' ', '-', '–', ',', '(', ')', ':');
        return t.Length is > 0 and <= 60 ? t : null;
    }

    /// <summary>"every 7 days", "5-7 days", "7 days" → 7 (the low end of a range).</summary>
    public static int? Every(string s)
    {
        var m = EveryText().Match(s);
        if (!m.Success) return null;
        foreach (var g in new[] { m.Groups["a"], m.Groups["b"], m.Groups["c"] })
            if (g.Success && int.TryParse(g.Value, out var n) && n is >= 1 and <= 60) return n;
        return null;
    }

    // ---- Cells ----

    private static readonly string[] WithYear =
    [
        "yyyy-MM-dd", "M/d/yyyy", "M/d/yy", "M-d-yyyy", "M-d-yy", "MMM d, yyyy", "MMMM d, yyyy", "MMM d yyyy", "MMMM d yyyy", "d MMM yyyy", "d MMMM yyyy",
        "d-MMM-yy", "d-MMM-yyyy", "MMM-d-yyyy", "MMM d, yy", "d MMM yy", "MMM. d, yyyy",
    ];

    private static readonly string[] NoYear = ["M/d", "MMM d", "MMMM d", "d MMM", "d MMMM", "d-MMM", "MMM-d", "MMM. d"];

    /// <summary>A date as written, with or without its year ("Mar 4", "3/4", "2024-03-04", "Mon, Mar 4").</summary>
    public static bool TryDate(string text, out PartDate date)
    {
        date = default;
        var s = Weekday().Replace(text.Trim(), "").Trim();
        if (s.Length is 0 or > 24) return false;
        var c = CultureInfo.InvariantCulture;
        if (DateTime.TryParseExact(s, WithYear, c, DateTimeStyles.AllowWhiteSpaces, out var full))
        {
            date = new PartDate(full.Month, full.Day, full.Year);
            return true;
        }
        // Read against a leap year, so Feb 29 is a date; its own year is worked out later.
        if (DateTime.TryParseExact($"{s} 2000", NoYear.Select(f => f + " yyyy").ToArray(), c, DateTimeStyles.AllowWhiteSpaces, out var part))
        {
            date = new PartDate(part.Month, part.Day, null);
            return true;
        }
        return false;
    }

    /// <summary>A length in inches: "34", "34 in", "34\"", "2 ft 10 in", "86 cm".</summary>
    public static decimal? Length(string text)
    {
        var s = text.Trim().ToLowerInvariant().Replace("”", "\"").Replace("’", "'");
        var feet = Feet().Match(s);
        if (feet.Success)
        {
            var inches = feet.Groups["i"].Success ? decimal.Parse(feet.Groups["i"].Value, CultureInfo.InvariantCulture) : 0;
            return Round(decimal.Parse(feet.Groups["f"].Value, CultureInfo.InvariantCulture) * 12 + inches);
        }
        var m = Measure().Match(s);
        if (!m.Success) return null;
        var n = decimal.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
        var unit = m.Groups["u"].Value.Trim();
        return unit switch
        {
            "" or "in" or "inch" or "inches" or "\"" => Round(n),
            "cm" => Round(n / 2.54m),
            "ft" or "'" or "feet" or "foot" => Round(n * 12),
            _ => null,
        };
    }

    /// <summary>A weight in grams: "412", "412 g", "1.2 kg", "3.5 lb", "14 oz". A bare number is in <paramref name="unit"/>.</summary>
    public static decimal? Weight(string text, string unit)
    {
        var m = Measure().Match(text.Trim().ToLowerInvariant());
        if (!m.Success) return null;
        var n = decimal.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
        var u = m.Groups["u"].Value.Trim();
        if (u == "") u = unit;
        return u switch
        {
            "g" or "gr" or "gram" or "grams" => Round(n),
            "kg" => Round(n * 1000),
            "lb" or "lbs" or "pound" or "pounds" => Round(n * 453.59237m),
            "oz" or "ounce" or "ounces" => Round(n * 28.349523m),
            _ => null,
        };
    }

    private static decimal Round(decimal d) => Math.Round(d, 1);

    /// <summary>
    /// Where a prey size falls among the usual sizes, smallest first, so feeding tables are walked in the order the snake
    /// moved through them. A rat comes just after the mouse of the same size. Null: a size it doesn't know.
    /// </summary>
    public static double? Rank(string name)
    {
        var n = name.ToLowerInvariant();
        bool Has(params string[] words) => words.Any(n.Contains);
        double? size =
            Has("double pink", "large pink", "big pink") ? 2
            : Has("pink") ? 1
            : Has("small fuzz") ? 3
            : Has("large fuzz", "big fuzz") ? 5
            : Has("fuzz") ? 4
            : Has("hopper") ? 6
            : Has("pup") ? 6.5
            : Has("wean") ? 7
            : Has("x-large", "xlarge", "extra large", "x large") || Regex.IsMatch(n, @"\bxl\b") ? 11
            : Has("jumbo", "xxl") ? 12
            : Has("small") ? 8
            : Has("medium") ? 9
            : Has("large") ? 10
            : Has("adult") ? 9
            : null;
        return size is { } s && n.Contains("rat") ? s + 0.5 : size;
    }

    [GeneratedRegex(@"^(mon|tue|wed|thu|fri|sat|sun)[a-z]*\.?,?\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Weekday();

    [GeneratedRegex(@"\b(birthday|born|hatch(ed|day)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BirthdayLabel();

    [GeneratedRegex(@"^table\s*\d*$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericName();

    [GeneratedRegex(@"every\s*(?<a>\d+)(\s*(-|–|to)\s*\d+)?\s*(days?|d\b)?|(?<b>\d+)\s*(-|–|to)\s*\d+\s*days?|(?<c>\d+)\s*days?", RegexOptions.IgnoreCase)]
    private static partial Regex EveryText();

    [GeneratedRegex(@"^(?<n>\d+(\.\d+)?)\s*(?<u>[a-z""']*)$")]
    private static partial Regex Measure();

    [GeneratedRegex(@"^(?<f>\d+(\.\d+)?)\s*(ft|feet|foot|')\s*((?<i>\d+(\.\d+)?)\s*(in|inch|inches|"")?)?$")]
    private static partial Regex Feet();
}
