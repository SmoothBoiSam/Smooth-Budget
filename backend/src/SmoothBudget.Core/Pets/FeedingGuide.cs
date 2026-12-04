using System.Globalization;
using System.Text.RegularExpressions;
using SmoothBudget.Core.Import;

namespace SmoothBudget.Core.Pets;

/// <summary>
/// One row of a pet's feeding guide (plan 5.1, DECISIONS.md 365): for a snake of this age, length or weight, this prey
/// size, every so many days. Any range can be left open; a guide's rows run smallest first.
/// </summary>
public sealed record GuideRow(
    Guid Id, decimal? AgeFrom, decimal? AgeTo, decimal? LengthFrom, decimal? LengthTo, decimal? WeightFrom, decimal? WeightTo,
    string Prey, string? PreyWeight, int EveryFrom, int EveryTo);

/// <summary>A guide row as typed or read from a CSV, before it's saved.</summary>
/// <param name="Problem">Why it can't be used. Null: fine.</param>
public sealed record GuideInput(
    int Line, decimal? AgeFrom, decimal? AgeTo, decimal? LengthFrom, decimal? LengthTo, decimal? WeightFrom, decimal? WeightTo,
    string? Prey, string? PreyWeight, int? EveryFrom, int? EveryTo, string? Problem);

public static partial class FeedingGuide
{
    /// <summary>
    /// The row for a pet now: the one whose ranges fit the most of what's known about him (age in months, latest length
    /// in inches, latest weight in grams), the later row on a tie, so he moves up at a boundary. Null: none fits.
    /// </summary>
    public static GuideRow? Pick(IReadOnlyList<GuideRow> rows, decimal? ageMonths, decimal? lengthInches, decimal? weightGrams)
    {
        GuideRow? best = null;
        var bestScore = 0;
        foreach (var row in rows)
        {
            var score = 0;
            var ok = true;
            void Test(decimal? from, decimal? to, decimal? value)
            {
                if (value is not { } v || (from is null && to is null)) return;
                if ((from is { } f && v < f) || (to is { } t && v > t)) ok = false;
                else score++;
            }
            Test(row.AgeFrom, row.AgeTo, ageMonths);
            Test(row.LengthFrom, row.LengthTo, lengthInches);
            Test(row.WeightFrom, row.WeightTo, weightGrams);
            // Every range that applies fits, or else the most that fit (age says one row, weight another).
            var total = ok ? score + 10 : score;
            if (score > 0 && total >= bestScore)
            {
                best = row;
                bestScore = total;
            }
        }
        return best;
    }

    /// <summary>
    /// "Time to move up?": the picked row's prey, when it's a later row than the one with the prey he was last fed.
    /// Null when he's already on it, past it, or his last prey isn't in the guide.
    /// </summary>
    public static string? MoveUp(IReadOnlyList<GuideRow> rows, GuideRow? picked, string? lastPrey)
    {
        if (picked is null || string.IsNullOrWhiteSpace(lastPrey)) return null;
        static string Key(string s) => s.Trim().ToLowerInvariant();
        if (Key(picked.Prey) == Key(lastPrey)) return null;
        var at = rows.ToList().FindLastIndex(r => Key(r.Prey) == Key(lastPrey));
        var to = rows.ToList().FindIndex(r => r.Id == picked.Id);
        return at >= 0 && to > at ? picked.Prey : null;
    }

    /// <summary>Checks a row: a prey size, and a frequency of 1 to 60 days with the low end first.</summary>
    public static string? Problem(GuideInput r)
    {
        if (string.IsNullOrWhiteSpace(r.Prey) || r.Prey.Trim().Length > 60) return "Give the prey size (up to 60 characters).";
        if (r.EveryFrom is not { } from || r.EveryTo is not { } to || from < 1 || to > 60 || to < from) return "Give how often, like 10–12 days.";
        if (r.PreyWeight is { Length: > 30 }) return "Keep the prey weight to 30 characters.";
        static bool Bad(decimal? a, decimal? b) => a < 0 || b < 0 || (a is { } x && b is { } y && y < x);
        if (Bad(r.AgeFrom, r.AgeTo) || Bad(r.LengthFrom, r.LengthTo) || Bad(r.WeightFrom, r.WeightTo)) return "Each range goes low to high.";
        return null;
    }

    /// <summary>
    /// Reads a guide from a CSV with a header row: columns for age, length, weight, prey (size), prey weight and how
    /// often. Ranges look like "10-12", "3+", "&lt;50" or "6"; ages are months unless they say weeks or years, lengths
    /// inches (or cm, ft), weights grams (or kg, lb, oz).
    /// </summary>
    public static List<GuideInput> ReadCsv(string text)
    {
        var rows = CsvReader.Parse(text).Select(r => r.Select(c => c.Trim()).ToArray()).ToList();
        if (rows.Count == 0) return [];
        var header = rows[0].Select(c => c.ToLowerInvariant()).ToArray();
        int Col(Func<string, bool> pick) => Array.FindIndex(header, c => pick(c));
        var prey = Col(c => c.Contains("prey") && !c.Contains("weight") && !c.Contains("(g)"));
        if (prey < 0) prey = Col(c => c.Contains("food") || c == "size");
        var preyWeight = Col(c => c.Contains("prey") && (c.Contains("weight") || c.Contains("(g)")));
        var age = Col(c => c.Contains("age"));
        var length = Col(c => c.Contains("length") || (c.Contains("size") && !c.Contains("prey")));
        var weight = Col(c => c.Contains("weight") && !c.Contains("prey"));
        var every = Col(c => c.Contains("freq") || c.Contains("every") || c.Contains("days") || c.Contains("how often"));
        if (prey < 0 || every < 0)
            return [new GuideInput(1, null, null, null, null, null, null, null, null, null, null, "The first row needs column names, including prey and how often.")];
        string? Cell(string[] r, int i) => i >= 0 && i < r.Length && r[i].Length > 0 ? r[i] : null;
        var ageUnit = age >= 0 ? Unit(header[age]) : "";
        var lengthUnit = length >= 0 ? Unit(header[length]) : "";
        var weightUnit = weight >= 0 ? Unit(header[weight]) : "";
        var result = new List<GuideInput>();
        for (var i = 1; i < rows.Count; i++)
        {
            var r = rows[i];
            var (a1, a2) = Range(Cell(r, age), ageUnit, AgeMonths);
            var (l1, l2) = Range(Cell(r, length), lengthUnit, LengthInches);
            var (w1, w2) = Range(Cell(r, weight), weightUnit, WeightGrams);
            var (e1, e2) = Range(Cell(r, every), "", (n, _) => n);
            var input = new GuideInput(i + 1, a1, a2, l1, l2, w1, w2, Cell(r, prey), Cell(r, preyWeight),
                e1 is { } f ? (int)Math.Round(f) : null, (e2 ?? e1) is { } t ? (int)Math.Round(t) : null, null);
            result.Add(input with { Problem = Problem(input) });
        }
        return result;
    }

    /// <summary>"Length (in)" → "in": a unit named in a column header.</summary>
    private static string Unit(string header)
    {
        var m = HeaderUnit().Match(header);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    /// <summary>"10-12", "10–12 days", "3+", "&gt;3", "&lt;50", "up to 50", "6": low and high, in the unit asked for.</summary>
    public static (decimal? From, decimal? To) Range(string? text, string unit, Func<decimal, string, decimal?> convert)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        var s = text.Trim().ToLowerInvariant().Replace('–', '-').Replace('—', '-');
        var m = RangeText().Match(s);
        if (!m.Success) return (null, null);
        var u = m.Groups["u"].Value.Trim();
        if (u == "") u = unit;
        decimal? Value(Group g) => g.Success ? convert(decimal.Parse(g.Value, CultureInfo.InvariantCulture), u) : null;
        var a = Value(m.Groups["a"]);
        var b = Value(m.Groups["b"]);
        var op = m.Groups["op"].Value;
        var plus = m.Groups["plus"].Success;
        return op switch
        {
            "<" or "up to" or "under" => (null, a),
            ">" or "over" => (a, null),
            _ when plus => (a, null),
            _ => (a, b ?? a),
        };
    }

    private static decimal? AgeMonths(decimal n, string u) => u switch
    {
        "" or "m" or "mo" or "mos" or "month" or "months" => n,
        "w" or "wk" or "wks" or "week" or "weeks" => Math.Round(n * 12 / 52m, 1),
        "y" or "yr" or "yrs" or "year" or "years" => n * 12,
        _ => null,
    };

    private static decimal? LengthInches(decimal n, string u) => u switch
    {
        "" or "in" or "inch" or "inches" or "\"" => n,
        "cm" => Math.Round(n / 2.54m, 1),
        "ft" or "feet" or "'" => n * 12,
        _ => null,
    };

    private static decimal? WeightGrams(decimal n, string u) => u switch
    {
        "" or "g" or "gr" or "grams" or "gram" => n,
        "kg" => n * 1000,
        "lb" or "lbs" => Math.Round(n * 453.59237m, 1),
        "oz" => Math.Round(n * 28.349523m, 1),
        _ => null,
    };

    [GeneratedRegex(@"\(([a-z""']+)\)")]
    private static partial Regex HeaderUnit();

    [GeneratedRegex(@"^(?<op><|>|up to|under|over)?\s*(?<a>\d+(\.\d+)?)\s*(?<plus>\+)?\s*(-|to)?\s*(?<b>\d+(\.\d+)?)?\s*(?<u>[a-z""']*)\.?$")]
    private static partial Regex RangeText();
}
