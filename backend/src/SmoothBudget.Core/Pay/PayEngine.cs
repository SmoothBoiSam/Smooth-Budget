namespace SmoothBudget.Core.Pay;

/// <param name="Start">The first day the check covers.</param>
/// <param name="PayDate">When it's paid, after the weekend and holiday shifts.</param>
public record PayPeriod(DateOnly Start, DateOnly End, DateOnly PayDate)
{
    /// <summary>The 16th to the end of the month, paid on the 7th: the check that carries once-a-month items.</summary>
    public bool SecondHalf => Start.Day >= 16;
}

/// <summary>Semimonthly pay dates (SPEC 5.4, Appendix A): the 1st to the 15th is paid on the 22nd; the 16th to the end on the 7th of the next month.</summary>
public static class PayCalendar
{
    public static PayPeriod PeriodContaining(DateOnly day, PayRules rules)
    {
        if (day.Day <= 15)
        {
            var start = new DateOnly(day.Year, day.Month, 1);
            return new PayPeriod(start, start.AddDays(14), PayDate(new DateOnly(day.Year, day.Month, rules.FirstHalfPayDay), rules));
        }
        var s = new DateOnly(day.Year, day.Month, 16);
        var end = new DateOnly(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month));
        var next = end.AddDays(1);
        return new PayPeriod(s, end, PayDate(new DateOnly(next.Year, next.Month, rules.SecondHalfPayDay), rules));
    }

    /// <summary>The checks paid on or after <paramref name="from"/>, in order.</summary>
    public static IEnumerable<PayPeriod> From(DateOnly from, PayRules rules)
    {
        var p = PeriodContaining(from.AddMonths(-1), rules);
        while (true)
        {
            if (p.PayDate >= from) yield return p;
            p = PeriodContaining(p.End.AddDays(1), rules);
        }
    }

    /// <summary>A Saturday moves earlier, a Sunday later, and a holiday to the next day.</summary>
    public static DateOnly PayDate(DateOnly nominal, PayRules rules)
    {
        var d = nominal;
        if (d.DayOfWeek == DayOfWeek.Saturday) d = d.AddDays(-1);
        else if (d.DayOfWeek == DayOfWeek.Sunday) d = d.AddDays(1);
        for (var i = 0; i < 7 && (rules.Holidays.Contains(d) || d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday); i++)
            d = d.AddDays(1);
        return d;
    }
}

/// <param name="RateCentsPerHour">From years of service in the pay rules table.</param>
/// <param name="HolidayPay">Eligible for holiday pay (full-time, 90 days of employment).</param>
public record PayProfileInput(long RateCentsPerHour, bool FullTime = true, bool HolidayPay = true);

/// <summary>A month's imported schedule and your choices about it.</summary>
/// <param name="Reserve">Awarded reserve this month: the 76-hour guarantee replaces trip credit for base pay.</param>
/// <param name="OvertimeKeys">Pairings you flew as overtime (1.5×).</param>
/// <param name="PaidEntryKeys">Non-flying entries you switched on as paid (all are unpaid by default).</param>
/// <param name="DroppedKeys">Trips you dropped after importing: kept on the list, left out of pay.</param>
/// <param name="HoldingByDay">Holding minutes you entered on legs (L13), by the day they flew.</param>
public record ScheduleMonthInput(ParsedSchedule Schedule, bool Reserve, IReadOnlySet<string> OvertimeKeys, IReadOnlySet<string> PaidEntryKeys, IReadOnlySet<string>? DroppedKeys = null,
    IReadOnlyDictionary<DateOnly, int>? HoldingByDay = null)
{
    /// <summary>The trips you're flying: everything imported except the ones you dropped.</summary>
    public IEnumerable<Pairing> Flown => Schedule.Pairings.Where(p => DroppedKeys is null || !DroppedKeys.Contains(p.Key));
}

/// <param name="Name">The pay stub's name for the line, so withholding treats it the way your stubs do.</param>
/// <param name="Note">How it was figured, in plain words.</param>
public record GrossLine(string Name, long Cents, string Note);

/// <param name="HasSchedule">False when the month's schedule hasn't been imported: the check can't be forecast yet.</param>
/// <param name="Notes">Information the owner should see (below the line guarantee, unpaid entries).</param>
public record PeriodGross(PayPeriod Period, bool HasSchedule, IReadOnlyList<GrossLine> Lines, IReadOnlyList<string> Notes)
{
    public long Cents => Lines.Sum(l => l.Cents);
}

/// <summary>What one trip is expected to pay (SPEC 5.2: "each trip's expected pay").</summary>
/// <summary>What one month pays of a trip: all of it, or (Whole false) the days a carried-over trip flies in that month.</summary>
public record TripPart(TripPay Pay, int CreditMinutes, int AwayMinutes, int RevenueLegs, bool Whole);

public record TripPay(string Key, long CreditCents, long OvertimeCents, long BoardingCents, long PerDiemCents, long HoldingCents = 0)
{
    public long TotalCents => CreditCents + OvertimeCents + BoardingCents + PerDiemCents + HoldingCents;
}

/// <summary>
/// Gross pay by pay period from the schedule (SPEC 5.4). Everything is allocated by day: credit, boarding and per diem
/// belong to the pay period of the day they're earned, so a trip that straddles the 15th splits across two checks.
/// </summary>
public static class PayEngine
{
    public static PeriodGross Gross(PayPeriod period, ScheduleMonthInput? month, PayProfileInput profile, PayRules rules)
    {
        var lines = new List<GrossLine>();
        var notes = new List<string>();
        var rate = profile.RateCentsPerHour;
        var names = rules.Lines;

        if (profile.FullTime && profile.HolidayPay)
            foreach (var h in rules.Holidays.Where(h => h >= period.Start && h <= period.End).Order())
                lines.Add(new GrossLine(names.Holiday, Hm.Pay(rules.HolidayCreditMinutes, rate),
                    $"{Hm.Format(rules.HolidayCreditMinutes)} for the {h:MMM d} holiday at {Dollars(rate)}/hour."));

        if (month is null)
            return new PeriodGross(period, false, lines, notes);

        var s = month.Schedule;
        var inPeriod = (DateOnly d) => d >= period.Start && d <= period.End;

        // Credit: day credits on their days; a pairing's guarantee top-up (TAFB ÷ 4 above the day credits) on its last day.
        long regular = 0, overtime = 0;
        foreach (var p in month.Flown)
        {
            var mins = p.Days.Where(d => inPeriod(d.Date)).Sum(d => d.CreditMinutes)
                       + (inPeriod(p.Days[^1].Date) ? p.CreditMinutes - p.DayCreditSum : 0);
            if (mins == 0) continue;
            if (month.OvertimeKeys.Contains(p.Key)) overtime += mins;
            regular += mins;
        }
        foreach (var e in s.Entries.Where(e => inPeriod(DateOnly.FromDateTime(e.Start))))
        {
            if (month.PaidEntryKeys.Contains(e.Key)) regular += e.CreditMinutes;
            else notes.Add($"{e.Code} on {e.Start:MMM d} ({Hm.Format(e.CreditMinutes)} credit) is treated as unpaid. Switch it on if it's paid.");
        }

        var monthCredit = MonthCreditMinutes(month);
        if (month.Reserve)
        {
            var half = rules.ReserveGuaranteeHours * 60 / 2;
            lines.Add(new GrossLine(names.Regular, Hm.Pay(half, rate), $"Reserve: half of the {rules.ReserveGuaranteeHours}-hour guarantee ({Hm.Format(half)}) at {Dollars(rate)}/hour."));
        }
        else if (regular > 0)
        {
            lines.Add(new GrossLine(names.Regular, Hm.Pay(regular, rate), $"{Hm.Format((int)regular)} of credit at {Dollars(rate)}/hour."));
            if (overtime > 0)
                lines.Add(new GrossLine(names.Overtime, Hm.Pay(overtime, rate, rules.OvertimeMultiplier - 1m),
                    $"Overtime: the extra {(rules.OvertimeMultiplier - 1m) * 100:0}% on {Hm.Format((int)overtime)} you marked as overtime."));

            // The override goes on the check for the period in which monthly credit crosses the threshold.
            var threshold = rules.OverrideAboveHours * 60;
            if (monthCredit > threshold)
            {
                var firstHalf = MonthCreditMinutes(month, through: new DateOnly(s.Year, s.Month, 15));
                var crossesHere = period.SecondHalf ? firstHalf <= threshold : firstHalf > threshold;
                if (crossesHere && period.Start.Month == s.Month)
                    lines.Add(new GrossLine(names.Override, Hm.Pay(monthCredit - threshold, rules.OverrideCentsPerHour),
                        $"Estimate: {Hm.Format(monthCredit - threshold)} above {rules.OverrideAboveHours} hours this month at {Dollars(rules.OverrideCentsPerHour)}/hour."));
            }
        }

        var legs = month.Flown.SelectMany(p => p.Days).Where(d => inPeriod(d.Date)).Sum(d => d.RevenueLegs);
        if (legs > 0)
        {
            var perLeg = BoardingPerLeg(rate, rules);
            lines.Add(new GrossLine(names.Boarding, legs * perLeg,
                $"{legs} boarded revenue legs × {rules.BoardingHoursPerLeg:0.##} hour at {Dollars(Half(rate, rules))}/hour."));
        }

        var holding = month.HoldingByDay?.Where(h => inPeriod(h.Key)).Sum(h => h.Value) ?? 0;
        if (holding > 0)
            lines.Add(new GrossLine(names.Holding, LivePay.Holding(holding, rules), $"{Hm.Format(holding)} of holding at {Dollars(rules.HoldingCentsPerHour)}/hour."));

        var awayStart = period.Start.ToDateTime(TimeOnly.MinValue);
        var awayEnd = period.End.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var away = month.Flown.Sum(p => Overlap(p.Start, p.End, awayStart, awayEnd));
        if (away > 0)
            lines.Add(new GrossLine(names.PerDiem, Hm.Pay(away, rules.PerDiemCentsPerHour), $"{Hm.Format(away)} away from base at {Dollars(rules.PerDiemCentsPerHour)}/hour."));

        if (!month.Reserve && period.Start.Month == s.Month)
        {
            var guarantee = (profile.FullTime ? rules.LineGuaranteeHours : rules.PartTimeGuaranteeHours) * 60;
            if (monthCredit < guarantee)
                notes.Add($"This month's credit is {Hm.Format(monthCredit)}, {Hm.Format(guarantee - monthCredit)} below the {guarantee / 60}-hour line guarantee. No top-up is assumed, so the checks are lighter (information only).");
        }
        return new PeriodGross(period, true, lines, notes);
    }

    /// <summary>Each trip's expected pay, before taxes.</summary>
    public static TripPay Trip(Pairing p, bool overtime, PayProfileInput profile, PayRules rules) => new(
        p.Key, Hm.Pay(p.CreditMinutes, profile.RateCentsPerHour), overtime ? Hm.Pay(p.CreditMinutes, profile.RateCentsPerHour, rules.OvertimeMultiplier - 1m) : 0,
        p.RevenueLegs * BoardingPerLeg(profile.RateCentsPerHour, rules), Hm.Pay(p.TafbMinutes, rules.PerDiemCentsPerHour));

    /// <summary>
    /// The part of a trip that one month's schedule pays (DECISIONS.md 460): its days in that month, the guarantee top-up
    /// if its last day is there, and its time away inside the month. A trip that's all in the month is all of it.
    /// </summary>
    public static TripPart PartIn(Pairing p, ParsedSchedule month, bool overtime, PayProfileInput profile, PayRules rules)
    {
        var days = p.Days.Where(d => CarryOver.InMonth(month, d.Date)).ToList();
        if (days.Count == p.Days.Count) return new TripPart(Trip(p, overtime, profile, rules), p.CreditMinutes, p.TafbMinutes, p.RevenueLegs, true);
        var credit = days.Sum(d => d.CreditMinutes) + (days.Count > 0 && days[^1].Date == p.Days[^1].Date ? p.CreditMinutes - p.DayCreditSum : 0);
        var start = new DateTime(month.Year, month.Month, 1);
        var away = Overlap(p.Start, p.End, start, start.AddMonths(1));
        var legs = days.Sum(d => d.RevenueLegs);
        var rate = profile.RateCentsPerHour;
        return new TripPart(new TripPay(p.Key, Hm.Pay(credit, rate), overtime ? Hm.Pay(credit, rate, rules.OvertimeMultiplier - 1m) : 0,
            legs * BoardingPerLeg(rate, rules), Hm.Pay(away, rules.PerDiemCentsPerHour)), credit, away, legs, false);
    }

    /// <summary>
    /// A trip's pay after taxes (DECISIONS.md 405). Its taxes are what it adds to a typical check's, the latest pay stub's,
    /// through the withholding model: per diem stays untaxed, and taxes that are the same every check aren't charged to it.
    /// Deductions (insurance, a 401(k)) aren't taxes, so they stay in. With no model yet, it's your flat net percent of it.
    /// </summary>
    public static long AfterTax(TripPay trip, StubLineNames names, WithholdingModel? model, PayStubData? typical, int flatNetPercent)
    {
        if (model is null) return (long)Math.Round(trip.TotalCents * flatNetPercent / 100m, MidpointRounding.AwayFromZero);
        var check = typical?.Earnings.Select(e => (e.Name, e.CurrentCents)).ToList() ?? [];
        var secondHalf = typical?.SecondHalf ?? false;
        var withTrip = check.Concat([(names.Regular, trip.CreditCents), (names.Overtime, trip.OvertimeCents), (names.Boarding, trip.BoardingCents), (names.PerDiem, trip.PerDiemCents),
            (names.Holding, trip.HoldingCents)]).ToList();
        var taxes = Withholding.Apply(model, withTrip, secondHalf).TaxesCents - Withholding.Apply(model, check, secondHalf).TaxesCents;
        return trip.TotalCents - Math.Max(0, taxes);
    }

    /// <summary>
    /// The month's credit: only its own days, so a trip carried into the next month counts there for the days it flies
    /// there (and its guarantee top-up with its last day), not in both months (DECISIONS.md 460).
    /// </summary>
    public static int MonthCreditMinutes(ScheduleMonthInput month, DateOnly? through = null)
    {
        var s = month.Schedule;
        bool Counts(DateOnly d) => CarryOver.InMonth(s, d) && (through is null || d <= through);
        var total = 0;
        foreach (var p in month.Flown)
        {
            total += p.Days.Where(d => Counts(d.Date)).Sum(d => d.CreditMinutes);
            if (Counts(p.Days[^1].Date)) total += p.CreditMinutes - p.DayCreditSum;
        }
        total += s.Entries.Where(e => month.PaidEntryKeys.Contains(e.Key) && Counts(DateOnly.FromDateTime(e.Start))).Sum(e => e.CreditMinutes);
        return total;
    }

    /// <summary>Half the hourly rate (rounded to the cent, as the stubs print it) × 0.5 hour.</summary>
    public static long BoardingPerLeg(long rate, PayRules rules) =>
        (long)Math.Round(Half(rate, rules) * rules.BoardingHoursPerLeg, MidpointRounding.AwayFromZero);

    private static long Half(long rate, PayRules rules) => (long)Math.Round(rate * rules.BoardingRateFactor, MidpointRounding.AwayFromZero);

    private static int Overlap(DateTime a0, DateTime a1, DateTime b0, DateTime b1)
    {
        var s = a0 > b0 ? a0 : b0;
        var e = a1 < b1 ? a1 : b1;
        return e > s ? (int)Math.Round((e - s).TotalMinutes) : 0;
    }

    public static string Dollars(long cents) => (cents / 100m).ToString("$#,##0.00", System.Globalization.CultureInfo.InvariantCulture);
}
