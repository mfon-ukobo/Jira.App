using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jira.App.Services;

namespace Jira.App.ViewModels;

/// <summary>
/// One multi-select filter (Status, Type, Project…). Options are the values present in the issues, with counts.
/// No selection means no filtering; otherwise an issue passes when any of its values is selected.
/// </summary>
public partial class FilterFacet(string title, Func<Issue, IEnumerable<string>> values) : ObservableObject
{
    public string Title { get; } = title;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial IReadOnlyList<FilterOption> Options { get; private set; } = [];

    public bool IsEmpty => Options.Count == 0;

    public int SelectedCount => Options.Count(o => o.IsSelected);
    public bool HasSelection => SelectedCount > 0;
    public string Label => HasSelection ? $"{Title}: {SelectedCount}" : Title;

    /// <summary>Raised when the selection changes, so the board can re-filter.</summary>
    public event Action? Changed;

    public bool Matches(Issue issue)
    {
        if (!HasSelection) return true;
        var selected = Options.Where(o => o.IsSelected).Select(o => o.Name).ToHashSet();
        return values(issue).Any(selected.Contains);
    }

    /// <summary>Rebuilds the options from new issues, keeping selected values that still occur.</summary>
    public void SetIssues(IEnumerable<Issue> issues)
    {
        var selected = Options.Where(o => o.IsSelected).Select(o => o.Name).ToHashSet();
        Options = issues.SelectMany(values)
            .GroupBy(v => v)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new FilterOption(g.Key, g.Count(), selected.Contains(g.Key), OnOptionChanged))
            .ToList();
        NotifySelection();
    }

    [RelayCommand]
    void Clear()
    {
        foreach (var o in Options) o.SetSilently(false);
        OnOptionChanged();
    }

    void OnOptionChanged()
    {
        NotifySelection();
        Changed?.Invoke();
    }

    void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(Label));
    }
}

public partial class FilterOption : ObservableObject
{
    readonly Action _changed;
    bool _silent;

    public FilterOption(string name, int count, bool isSelected, Action changed)
    {
        Name = name;
        Count = count;
        IsSelected = isSelected;
        _changed = changed; // Assigned after IsSelected so building the list does not re-filter once per option.
    }

    public string Name { get; }
    public int Count { get; }
    [ObservableProperty] public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        if (!_silent) _changed?.Invoke();
    }

    /// <summary>Changes the selection without re-filtering, for clearing many options at once.</summary>
    internal void SetSilently(bool value)
    {
        _silent = true;
        IsSelected = value;
        _silent = false;
    }
}
