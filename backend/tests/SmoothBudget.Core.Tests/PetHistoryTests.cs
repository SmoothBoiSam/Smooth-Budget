using SmoothBudget.Core.Pets;

namespace SmoothBudget.Core.Tests;

/// <summary>Reading a pet's history and its feeding guide (DECISIONS.md 363, 365). Every record here is made up.</summary>
public class PetHistoryTests
{
    private static readonly DateOnly Born = new(2024, 9, 20);
    private static readonly DateOnly Today = new(2025, 6, 1);

    [Fact]
    public void Numbers_tables_get_their_years_walking_forward_from_the_birthday_smallest_prey_first()
    {
        // Picked in any order: the fuzzy table comes after the pinky one because the sizes say so.
        var files = new List<HistoryFile>
        {
            new("Sheet 1-Fuzzy.csv", "Fuzzy (every 7 days)\nFed,Don't handle until,Next feed\nDec 28,Dec 30,Jan 4\nJan 4,Jan 6,Jan 11\nJan 11,Jan 13,Jan 18 refused\n"),
            new("Sheet 1-Pinky.csv", "Fed,Don't handle until,Next feed\nOct 1,Oct 3,Oct 6\nOct 6,Oct 8,Oct 11\nDec 21,Dec 23,Dec 28\n"),
            new("Sheet 1-Sheds.csv", "Shed,Length\n10/15,\"11\"\"\"\n12/1,12.5 in\n2/3,\n"),
        };
        var read = PetHistory.Read(files, Born, Today);
        Assert.Null(read.Problem);
        Assert.Equal(["Pinky", "Fuzzy", "Sheds"], read.Tables.Select(t => t.Name));
        Assert.Equal(7, read.Tables[1].EveryDays);

        var feeds = read.Rows.Where(r => r.Kind == "feed").ToList();
        Assert.Equal(
            [new DateOnly(2024, 10, 1), new(2024, 10, 6), new(2024, 12, 21), new(2024, 12, 28), new(2025, 1, 4), new(2025, 1, 11)],
            feeds.Select(r => r.On!.Value));
        Assert.Equal(["Pinky", "Pinky", "Pinky", "Fuzzy", "Fuzzy", "Fuzzy"], feeds.Select(r => r.Prey));
        Assert.Equal("refused", feeds[^1].Outcome);
        // 76 days between two pinky feeds: saved, with a note to check the year.
        Assert.Equal("76 days after the one before it: check its year.", feeds[2].Check);

        var sheds = read.Rows.Where(r => r.Kind == "shed").ToList();
        Assert.Equal([new DateOnly(2024, 10, 15), new(2024, 12, 1), new(2025, 2, 3)], sheds.Select(r => r.On!.Value));
        Assert.Equal([11m, 12.5m, null], sheds.Select(r => r.LengthInches));
    }

    [Fact]
    public void A_date_that_lands_after_today_or_cant_be_read_is_flagged_and_not_saved()
    {
        var files = new List<HistoryFile> { new("Sheet 1-Hopper.csv", "Fed\nMay 20\nMay 27\nsomething 12\nJun 3\n") };
        var rows = PetHistory.Read(files, new DateOnly(2025, 5, 1), Today).Rows;
        Assert.Equal([null, null, "Couldn't read the date.", "That's after today, so its year doesn't fit."], rows.Select(r => r.Problem));
    }

    [Fact]
    public void With_no_year_and_no_birthday_nothing_is_read_until_the_birthday_is_set_unless_a_table_gives_it()
    {
        var feeds = new HistoryFile("Sheet 1-Pinky.csv", "Fed\nOct 1\n");
        Assert.NotNull(PetHistory.Read([feeds], null, Today).Problem);

        var withBirthday = new HistoryFile("Sheet 1-Table 1.csv", "Birthday,Sep 20, 2024\n");
        var read = PetHistory.Read([withBirthday, feeds], null, Today);
        Assert.Null(read.Problem);
        Assert.Equal(Born, read.Birthday);
        Assert.Equal(new DateOnly(2024, 10, 1), read.Rows.Single().On);
    }

    [Fact]
    public void The_apps_own_format_reads_any_pet_with_years_given_and_units()
    {
        const string csv = "Date,Type,Prey,Length,Weight (lb),Notes\n2025-01-05,Weight,,,9.5,\n2025-02-01,fed,small rat,,,\n2025-02-08,refused,small rat,,,in blue\n2025-03-01,Shed,,41 in,,\n2025-03-02,nap,,,,\n";
        var rows = PetHistory.Read([new HistoryFile("mine.csv", csv)], null, Today).Rows;
        Assert.Equal(4309.1m, rows[0].WeightGrams);
        Assert.Equal(("feed", "done", "small rat"), (rows[1].Kind, rows[1].Outcome, rows[1].Prey));
        Assert.Equal(("refused", "in blue"), (rows[2].Outcome, rows[2].Notes));
        Assert.Equal(41m, rows[3].LengthInches);
        Assert.Equal("Type is “nap”: use fed, refused, shed or weight.", rows[4].Problem);
    }

    [Theory]
    [InlineData("Mar 4", 3, 4, null)]
    [InlineData("3/4", 3, 4, null)]
    [InlineData("Tue, Mar 4", 3, 4, null)]
    [InlineData("Feb 29", 2, 29, null)]
    [InlineData("2024-03-04", 3, 4, 2024)]
    [InlineData("3/4/24", 3, 4, 2024)]
    [InlineData("March 4, 2024", 3, 4, 2024)]
    public void Dates_are_read_with_or_without_a_year(string text, int month, int day, int? year)
    {
        Assert.True(PetHistory.TryDate(text, out var d));
        Assert.Equal(new PetHistory.PartDate(month, day, year), d);
    }

    [Fact]
    public void Feb_29_waits_for_a_leap_year_and_lengths_and_sizes_read_naturally()
    {
        Assert.Equal(new DateOnly(2028, 2, 29), PetHistory.NextOnOrAfter(2, 29, new DateOnly(2025, 3, 1)));
        Assert.Equal(34m, PetHistory.Length("2 ft 10 in"));
        Assert.Equal(33.9m, PetHistory.Length("86 cm"));
        Assert.Null(PetHistory.Length("blue"));
        Assert.True(PetHistory.Rank("Double Pinky") < PetHistory.Rank("Small Fuzzy"));
        Assert.True(PetHistory.Rank("Hopper") < PetHistory.Rank("Weaned"));
        Assert.True(PetHistory.Rank("Small mouse") < PetHistory.Rank("Small rat"));
        Assert.Null(PetHistory.Rank("Chicken thigh"));
    }

    private static readonly List<GuideRow> Guide =
    [
        new(Guid.NewGuid(), 0, 3, null, null, 0, 30, "Fuzzy", "5-8 g", 5, 7),
        new(Guid.NewGuid(), 3, 6, null, null, 30, 100, "Hopper", "10-15 g", 7, 9),
        new(Guid.NewGuid(), 6, 12, null, null, 100, 300, "Small rat", "25-35 g", 10, 12),
    ];

    [Fact]
    public void The_guide_picks_the_row_that_fits_most_and_moves_up_at_a_boundary()
    {
        Assert.Equal("Fuzzy", FeedingGuide.Pick(Guide, 2, null, 25)!.Prey);
        Assert.Equal("Hopper", FeedingGuide.Pick(Guide, 3, null, 30)!.Prey); // on the line: the later row
        Assert.Equal("Small rat", FeedingGuide.Pick(Guide, 5, null, 150)!.Prey); // age says hopper, weight says small rat: the one that fits one, later
        Assert.Null(FeedingGuide.Pick(Guide, null, 30, null)); // nothing to go by: no row gives a length
        Assert.Equal("Hopper", FeedingGuide.MoveUp(Guide, Guide[1], "fuzzy"));
        Assert.Null(FeedingGuide.MoveUp(Guide, Guide[1], "Hopper"));
        Assert.Null(FeedingGuide.MoveUp(Guide, Guide[0], "Hopper"));
        Assert.Null(FeedingGuide.MoveUp(Guide, Guide[1], "Quail"));
    }

    [Fact]
    public void A_guide_reads_from_a_csv_with_ranges_and_units()
    {
        const string csv = "Age,Length (in),Weight,Prey size,Prey weight,Feed every\n0-3 mo,10-16,<30 g,Fuzzy,5-8 g,5-7 days\n1-2 yr,,1-2 lb,Small rat,25-35 g,10–12\n3+ yr,,,Medium rat,,14\n,,,,,\n";
        var rows = FeedingGuide.ReadCsv(csv);
        Assert.Equal((0m, 3m, 10m, 16m, (decimal?)null, 30m, "Fuzzy", "5-8 g", 5, 7),
            (rows[0].AgeFrom, rows[0].AgeTo, rows[0].LengthFrom, rows[0].LengthTo, rows[0].WeightFrom, rows[0].WeightTo, rows[0].Prey, rows[0].PreyWeight, rows[0].EveryFrom!.Value, rows[0].EveryTo!.Value));
        Assert.Equal((12m, 24m, 453.6m, 907.2m, 10, 12), (rows[1].AgeFrom, rows[1].AgeTo, rows[1].WeightFrom, rows[1].WeightTo, rows[1].EveryFrom!.Value, rows[1].EveryTo!.Value));
        Assert.Equal((36m, (decimal?)null, 14, 14), (rows[2].AgeFrom, rows[2].AgeTo, rows[2].EveryFrom!.Value, rows[2].EveryTo!.Value));
        Assert.All(rows.Take(3), r => Assert.Null(r.Problem));
        Assert.NotNull(rows[3].Problem);
    }
}
