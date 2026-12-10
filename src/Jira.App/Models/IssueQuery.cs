using System;
using System.Collections.Generic;
using System.Linq;
using Jira.App.Services;

namespace Jira.App.Models;

/// <summary>JiraOrder keeps the order Jira returned (e.g. most recently viewed first).</summary>
public enum IssueSort { Priority, Updated, Created, DueDate, Key, Summary, Status, Project, Assignee, JiraOrder }

public enum IssueGrouping { None, Status, Project, Type, Priority, Assignee, Parent, DueDate }

/// <summary>The one-click views above a board, each a fixed slice of the open issues.</summary>
public enum QuickView { All, InProgress, ToDo, Done, Overdue, DueSoon }

/// <summary>A run of issues under one heading. Title is null when the issues are not grouped.</summary>
public record IssueGroup(string? Title, IReadOnlyList<Issue> Issues)
{
    public int Count => Issues.Count;
}

/// <summary>A kanban column: one status, with how many visible issues are in it across all lanes.</summary>
public record KanbanColumn(string Status, string? CategoryKey, int Count);

/// <summary>A swimlane: one group, split into one cell per KanbanColumn, in the same order.</summary>
public record KanbanLane(string? Title, int Count, IReadOnlyList<KanbanCell> Cells);
public record KanbanCell(IReadOnlyList<Issue> Issues);

/// <summary>Sorting, grouping and kanban layout of issues. Pure: no UI, no I/O, so pages and tests share it.</summary>
public static class IssueQuery
{
    /// <summary>The direction each sort starts in when picked: newest first for dates, A to Z and most urgent first otherwise.</summary>
    public static bool DefaultDescending(IssueSort sort) => sort is IssueSort.Updated or IssueSort.Created;

    /// <summary>Sorts by the chosen key. Issues missing that value (no due date, no priority…) always go last.</summary>
    public static List<Issue> Sort(IEnumerable<Issue> issues, IssueSort sort, bool descending)
    {
        if (sort == IssueSort.JiraOrder) return descending ? issues.Reverse().ToList() : issues.ToList();
        Func<Issue, IComparable?> key = sort switch
        {
            IssueSort.Priority => i => i.Fields.Priority is { } p ? PriorityRank(p.Name) : null,
            IssueSort.Updated => i => i.Fields.Updated,
            IssueSort.Created => i => i.Fields.Created,
            IssueSort.DueDate => i => i.Fields.DueDate,
            IssueSort.Key => i => KeyOrder(i.Key),
            IssueSort.Summary => i => i.Fields.Summary.ToLowerInvariant(),
            IssueSort.Status => i => (CategoryRank(i.Fields.Status), i.Fields.Status.Name),
            IssueSort.Project => i => i.Fields.Project.Name,
            IssueSort.Assignee => i => i.Fields.Assignee?.DisplayName,
            _ => throw new ArgumentOutOfRangeException(nameof(sort)),
        };
        var ordered = issues.OrderBy(i => key(i) is null);
        ordered = descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key);
        return ordered.ThenBy(i => KeyOrder(i.Key)).ToList();
    }

    /// <summary>Splits already-sorted issues into groups, keeping their order inside each group.</summary>
    public static IReadOnlyList<IssueGroup> Group(IReadOnlyList<Issue> sorted, IssueGrouping by, DateOnly today)
    {
        if (by == IssueGrouping.None) return [new IssueGroup(null, sorted)];
        return sorted
            .GroupBy(i => GroupOf(i, by, today))
            .OrderBy(g => g.Key.Rank).ThenBy(g => g.Key.Title, StringComparer.OrdinalIgnoreCase)
            .Select(g => new IssueGroup(g.Key.Title, g.ToList()))
            .ToList();
    }

    /// <summary>Columns are the statuses present, in workflow order (to do, in progress, done); lanes are the groups.</summary>
    public static (IReadOnlyList<KanbanColumn> Columns, IReadOnlyList<KanbanLane> Lanes) Kanban(IReadOnlyList<IssueGroup> groups)
    {
        var all = groups.SelectMany(g => g.Issues).ToList();
        var statuses = all.Select(i => i.Fields.Status)
            .DistinctBy(s => s.Name)
            .OrderBy(CategoryRank).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var columns = statuses
            .Select(s => new KanbanColumn(s.Name, s.StatusCategory.Key, all.Count(i => i.Fields.Status.Name == s.Name)))
            .ToList();
        var lanes = groups
            .Select(g => new KanbanLane(g.Title, g.Count, statuses
                .Select(s => new KanbanCell(g.Issues.Where(i => i.Fields.Status.Name == s.Name).ToList()))
                .ToList()))
            .ToList();
        return (columns, lanes);
    }

    /// <summary>True when the issue's key, summary, assignee, parent or a label contains the text (case-insensitive).</summary>
    public static bool MatchesText(Issue issue, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        var f = issue.Fields;
        return new[] { issue.Key, f.Summary, f.Assignee?.DisplayName, f.Parent?.Key, f.Parent?.Fields.Summary }
            .Concat(f.Labels ?? [])
            .Any(s => s?.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase) == true);
    }

    public static bool IsDone(Issue issue) => issue.Fields.Status.StatusCategory.Key == "done";

    /// <summary>Finished work is never overdue or due, whatever its due date says.</summary>
    public static bool IsOverdue(Issue issue, DateOnly today) => !IsDone(issue) && issue.Fields.DueDate < today;

    public static bool IsDueWithinAWeek(Issue issue, DateOnly today) =>
        !IsDone(issue) && issue.Fields.DueDate is { } due && due >= today && due <= today.AddDays(7);

    public static bool InView(Issue issue, QuickView view, DateOnly today) => view switch
    {
        QuickView.InProgress => issue.Fields.Status.StatusCategory.Key == "indeterminate",
        QuickView.ToDo => issue.Fields.Status.StatusCategory.Key is not ("indeterminate" or "done"),
        QuickView.Done => IsDone(issue),
        QuickView.Overdue => IsOverdue(issue, today),
        QuickView.DueSoon => IsDueWithinAWeek(issue, today),
        _ => true,
    };

    static (int Rank, string Title) GroupOf(Issue i, IssueGrouping by, DateOnly today) => by switch
    {
        IssueGrouping.Status => (CategoryRank(i.Fields.Status), i.Fields.Status.Name),
        IssueGrouping.Project => (0, i.Fields.Project.Name),
        IssueGrouping.Type => (0, i.Fields.IssueType.Name),
        IssueGrouping.Priority => i.Fields.Priority is { } p ? (PriorityRank(p.Name), p.Name) : (int.MaxValue, "No priority"),
        IssueGrouping.Assignee => i.Fields.Assignee is { } a ? (0, a.DisplayName) : (1, "Unassigned"),
        IssueGrouping.Parent => i.Fields.Parent is { } p ? (0, $"{p.Key} {p.Fields.Summary}") : (1, "No parent"),
        IssueGrouping.DueDate => DueBucket(i.Fields.DueDate, today),
        _ => throw new ArgumentOutOfRangeException(nameof(by)),
    };

    static (int, string) DueBucket(DateOnly? due, DateOnly today) => due switch
    {
        null => (4, "No due date"),
        { } d when d < today => (0, "Overdue"),
        { } d when d == today => (1, "Due today"),
        { } d when d <= today.AddDays(7) => (2, "Due in the next 7 days"),
        _ => (3, "Due later"),
    };

    // shortcut: ranks Jira's default priority names; a custom priority scheme sorts after Lowest. Read /rest/api/3/priority if that matters.
    static int PriorityRank(string name) => name.ToLowerInvariant() switch
    {
        "highest" or "blocker" => 0,
        "high" or "critical" => 1,
        "medium" or "major" => 2,
        "low" or "minor" => 3,
        "lowest" or "trivial" => 4,
        _ => 5,
    };

    static int CategoryRank(IssueStatus s) => s.StatusCategory.Key switch
    {
        "new" => 0,
        "indeterminate" => 1,
        "done" => 2,
        _ => 0,
    };

    /// <summary>"APP-12" sorts before "APP-100": project key alphabetically, then the number.</summary>
    static (string, int) KeyOrder(string key)
    {
        var dash = key.LastIndexOf('-');
        return dash > 0 && int.TryParse(key.AsSpan(dash + 1), out var n) ? (key[..dash], n) : (key, 0);
    }
}
