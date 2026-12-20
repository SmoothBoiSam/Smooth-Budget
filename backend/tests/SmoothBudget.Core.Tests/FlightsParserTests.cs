using System.Text.Json;
using SmoothBudget.Core.Flights;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Core.Tests;

/// <summary>
/// L5's schedule details (DECISIONS.md 390): planned tails, turns and the fleet per leg, hotels and layovers per overnight,
/// and crew names with every digit dropped and you left out. Every name, tail and hotel is made up (PayFixtures).
/// </summary>
public class FlightsParserTests
{
    private static readonly PayRules Rules = PayRules.Default;

    [Fact]
    public void The_text_export_gives_each_leg_its_tail_and_turn_and_each_overnight_its_hotel()
    {
        var s = ScheduleTextParser.Parse(PayFixtures.Text, Rules);
        var day1 = s.Pairings[0].Days[0];
        Assert.Equal(("N100AA", 40), (day1.Legs[0].Tail, day1.Legs[0].TurnMinutes));
        Assert.Equal(((string?)"N100AA", (int?)null), (day1.Legs[2].Tail, day1.Legs[2].TurnMinutes));
        Assert.Null(s.Pairings[0].Days[1].Legs[0].Tail);
        Assert.Equal(("Test Hotel One", 615), (day1.Hotel, day1.LayoverMinutes));
        Assert.Null(s.Pairings[0].Days[1].Hotel); // none printed
        // The header's CR7 isn't the aircraft type (L13): no leg gets one from the text export.
        Assert.All(s.Pairings.SelectMany(p => p.Days).SelectMany(d => d.Legs), l => Assert.Equal((null, false), (l.Aircraft, l.OwnType)));
    }

    [Fact]
    public void A_hotel_printed_as_tbd_is_no_hotel()
    {
        var text = PayFixtures.Text.Replace("Hotel: Test Hotel One   Layover: 10:15", "Hotel: Tbd   Layover: 10:15");
        var day1 = ScheduleTextParser.Parse(text, Rules).Pairings[0].Days[0];
        Assert.Equal(((string?)null, (int?)615), (day1.Hotel, day1.LayoverMinutes));
    }

    [Fact]
    public void Crew_names_are_read_per_trip_without_numbers_or_you()
    {
        var s = ScheduleTextParser.Parse(PayFixtures.Text, Rules);
        Assert.Equal(["T1001 02/04", "T1002 02/14"], s.Crew.Select(c => c.PairingKey));
        Assert.Equal([new CrewSeat(1, "CA", "Pretend Captain"), new CrewSeat(1, "FO", "Pretend Officer")], s.Crew[0].Seats);
        Assert.Equal(["Another Pretend", "Also Pretend"], s.Crew[1].Seats.Select(x => x.Name));
        Assert.DoesNotContain(s.Crew.SelectMany(c => c.Seats), x => x.Name.Contains("Test Attendant")); // you, from the header
    }

    [Fact]
    public void No_number_survives_the_crew_parser()
    {
        // Numbers anywhere on the line (and blank seats) never reach a name.
        var seats = CrewNames.Line(" 2. CA: 123456 Ann 7 Lee   FO:      FA: 000000 Test Attendant   FF: 98765Bo Ray4", CrewNames.Normal("Test Attendant")).ToList();
        Assert.Equal([new CrewSeat(2, "CA", "Ann Lee"), new CrewSeat(2, "FF", "Bo Ray")], seats);

        var text = PayFixtures.Text.Replace("CA: 000001 Pretend Captain", "CA: 000001 Pretend Captain 424242");
        var csv = ScheduleCsvParser.Parse(PayFixtures.Csv, Rules, ScheduleCsvParser.FindZone);
        foreach (var parsed in new[] { ScheduleTextParser.Parse(text, Rules), csv })
        {
            var names = parsed.Crew.SelectMany(c => c.Seats).Select(x => x.Name).ToList();
            Assert.NotEmpty(names);
            Assert.All(names, n => Assert.DoesNotContain(n, char.IsDigit));
            Assert.DoesNotContain("Pretend", JsonSerializer.Serialize(parsed)); // and they stay out of the stored month
        }
    }

    [Fact]
    public void The_csv_gives_the_text_export_each_legs_own_type_and_nothing_else()
    {
        var text = ScheduleTextParser.Parse(PayFixtures.Text, Rules);
        Assert.All(text.Pairings.SelectMany(p => p.Days).SelectMany(d => d.Legs), l => Assert.False(l.OwnType)); // no type from the text
        var csv = ScheduleCsvParser.Parse(PayFixtures.Csv.Replace(",CRJ,", ",CR5,"), Rules, ScheduleCsvParser.FindZone);
        Assert.All(csv.Pairings.SelectMany(p => p.Days).SelectMany(d => d.Legs), l => Assert.True(l.OwnType));

        var (filled, matched) = text.WithAircraftFrom(csv);
        Assert.Equal(14, matched); // every row of the CSV
        var legs = filled.Pairings.SelectMany(p => p.Days).SelectMany(d => d.Legs).Where(l => l.Flight.All(char.IsAsciiDigit)).ToList();
        Assert.All(legs, l => Assert.Equal(("CR5", true), (l.Aircraft, l.OwnType)));
        Assert.Equal(text.CreditMinutes, filled.CreditMinutes); // the text's times and credit stay
        Assert.Equal(text.Pairings.Select(p => p.Key), filled.Pairings.Select(p => p.Key));

        // A leg without its own type gives nothing.
        Assert.Equal(0, csv.WithAircraftFrom(text).Matched);
    }

    [Fact]
    public void The_csv_gives_tails_types_and_crew_leaving_out_the_attendant_on_every_leg()
    {
        var s = ScheduleCsvParser.Parse(PayFixtures.Csv, Rules, ScheduleCsvParser.FindZone);
        var first = s.Pairings[0].Days[0].Legs[0];
        Assert.Equal(("N100AA", "CRJ"), (first.Tail, first.Aircraft));
        var crew = Assert.Single(s.Crew);
        Assert.Equal("Trip 02/04", crew.PairingKey);
        Assert.Equal(["Pretend Captain", "Pretend Officer"], crew.Seats.Select(x => x.Name).Distinct());
        Assert.Equal([1, 2, 3], crew.Seats.Select(x => x.LegSeq).Distinct());
    }

    [Fact]
    public void Airports_give_great_circle_miles_and_unknown_ones_none()
    {
        Assert.InRange(Airports.Miles("DEN", "COS")!.Value, 70, 76);
        Assert.InRange(Airports.Miles("den", "ORD")!.Value, 880, 900);
        Assert.Null(Airports.Miles("DEN", "ZZZ"));
        Assert.Equal("Pierre", Airports.Find("PIR")!.City);
    }
}
