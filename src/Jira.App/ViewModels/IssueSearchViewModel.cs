using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jira.App.Services;

namespace Jira.App.ViewModels;

/// <summary>
/// State behind IssueSearchBox: debounced search-as-you-type, a results dropdown, and keyboard selection.
/// The owner supplies how to search (scope, site) and what opening a result does.
/// </summary>
public partial class IssueSearchViewModel : ViewModelBase
{
    /// <summary>Shorter queries do not search: one letter matches nearly everything.</summary>
    public const int MinLength = 2;

    readonly Func<string, CancellationToken, Task<IReadOnlyList<Issue>>> _search;
    readonly Action<Issue> _open;
    readonly TimeSpan _debounce;
    CancellationTokenSource? _pending;

    public IssueSearchViewModel(Func<string, CancellationToken, Task<IReadOnlyList<Issue>>> search, Action<Issue> open,
        TimeSpan? debounce = null)
    {
        _search = search;
        _open = open;
        _debounce = debounce ?? TimeSpan.FromMilliseconds(250);
    }

    [ObservableProperty] public partial string? Query { get; set; }
    [ObservableProperty] public partial string Placeholder { get; set; } = "Search issues";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasResults))]
    public partial IReadOnlyList<Issue> Results { get; private set; } = [];
    [ObservableProperty] public partial Issue? Selected { get; set; }
    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial bool IsSearching { get; private set; }
    /// <summary>"No issues match…" or an error; null while results show.</summary>
    [ObservableProperty] public partial string? Message { get; private set; }

    public bool HasResults => Results.Count > 0;

    /// <summary>Completes when the search for the latest Query has finished (for tests).</summary>
    public Task Settled { get; private set; } = Task.CompletedTask;

    partial void OnQueryChanged(string? value) => Settled = RunAsync(value?.Trim() ?? "");

    async Task RunAsync(string text)
    {
        _pending?.Cancel();
        var pending = _pending = new CancellationTokenSource();
        if (text.Length < MinLength)
        {
            (Results, Selected, Message, IsSearching, IsOpen) = ([], null, null, false, false);
            return;
        }
        (IsOpen, IsSearching) = (true, true);
        try
        {
            await Task.Delay(_debounce, pending.Token); // Wait for a pause in typing before asking Jira.
            var found = await _search(text, pending.Token);
            if (pending.IsCancellationRequested) return; // A newer query owns the dropdown now.
            Results = found;
            Selected = found.FirstOrDefault();
            Message = found.Count == 0 ? $"No issues match “{text}”" : null;
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
        }
        catch (Exception e) when (!pending.IsCancellationRequested)
        {
            (Results, Selected, Message) = ([], null, "Search failed: " + e.Message);
        }
        finally
        {
            if (_pending == pending) IsSearching = false;
        }
    }

    /// <summary>Arrow keys: moves the highlight, wrapping at either end.</summary>
    public void MoveSelection(int delta)
    {
        if (Results.Count == 0) return;
        IsOpen = true;
        var index = Selected is null ? -1 : Results.ToList().IndexOf(Selected);
        Selected = Results[((index + delta) % Results.Count + Results.Count) % Results.Count];
    }

    /// <summary>Enter: opens the highlighted result.</summary>
    public void OpenSelected() => Open(Selected);

    [RelayCommand]
    void Open(Issue? issue)
    {
        if (issue is null) return;
        _open(issue);
        IsOpen = false;
    }

    /// <summary>Escape: closes the dropdown first, then clears the box.</summary>
    public void Dismiss()
    {
        if (IsOpen) IsOpen = false;
        else Query = null;
    }

    /// <summary>Focusing the box again brings back the last results.</summary>
    public void Reopen()
    {
        if ((Query?.Trim().Length ?? 0) >= MinLength) IsOpen = true;
    }

    /// <summary>Forget the query and results, e.g. when the site changes.</summary>
    public void Reset() => Query = null;
}
