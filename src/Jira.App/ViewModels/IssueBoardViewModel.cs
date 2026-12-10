using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jira.App.Models;
using Jira.App.Services;

namespace Jira.App.ViewModels;

public enum IssueViewMode { List, Kanban }

/// <summary>Whether one group heading is open. Shared by the list group and kanban lane of the same title.</summary>
public partial class GroupSection : ObservableObject
{
    [ObservableProperty] public partial bool IsExpanded { get; set; } = true;
}

/// <summary>A list group as shown: its issues plus its open/closed state.</summary>
public record ShownGroup(IssueGroup Group, GroupSection Section);
/// <summary>A kanban swimlane as shown: its cells plus its open/closed state.</summary>
public record ShownLane(KanbanLane Lane, GroupSection Section);

/// <summary>
/// Reusable state behind IssueBoardView, IssueListView and IssueKanbanView: give it Issues (and SiteUrl so rows open
/// in the browser) and it filters, sorts and groups them. Any page can own one and show any of the three views.
/// </summary>
public partial class IssueBoardViewModel : ViewModelBase
{
    readonly Func<DateOnly> _today;
    // Keyed by grouping and title, so a group stays collapsed while the issues are re-filtered, re-sorted or reloaded.
    readonly Dictionary<(IssueGrouping, string?), GroupSection> _sections = [];

    public IssueBoardViewModel() : this(() => DateOnly.FromDateTime(DateTime.Today)) { }

    public IssueBoardViewModel(Func<DateOnly> today)
    {
        _today = today;
        Facets =
        [
            new FilterFacet("Status", i => [i.Fields.Status.Name]),
            new FilterFacet("Type", i => [i.Fields.IssueType.Name]),
            new FilterFacet("Priority", i => [i.Fields.Priority?.Name ?? "No priority"]),
            new FilterFacet("Project", i => [i.Fields.Project.Name]),
            new FilterFacet("Assignee", i => [i.Fields.Assignee?.DisplayName ?? "Unassigned"]),
            new FilterFacet("Label", i => i.Fields.Labels ?? []),
        ];
        foreach (var facet in Facets) facet.Changed += Apply;
    }

    public static IReadOnlyList<IssueSort> SortOptions { get; } = Enum.GetValues<IssueSort>();
    public static IReadOnlyList<IssueGrouping> GroupOptions { get; } = Enum.GetValues<IssueGrouping>();

    public IReadOnlyList<FilterFacet> Facets { get; }

    [ObservableProperty] public partial IReadOnlyList<Issue> Issues { get; set; } = [];
    /// <summary>The site's browse root, e.g. https://example.atlassian.net. Rows open {SiteUrl}/browse/{key}.</summary>
    [ObservableProperty] public partial string? SiteUrl { get; set; }

    [ObservableProperty] public partial string? SearchText { get; set; }
    [ObservableProperty] public partial IssueSort Sort { get; set; } = IssueSort.Priority;
    [ObservableProperty] public partial bool Descending { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsGrouped))]
    public partial IssueGrouping GroupBy { get; set; } = IssueGrouping.None;

    /// <summary>True when there are group headings to collapse.</summary>
    public bool IsGrouped => GroupBy != IssueGrouping.None;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsList), nameof(IsKanban))]
    public partial IssueViewMode ViewMode { get; set; } = IssueViewMode.List;

    // Setters ignore false so a second click on the active view's toggle keeps it on; the notify re-checks the toggle.
    public bool IsList { get => ViewMode == IssueViewMode.List; set { if (value) ViewMode = IssueViewMode.List; OnPropertyChanged(); } }
    public bool IsKanban { get => ViewMode == IssueViewMode.Kanban; set { if (value) ViewMode = IssueViewMode.Kanban; OnPropertyChanged(); } }

    /// <summary>The visible issues for the list: filtered, sorted, grouped.</summary>
    [ObservableProperty] public partial IReadOnlyList<ShownGroup> Groups { get; private set; } = [];
    /// <summary>The visible issues for the kanban: one column per status, one lane per group.</summary>
    [ObservableProperty] public partial IReadOnlyList<KanbanColumn> Columns { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ShownLane> Lanes { get; private set; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CountText), nameof(HasNoMatches))]
    public partial int VisibleCount { get; private set; }

    public bool IsFiltered => !string.IsNullOrWhiteSpace(SearchText) || Facets.Any(f => f.HasSelection);
    public string CountText => IsFiltered ? $"Showing {VisibleCount} of {Issues.Count} issues" : $"{Issues.Count} issues";
    public bool HasNoMatches => Issues.Count > 0 && VisibleCount == 0;

    partial void OnIssuesChanged(IReadOnlyList<Issue> value)
    {
        foreach (var facet in Facets) facet.SetIssues(value);
        Apply();
    }

    partial void OnSearchTextChanged(string? value) => Apply();
    partial void OnSortChanged(IssueSort value) => Apply();
    partial void OnDescendingChanged(bool value) => Apply();
    partial void OnGroupByChanged(IssueGrouping value) => Apply();

    /// <summary>Column-header click: the current column flips direction, another column starts in its natural direction.</summary>
    [RelayCommand]
    void SortBy(IssueSort sort)
    {
        if (Sort == sort)
        {
            Descending = !Descending;
            return;
        }
        Sort = sort;
        Descending = IssueQuery.DefaultDescending(sort);
    }

    [RelayCommand]
    void ToggleDirection() => Descending = !Descending;

    [RelayCommand]
    void CollapseAll() => SetAllExpanded(false);

    [RelayCommand]
    void ExpandAll() => SetAllExpanded(true);

    void SetAllExpanded(bool expanded)
    {
        foreach (var g in Groups) g.Section.IsExpanded = expanded;
    }

    [RelayCommand]
    void ClearFilters()
    {
        SearchText = null;
        foreach (var facet in Facets) facet.ClearCommand.Execute(null);
    }

    [RelayCommand]
    void OpenIssue(Issue issue)
    {
        if (SiteUrl is not null)
            Process.Start(new ProcessStartInfo($"{SiteUrl.TrimEnd('/')}/browse/{issue.Key}") { UseShellExecute = true });
    }

    void Apply()
    {
        var visible = IssueQuery.Sort(
            Issues.Where(i => IssueQuery.MatchesText(i, SearchText) && Facets.All(f => f.Matches(i))), Sort, Descending);
        var groups = IssueQuery.Group(visible, GroupBy, _today());
        var (columns, lanes) = IssueQuery.Kanban(groups);
        Groups = groups.Select(g => new ShownGroup(g, SectionFor(g.Title))).ToList();
        Columns = columns;
        Lanes = lanes.Select(l => new ShownLane(l, SectionFor(l.Title))).ToList();
        VisibleCount = visible.Count;
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(CountText));
    }

    GroupSection SectionFor(string? title)
    {
        if (!_sections.TryGetValue((GroupBy, title), out var section))
            _sections[(GroupBy, title)] = section = new GroupSection();
        return section;
    }
}
