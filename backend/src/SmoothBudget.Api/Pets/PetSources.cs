using SmoothBudget.Api.Life;
using SmoothBudget.Core.Recurrence;

namespace SmoothBudget.Api.Pets;

/// <summary>
/// Pet care on Home's task list (plan 4.3 and 5.1, DECISIONS.md 340): each routine planned for today or overdue. It
/// drops off once it's logged as done, refused or skipped. Care assigned to a connection while you're away is theirs: it
/// leaves your list and goes on theirs, with the pet's owner named (DECISIONS.md 369).
/// </summary>
public sealed class PetCareTaskSource(PetsService pets) : ITaskSource
{
    public async Task<IReadOnlyList<TaskItem>> ItemsAsync(Guid householdId, Guid viewerUserId, CancellationToken ct)
    {
        // Yours, care you assigned to a connection (theirs to do, so Quests can show it under For others), and care
        // assigned to you (from its owner; DECISIONS.md 386).
        var mine = await pets.PlannedAsync(householdId, ct);
        var assigned = (await pets.SharedWithYouAsync(householdId, viewerUserId, ct)).Assigned;
        return mine.Concat(assigned)
            .Where(p => p.Next.DaysUntil <= 0)
            .Select(p => new TaskItem("pets", $"care:{p.Routine.Id:N}", PetCare.Title(p), PetCare.Detail(p), p.Next.Planned ?? p.Next.Ideal, "todo", null,
                $"#/pets/routine/{p.Routine.Id}", true, AssignedTo: p.Next.AssignedTo, From: p.Next.AssignedToYou ? p.Owner : null))
            .ToList();
    }
}

/// <summary>
/// On the timeline (plan 4.2): when each routine is next planned, the pets' birthdays, and each day not to handle a pet
/// after a feed (DECISIONS.md 364). From pets shared with you: their birthdays and no-handling days, and care assigned to
/// you (DECISIONS.md 367, 369).
/// </summary>
public sealed class PetTimelineSource(PetsService pets) : ITimelineSource
{
    public async Task<IReadOnlyList<TimelineItem>> ItemsAsync(Guid householdId, Guid viewerUserId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var items = new List<TimelineItem>();
        foreach (var p in await pets.PlannedAsync(householdId, ct))
        {
            var day = p.Next.Planned ?? p.Next.Ideal;
            items.Add(new TimelineItem("pets", $"care:{p.Routine.Id:N}", "care", PetCare.Title(p), day.ToDateTime(TimeOnly.MinValue), null, true,
                PetCare.Detail(p), $"#/pets/routine/{p.Routine.Id}", "pets"));
        }
        var shared = await pets.SharedWithYouAsync(householdId, viewerUserId, ct);
        foreach (var p in shared.Assigned)
        {
            var day = p.Next.Planned ?? p.Next.Ideal;
            items.Add(new TimelineItem("pets", $"care:{p.Routine.Id:N}", "care", PetCare.Title(p), day.ToDateTime(TimeOnly.MinValue), null, true,
                PetCare.Detail(p), $"#/pets/routine/{p.Routine.Id}", "pets"));
        }
        var facts = await pets.PetFactsAsync(householdId, ct);
        foreach (var pet in facts.Concat(shared.Pets))
        {
            if (pet.Birthday is not { } born) continue;
            var whose = pet.Owner is { } o ? $"{o.Name}’s {pet.Name}" : pet.Name;
            var rule = RecurrenceRule.Yearly(born.Month, born.Day);
            for (var d = Repeat.FixedOnOrAfter(rule, from); d <= to; d = Repeat.FixedOnOrAfter(rule, d.AddDays(1)))
            {
                var age = d.Year - born.Year;
                items.Add(new TimelineItem("pets", $"birthday:{pet.Id:N}:{d.Year}", "birthday", $"{whose}’s birthday", d.ToDateTime(TimeOnly.MinValue), null, true,
                    age > 0 ? $"Turns {age}" : null, $"#/pets/pet/{pet.Id}", "pets"));
            }
        }
        foreach (var pet in facts.Concat(shared.Pets))
        {
            if (pet.NoHandleUntil is not { } until || pet.LastFed is not { } fed) continue;
            var whose = pet.Owner is { } o ? $"{o.Name}’s {pet.Name}" : pet.Name;
            var detail = $"Fed {fed:ddd MMM d}: fine to handle from {until:ddd MMM d}";
            for (var d = fed < from ? from : fed; d < until && d <= to; d = d.AddDays(1))
                items.Add(new TimelineItem("pets", $"nohandle:{pet.Id:N}:{d:yyyyMMdd}", "nohandle", $"Don’t handle {whose}", d.ToDateTime(TimeOnly.MinValue), null, true,
                    detail, $"#/pets/pet/{pet.Id}", "pets"));
        }
        return items;
    }
}

public static class PetCare
{
    /// <summary>
    /// "Mochi · Due today", "2 days overdue", "Mochi, Pepper · Due tomorrow · planned around your trip", "Jordan’s Rex ·
    /// Due today · assigned to you", "Mochi · Due Sat · Jordan’s covering it".
    /// </summary>
    /// <summary>A feeding names who it's for ("Feed Hopper"); other care keeps its routine's name, with the pets below it.</summary>
    public static string Title(PlannedRoutine p) => NamesPets(p) ? $"Feed {Whose(p)}" : p.Routine.Name;

    private static bool NamesPets(PlannedRoutine p) => p.Routine.Template == "feed" && p.Routine.Name == "Feed" && p.PetNames.Count > 0;

    private static string Whose(PlannedRoutine p) => p.Owner is { } owner ? $"{owner}’s {string.Join(", ", p.PetNames)}" : string.Join(", ", p.PetNames);

    public static string Detail(PlannedRoutine p)
    {
        var parts = new List<string>();
        if (p.PetNames.Count > 0 && !NamesPets(p)) parts.Add(p.Owner is { } owner ? $"{owner}’s {string.Join(", ", p.PetNames)}" : string.Join(", ", p.PetNames));
        parts.Add(p.Next.Retry ? $"{p.Next.Label} · trying again" : p.Next.Label);
        if (p.Next.AssignedToYou) parts.Add("assigned to you");
        else if (p.Next.AssignedTo is { } name) parts.Add($"{name}’s covering it");
        else if (Around(p.Next) is { } note) parts.Add(note);
        return string.Join(" · ", parts);
    }

    /// <summary>Why the planned day isn't the ideal one (plan 4.1.1), or null when it is.</summary>
    public static string? Around(CarePlan next) => next.Fit switch
    {
        PlanFit.Outside => $"can’t fit around your trips: {Math.Abs(next.DaysOutside)} {(Math.Abs(next.DaysOutside) == 1 ? "day" : "days")} {(next.DaysOutside > 0 ? "late" : "early")}",
        PlanFit.NoHomeDay => "no home day nearby",
        PlanFit.Maybe => "on a reserve day",
        // Moved after a missed day: the label already says so.
        _ when next.Missed is not null => null,
        _ when next.Planned is { } d && d != next.Ideal => "planned around your trip",
        _ => null,
    };
}
