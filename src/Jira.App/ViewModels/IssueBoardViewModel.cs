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
/// <summary>A quick-view tab: how many of the issues it holds, and whether it is the one shown.</summary>
public record QuickViewTab(QuickView View, string Label, int Count, bool IsSelected);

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
    [ObservableProperty] public partial QuickView View { get; set; } = QuickView.All;
    [ObservableProperty] public partial IReadOnlyList<QuickViewTab> Views { get; private set; } = [];

    /// <summary>The issue shown in the details panel; null hides the panel.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelected))]
    public partial Issue? Selected { get; set; }
    public bool HasSelected => Selected is not null;

    /// <summary>Makes the details panel for an issue; the page sets it to one that can talk to Jira.
    /// Without it the panel shows only the fields the list already has.</summary>
    public Func<Issue, IssueDetailsViewModel>? DetailsFactory { get; set; }

    /// <summary>The details panel for Selected. Kept while the same issue stays selected, so a reload does not reset it.</summary>
    [ObservableProperty] public partial IssueDetailsViewModel? Details { get; private set; }

    partial void OnSelectedChanged(Issue? value)
    {
        if (value is not null && Details?.Issue.Key == value.Key)
        {
            Details.Issue = value;
            return;
        }
        Details?.Dispose();
        Details = value is null ? null : DetailsFactory?.Invoke(value) ?? new IssueDetailsViewModel(value, null);
    }

    /// <summary>Shows an issue's new fields after it changed (status, assignee…), wherever it is in the list.</summary>
    public void Replace(Issue fresh)
    {
        if (Issues.Any(i => i.Key == fresh.Key)) Issues = Issues.Select(i => i.Key == fresh.Key ? fresh : i).ToList();
    }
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
    public string CountText => VisibleCount == Issues.Count ? $"{Issues.Count} issues" : $"Showing {VisibleCount} of {Issues.Count} issues";
    public bool HasNoMatches => Issues.Count > 0 && VisibleCount == 0;

    public string EmptyTitle => IsFiltered ? "No issues match these filters" : View switch
    {
        QuickView.InProgress => "Nothing in progress",
        QuickView.ToDo => "Nothing waiting to start",
        QuickView.Done => "Nothing done yet",
        QuickView.Overdue => "Nothing overdue",
        QuickView.DueSoon => "Nothing due in the next 7 days",
        _ => "No issues",
    };

    static readonly (QuickView View, string Label)[] ViewLabels =
    [
        (QuickView.All, "All"), (QuickView.InProgress, "In progress"), (QuickView.ToDo, "To do"), (QuickView.Done, "Done"),
        (QuickView.Overdue, "Overdue"), (QuickView.DueSoon, "Due in 7 days"),
    ];

    partial void OnIssuesChanged(IReadOnlyList<Issue> value)
    {
        foreach (var facet in Facets) facet.SetIssues(value);
        Apply();
    }

    partial void OnSearchTextChanged(string? value) => Apply();
    partial void OnViewChanged(QuickView value) => Apply();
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
    void ShowView(QuickView view) => View = view;

    /// <summary>The empty state's way out: every open issue, no filters.</summary>
    [RelayCommand]
    void ShowAll()
    {
        ClearFilters();
        View = QuickView.All;
    }

    [RelayCommand]
    void Select(Issue issue) => Selected = issue;

    [RelayCommand]
    void CloseDetails() => Selected = null;

    /// <summary>J/K and arrow keys: the next or previous issue in reading order, skipping collapsed groups.</summary>
    public void MoveSelection(int delta)
    {
        var rows = ViewMode == IssueViewMode.List
            ? Groups.Where(g => g.Group.Title is null || g.Section.IsExpanded).SelectMany(g => g.Group.Issues).ToList()
            : Lanes.Where(l => l.Lane.Title is null || l.Section.IsExpanded)
                .SelectMany(l => l.Lane.Cells.SelectMany(c => c.Issues)).ToList();
        if (rows.Count == 0) return;
        var at = Selected is null ? -1 : rows.FindIndex(r => r.Key == Selected.Key);
        Selected = rows[at < 0 ? (delta > 0 ? 0 : rows.Count - 1) : Math.Clamp(at + delta, 0, rows.Count - 1)];
    }

    public void OpenSelected()
    {
        if (Selected is { } issue) OpenIssue(issue);
    }

    [RelayCommand]
    void OpenIssue(Issue issue)
    {
        if (SiteUrl is not null)
            Process.Start(new ProcessStartInfo($"{SiteUrl.TrimEnd('/')}/browse/{issue.Key}") { UseShellExecute = true });
    }

    void Apply()
    {
        var today = _today();
        Views = ViewLabels
            .Select(v => new QuickViewTab(v.View, v.Label, Issues.Count(i => IssueQuery.InView(i, v.View, today)), v.View == View))
            // Done only appears on pages that hold finished issues (Assigned to me never does).
            .Where(t => t.View != QuickView.Done || t.Count > 0 || t.IsSelected)
            .ToList();
        var visible = IssueQuery.Sort(
            Issues.Where(i => IssueQuery.InView(i, View, today) && IssueQuery.MatchesText(i, SearchText) && Facets.All(f => f.Matches(i))),
            Sort, Descending);
        // By key: a reload brings new Issue objects, and an issue filtered out of sight closes its panel.
        if (Selected is { } selected) Selected = visible.FirstOrDefault(i => i.Key == selected.Key);
        var groups = IssueQuery.Group(visible, GroupBy, today);
        var (columns, lanes) = IssueQuery.Kanban(groups);
        Groups = groups.Select(g => new ShownGroup(g, SectionFor(g.Title))).ToList();
        Columns = columns;
        Lanes = lanes.Select(l => new ShownLane(l, SectionFor(l.Title))).ToList();
        VisibleCount = visible.Count;
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyTitle));
    }

    GroupSection SectionFor(string? title)
    {
        if (!_sections.TryGetValue((GroupBy, title), out var section))
            _sections[(GroupBy, title)] = section = new GroupSection();
        return section;
    }
}
