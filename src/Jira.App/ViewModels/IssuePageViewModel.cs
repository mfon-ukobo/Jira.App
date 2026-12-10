using System;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Jira.App.Models;

namespace Jira.App.ViewModels;

/// <summary>
/// One sidebar page: a JQL query and the board that shows its issues. Loads on first visit; each page keeps its own
/// filters, view and selection.
/// </summary>
public partial class IssuePageViewModel : ViewModelBase
{
    readonly string _noun;

    /// <param name="noun">What one result is called in the summary: "open issue" gives "17 open issues across 3 projects".</param>
    /// <param name="limit">The most issues to fetch; null fetches every match.</param>
    public IssuePageViewModel(string title, string jql, string noun, string emptyText, int? limit = null,
        IssueSort sort = IssueSort.Priority, bool descending = false)
    {
        Title = title;
        Jql = jql;
        _noun = noun;
        EmptyText = emptyText;
        Limit = limit;
        Board.Sort = sort;
        Board.Descending = descending;
        Board.PropertyChanged += OnBoardChanged;
    }

    public string Title { get; }
    public string Jql { get; }
    public string EmptyText { get; }
    public int? Limit { get; }
    public IssueBoardViewModel Board { get; } = new();

    /// <summary>When the issues last came back from Jira; null until the first load.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsLoaded), nameof(Summary), nameof(Count), nameof(CountText), nameof(HasIssues), nameof(HasNoIssues))]
    public partial DateTimeOffset? LoadedAt { get; set; }

    [ObservableProperty] public partial bool IsLoading { get; set; }

    public bool IsLoaded => LoadedAt is not null;
    /// <summary>The sidebar count; null until loaded.</summary>
    public int? Count => IsLoaded ? Board.Issues.Count : null;
    public string? CountText => Count?.ToString();
    public bool HasIssues => IsLoaded && Board.Issues.Count > 0;
    public bool HasNoIssues => IsLoaded && Board.Issues.Count == 0;

    public string? Summary => !IsLoaded ? null
        : $"{Plural(Board.Issues.Count, _noun)} across {Plural(Board.Issues.Select(i => i.Fields.Project.Name).Distinct().Count(), "project")}";

    static string Plural(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    /// <summary>Forget the issues, e.g. when the site changes; the next visit loads again.</summary>
    public void Reset()
    {
        Board.Selected = null;
        Board.Issues = [];
        LoadedAt = null;
    }

    /// <summary>Re-reads LoadedAt so "Updated 5m ago" keeps up with the clock.</summary>
    public void Tick() => OnPropertyChanged(nameof(LoadedAt));

    void OnBoardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IssueBoardViewModel.Issues)) return;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(HasNoIssues));
    }
}
