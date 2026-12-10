using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jira.App.Services;

namespace Jira.App.ViewModels;

/// <summary>A comment ready to show: who, when, and its body as display lines.</summary>
public record CommentItem(string Author, DateTimeOffset Created, IReadOnlyList<DocLine> Body);

/// <summary>
/// The details panel for one issue: reads its description, comments and allowed status moves, and changes its
/// status, assignee and comments. Without a service (or without write access) it shows what the issue already holds.
/// Dispose it when the panel moves to another issue, so late replies are dropped.
/// </summary>
public partial class IssueDetailsViewModel : ViewModelBase, IDisposable
{
    readonly IIssueService? _service;
    readonly Action<Issue> _changed;
    readonly Action? _requestWriteAccess;
    readonly CancellationTokenSource _life = new();
    readonly TimeSpan _searchDelay;
    CancellationTokenSource? _assigneeSearch;

    /// <param name="changed">Told the issue's fresh fields after each change, so lists can show them.</param>
    /// <param name="requestWriteAccess">Starts a new sign-in that grants write access.</param>
    /// <param name="loadDelay">Waits this long before loading, so moving quickly through a list loads only where it stops.</param>
    public IssueDetailsViewModel(Issue issue, IIssueService? service, Action<Issue>? changed = null,
        Action? requestWriteAccess = null, TimeSpan? loadDelay = null, TimeSpan? searchDelay = null)
    {
        Issue = issue;
        _service = service;
        _changed = changed ?? (_ => { });
        _requestWriteAccess = requestWriteAccess;
        _searchDelay = searchDelay ?? TimeSpan.FromMilliseconds(250);
        Loaded = service is null ? Task.CompletedTask : LoadAsync(loadDelay ?? TimeSpan.FromMilliseconds(150));
    }

    [ObservableProperty] public partial Issue Issue { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDescription), nameof(HasNoDescription))]
    public partial IReadOnlyList<DocLine>? Description { get; private set; }
    public bool HasDescription => Description is { Count: > 0 };
    public bool HasNoDescription => Description is { Count: 0 };

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommentsTitle))]
    public partial IReadOnlyList<CommentItem> Comments { get; private set; } = [];
    public string CommentsTitle => Comments.Count == 0 ? "Comments" : $"Comments ({Comments.Count})";

    /// <summary>The status moves the workflow allows right now; empty without write access.</summary>
    [ObservableProperty] public partial IReadOnlyList<Transition> Transitions { get; private set; } = [];

    [ObservableProperty] public partial bool IsLoading { get; private set; }
    [ObservableProperty] public partial string? LoadError { get; private set; }

    /// <summary>A change is being sent; the controls that send changes are disabled meanwhile.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIdle)), NotifyCanExecuteChangedFor(nameof(AddCommentCommand))]
    public partial bool IsBusy { get; private set; }
    public bool IsIdle => !IsBusy;
    [ObservableProperty] public partial string? ActionError { get; private set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddCommentCommand))]
    public partial string? NewComment { get; set; }

    [ObservableProperty] public partial string? AssigneeQuery { get; set; }
    [ObservableProperty] public partial IReadOnlyList<JiraUser> AssigneeOptions { get; private set; } = [];
    [ObservableProperty] public partial bool IsSearchingAssignees { get; private set; }

    public bool CanEdit => _service?.CanWrite == true;
    /// <summary>Signed in, but without permission to change issues: offer to sign in again.</summary>
    public bool NeedsWriteAccess => _service is { CanWrite: false };

    /// <summary>Completes when the first load has finished (for tests).</summary>
    public Task Loaded { get; }
    /// <summary>Completes when the latest assignee search has finished (for tests).</summary>
    public Task AssigneesSearched { get; private set; } = Task.CompletedTask;

    async Task LoadAsync(TimeSpan delay)
    {
        var ct = _life.Token;
        try
        {
            await Task.Delay(delay, ct);
            IsLoading = true;
            await Task.WhenAll(LoadDescriptionAsync(ct), LoadCommentsAsync(ct), LoadTransitionsAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LoadError = "Could not load everything from Jira: " + e.Message;
        }
        finally
        {
            if (!ct.IsCancellationRequested) IsLoading = false;
        }
    }

    async Task LoadDescriptionAsync(CancellationToken ct)
    {
        var description = await _service!.GetDescriptionAsync(Issue.Key, ct);
        if (!ct.IsCancellationRequested) Description = Adf.ToLines(description);
    }

    async Task LoadCommentsAsync(CancellationToken ct)
    {
        var comments = await _service!.GetCommentsAsync(Issue.Key, ct);
        if (!ct.IsCancellationRequested)
            Comments = comments.Select(c => new CommentItem(c.Author?.DisplayName ?? "Someone", c.Created, Adf.ToLines(c.Body))).ToList();
    }

    async Task LoadTransitionsAsync(CancellationToken ct)
    {
        if (!CanEdit) return;
        var transitions = await _service!.GetTransitionsAsync(Issue.Key, ct);
        if (!ct.IsCancellationRequested) Transitions = transitions;
    }

    [RelayCommand]
    Task ChangeStatusAsync(Transition transition) =>
        ChangeAsync(ct => _service!.TransitionAsync(Issue.Key, transition.Id, ct), "Could not change the status");

    bool CanAddComment() => !IsBusy && !string.IsNullOrWhiteSpace(NewComment);

    [RelayCommand(CanExecute = nameof(CanAddComment))]
    Task AddCommentAsync() => ChangeAsync(async ct =>
    {
        await _service!.AddCommentAsync(Issue.Key, NewComment!.Trim(), ct);
        NewComment = null;
        await LoadCommentsAsync(ct);
    }, "Could not add the comment");

    [RelayCommand]
    Task AssignAsync(JiraUser? user) =>
        ChangeAsync(ct => _service!.AssignAsync(Issue.Key, user?.AccountId, ct), "Could not change the assignee");

    [RelayCommand]
    Task AssignToMeAsync() =>
        _service?.MyAccountId is { } me
            ? ChangeAsync(ct => _service.AssignAsync(Issue.Key, me, ct), "Could not assign it to you")
            : Task.CompletedTask;

    [RelayCommand]
    void RequestWriteAccess() => _requestWriteAccess?.Invoke();

    /// <summary>Sends one change, then re-reads the issue so every field (and the allowed moves) is what Jira now has.</summary>
    async Task ChangeAsync(Func<CancellationToken, Task> change, string failure)
    {
        if (!CanEdit || IsBusy) return;
        var ct = _life.Token;
        IsBusy = true;
        ActionError = null;
        try
        {
            await change(ct);
            var fresh = await _service!.GetIssueAsync(Issue.Key, ct);
            if (ct.IsCancellationRequested) return;
            Issue = fresh;
            _changed(fresh);
            await LoadTransitionsAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            ActionError = $"{failure}: {e.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested) IsBusy = false;
        }
    }

    /// <summary>The assignee picker opened: list who can be assigned before anything is typed.</summary>
    public void BeginAssign()
    {
        if (AssigneeQuery is null) AssigneesSearched = SearchAssigneesAsync("", TimeSpan.Zero);
        else AssigneeQuery = null;
    }

    partial void OnAssigneeQueryChanged(string? value) => AssigneesSearched = SearchAssigneesAsync(value?.Trim() ?? "", _searchDelay);

    async Task SearchAssigneesAsync(string query, TimeSpan delay)
    {
        if (!CanEdit) return;
        _assigneeSearch?.Cancel();
        var search = _assigneeSearch = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        IsSearchingAssignees = true;
        try
        {
            await Task.Delay(delay, search.Token);
            var users = await _service!.FindAssigneesAsync(Issue.Key, query, search.Token);
            if (!search.IsCancellationRequested) AssigneeOptions = users;
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested)
        {
        }
        catch (Exception e) when (!search.IsCancellationRequested)
        {
            AssigneeOptions = [];
            ActionError = "Could not search people: " + e.Message;
        }
        finally
        {
            if (_assigneeSearch == search) IsSearchingAssignees = false;
        }
    }

    // Cancel only: work still unwinding may read the token, and a cancelled source holds nothing to free.
    public void Dispose() => _life.Cancel();
}
