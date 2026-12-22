using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Budget;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Budgeting;

namespace SmoothBudget.Api.Transactions;

/// <summary>A friend's money that didn't come in its window, waiting for your answer: is it still coming?</summary>
/// <param name="MonthStart">The budget month it's for.</param>
/// <param name="MissingCents">What hasn't come: all of it, or the rest after a smaller payment.</param>
/// <param name="DueBy">When it was expected: the window's last day, or the day you said it was coming by.</param>
public sealed record LateContributionDto(
    Guid ArrangementId, DateOnly MonthStart, string MonthLabel, Guid FriendId, string FriendName, string CategoryName, long MissingCents, long ExpectedCents,
    DateOnly DueBy, bool AskedBefore, DateOnly? ComingBy = null, bool Declined = false);

/// <param name="ComingBy">Still coming, by this day.</param>
/// <param name="Declined">Not coming this month.</param>
public sealed record LateAnswerRequest(DateOnly Month, DateOnly? ComingBy, bool Declined);

/// <summary>
/// A friend's money that's late (DECISIONS.md 458). Once its window passes with nothing (or less than usual), Budget asks
/// whether it's still coming. "Yes, by a day": it counts toward Left to Spend again until that day, and her payment by then
/// counts for its month, even after the month ends. If that day passes too, it asks again. "No": it's out of that month
/// (out of the month you said it in, when its own month has already closed counting it as coming). This month's and last
/// month's are asked about.
/// </summary>
public sealed class LateContributionService(AppDbContext db, TimeProvider clock, BudgetMonthService months, CategorizationService categorization)
{
    /// <summary>The longest you can say it's still coming for, from today.</summary>
    public const int MaxDays = 60;

    /// <summary>Every friend's money from this budget month or the last that's late or short and not answered "No".</summary>
    public async Task<List<LateContributionDto>> OpenAsync(Guid householdId, CancellationToken ct)
    {
        var arrangements = await db.PartnerArrangements.AsNoTracking().Where(a => a.HouseholdId == householdId)
            .Include(a => a.Friend).Include(a => a.Category).ToListAsync(ct);
        if (arrangements.Count == 0) return [];
        var (calendar, today) = await ContextAsync(householdId, ct);
        var now = calendar.MonthContaining(today);
        var list = new List<LateContributionDto>();
        var last = calendar.MonthContaining(now.Start.AddDays(-1));
        // Last month's only while it's still open, or when you said it was still coming: a month that closed without it
        // already counted it as missing.
        var lastClosed = await db.BudgetMonths.AnyAsync(m => m.HouseholdId == householdId && m.StartDate == last.Start && m.ClosedUtc != null, ct);
        var lastAnswered = await db.ContributionDelays.Where(d => d.HouseholdId == householdId && d.MonthStart == last.Start && d.ComingBy != null)
            .Select(d => d.ArrangementId).ToListAsync(ct);
        foreach (var range in new[] { last, now })
            foreach (var s in await months.ContributionsAsync(householdId, range, ct))
            {
                if (range == last && lastClosed && !lastAnswered.Contains(s.ArrangementId)) continue;
                if (s.Declined || !(s.State == ContributionState.Late || s.State == ContributionState.DifferentAmount && s.ShortfallCents > 0)) continue;
                if (arrangements.FirstOrDefault(a => a.Id == s.ArrangementId) is not { } a) continue;
                list.Add(Dto(a, range, s));
            }
        return list;
    }

    /// <summary>One month's, for the question's page (late or not).</summary>
    public async Task<LateContributionDto?> OneAsync(Guid householdId, Guid arrangementId, DateOnly month, CancellationToken ct)
    {
        var a = await db.PartnerArrangements.AsNoTracking().Include(x => x.Friend).Include(x => x.Category)
            .SingleOrDefaultAsync(x => x.Id == arrangementId && x.HouseholdId == householdId, ct);
        if (a is null) return null;
        var (calendar, _) = await ContextAsync(householdId, ct);
        var range = calendar.MonthContaining(month);
        var s = (await months.ContributionsAsync(householdId, range, ct)).FirstOrDefault(x => x.ArrangementId == arrangementId);
        return s is null ? null : Dto(a, range, s);
    }

    /// <summary>Your answer: still coming by a day (from tomorrow, at most <see cref="MaxDays"/> out), or not coming.</summary>
    public async Task<(bool Found, string? Problem)> AnswerAsync(Guid householdId, Guid arrangementId, LateAnswerRequest req, CancellationToken ct)
    {
        var a = await db.PartnerArrangements.AsNoTracking().SingleOrDefaultAsync(x => x.Id == arrangementId && x.HouseholdId == householdId, ct);
        if (a is null) return (false, null);
        var (calendar, today) = await ContextAsync(householdId, ct);
        var range = calendar.MonthContaining(req.Month);
        if (!req.Declined && (req.ComingBy is not { } by || by <= today || by > today.AddDays(MaxDays)))
            return (true, $"Pick a day from tomorrow to {today.AddDays(MaxDays):MMM d}.");
        var row = await db.ContributionDelays.SingleOrDefaultAsync(d => d.ArrangementId == arrangementId && d.MonthStart == range.Start, ct);
        if (row is null)
            db.ContributionDelays.Add(row = new ContributionDelay { Id = Guid.NewGuid(), HouseholdId = householdId, ArrangementId = arrangementId, MonthStart = range.Start });
        if (req.Declined)
        {
            // Its month already closed counting it as coming: what's missing comes out of this month instead.
            var closed = await db.BudgetMonths.AnyAsync(m => m.HouseholdId == householdId && m.StartDate == range.Start && m.ClosedUtc != null, ct);
            var missing = closed && row.ComingBy is not null
                ? (await months.ContributionsAsync(householdId, range, ct)).Where(s => s.ArrangementId == arrangementId).Sum(s => Math.Max(0, s.ExpectedCents - s.ReceivedCents))
                : 0;
            (row.Declined, row.ComingBy, row.DeclinedOn, row.CarryCents) = (true, null, today, missing);
        }
        else
            (row.Declined, row.ComingBy, row.DeclinedOn, row.CarryCents) = (false, req.ComingBy, null, 0);
        row.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        // A payment of hers that's already here may be the one.
        await categorization.MatchContributionsAsync(householdId, ct);
        return (true, null);
    }

    private static LateContributionDto Dto(PartnerArrangement a, BudgetMonthRange range, ContributionStatus s) =>
        new(a.Id, range.Start, range.Start.ToString("MMMM", System.Globalization.CultureInfo.InvariantCulture), a.FriendId, a.Friend.Name, a.Category.Name,
            Math.Max(0, s.ExpectedCents - s.ReceivedCents), s.ExpectedCents, s.ComingBy ?? s.WindowEnd, s.ComingBy is not null, s.ComingBy, s.Declined);

    private async Task<(BudgetMonthCalendar Calendar, DateOnly Today)> ContextAsync(Guid householdId, CancellationToken ct)
    {
        var h = await db.Households.AsNoTracking().SingleAsync(x => x.Id == householdId, ct);
        return (await BudgetMonthService.CalendarAsync(db, h, ct), Home.HomeSummaryService.TodayIn(h.TimeZoneId, clock));
    }
}
