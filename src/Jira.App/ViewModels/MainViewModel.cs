using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jira.App.Models;
using Jira.App.Services;

namespace Jira.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    AtlassianSession? _session;

    [ObservableProperty] public partial IReadOnlyList<JiraSite> Sites { get; set; } = [];
    [ObservableProperty] public partial JiraSite? SelectedSite { get; set; }
    [ObservableProperty] public partial string? UserName { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }

    /// <summary>Filters, sorts, groups and shows the issues. Keeps the user's choices when the site changes.</summary>
    public IssueBoardViewModel Board { get; } = new();

    /// <summary>Open issues assigned to the user on SelectedSite; null until loaded.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(OpenCount), nameof(InProgressCount), nameof(ToDoCount),
         nameof(OverdueCount), nameof(DueSoonCount), nameof(HasNoIssues), nameof(HasIssues))]
    public partial IReadOnlyList<Issue>? Issues { get; set; }

    public int OpenCount => Issues?.Count ?? 0;
    public int InProgressCount => Issues?.Count(i => i.Fields.Status.StatusCategory.Key == "indeterminate") ?? 0;
    public int ToDoCount => OpenCount - InProgressCount;
    public int OverdueCount => Issues?.Count(i => IssueQuery.IsOverdue(i, Today)) ?? 0;
    public int DueSoonCount => Issues?.Count(i => IssueQuery.IsDueWithinAWeek(i, Today)) ?? 0;
    public bool HasNoIssues => Issues is { Count: 0 };
    public bool HasIssues => Issues is { Count: > 0 };

    static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    partial void OnIssuesChanged(IReadOnlyList<Issue>? value) => Board.Issues = value ?? [];

    public bool IsLoggedIn => Sites.Count > 0;

    /// <summary>Signs back in with the saved refresh token, if there is one. Called once at startup, behind the splash.</summary>
    public async Task RestoreLoginAsync()
    {
        if (SavedLogin.Load() is not { } saved || ReadCredentials() is not (string clientId, string clientSecret)) return;
        Status = "Signing you back in…";
        try
        {
            var tokens = await AtlassianOAuth.RefreshAsync(clientId, clientSecret, saved.RefreshToken, CancellationToken.None);
            await SignInAsync(AtlassianSession.Create(clientId, clientSecret, tokens), saved.SiteId);
        }
        catch (TokenRejectedException)
        {
            SavedLogin.Delete();
            Status = "Your saved sign-in has expired. Sign in again to continue.";
        }
        catch (HttpRequestException e)
        {
            // Keep the saved login: being offline is not a reason to sign the user out.
            Status = "Could not reach Atlassian: " + e.Message;
        }
        catch (Exception e)
        {
            Status = "Could not restore your sign-in: " + e.Message;
        }
    }

    /// <summary>Opens the browser for Atlassian sign-in. LoginCancelCommand stops waiting; it also gives up after 5 minutes.</summary>
    [RelayCommand(IncludeCancelCommand = true)]
    async Task LoginAsync(CancellationToken cancel)
    {
        if (ReadCredentials() is not (string clientId, string clientSecret)) return;
        Status = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var tokens = await AtlassianOAuth.LoginAsync(clientId, clientSecret, timeout.Token);
            await SignInAsync(AtlassianSession.Create(clientId, clientSecret, tokens), null);
        }
        catch (OperationCanceledException)
        {
            Status = cancel.IsCancellationRequested ? null : "Sign-in timed out after 5 minutes. Try again when you're ready.";
        }
        catch (Exception e)
        {
            Status = "Sign-in failed: " + e.Message;
        }
    }

    [RelayCommand]
    void Logout() => SignOut(null);

    /// <summary>Forgets the session and the saved login, and returns to the login page showing <paramref name="reason"/>.</summary>
    void SignOut(string? reason)
    {
        SavedLogin.Delete();
        _session = null;
        Sites = [];
        OnPropertyChanged(nameof(IsLoggedIn));
        SelectedSite = null;
        Issues = null;
        Status = reason;
    }

    async Task SignInAsync(AtlassianSession session, string? siteId)
    {
        _session = session;
        // Save before anything else can fail: the refresh token we were given is now the only valid one.
        Persist(siteId);
        // Every renewal rotates the refresh token; save each one so the next launch can still sign in.
        session.Renewed += _ => { if (_session == session) Persist(SelectedSite?.Id ?? siteId); };

        var sites = await AtlassianOAuth.GetSitesAsync(session);
        if (sites.Count == 0)
        {
            Status = "This account has no Jira sites that granted access to the app.";
            return;
        }
        Status = null;
        Sites = sites;
        OnPropertyChanged(nameof(IsLoggedIn));
        SelectedSite = sites.FirstOrDefault(s => s.Id == siteId) ?? sites[0];
    }

    void Persist(string? siteId)
    {
        if (_session?.RefreshToken is { } refreshToken) new SavedLogin(refreshToken, siteId).Save();
    }

    (string ClientId, string ClientSecret)? ReadCredentials()
    {
        var clientId = Environment.GetEnvironmentVariable("JIRA_OAUTH_CLIENT_ID");
        var clientSecret = Environment.GetEnvironmentVariable("JIRA_OAUTH_CLIENT_SECRET");
        if (!string.IsNullOrEmpty(clientId) && !string.IsNullOrEmpty(clientSecret)) return (clientId, clientSecret);
        Status = "Set JIRA_OAUTH_CLIENT_ID and JIRA_OAUTH_CLIENT_SECRET (see Properties/launchSettings.json), then restart the app.";
        return null;
    }

    async partial void OnSelectedSiteChanged(JiraSite? value)
    {
        UserName = null;
        Issues = null;
        if (value is null || _session is null) return;
        Persist(value.Id);
        await LoadAsync(value, _session);
    }

    [RelayCommand]
    Task RefreshAsync() =>
        SelectedSite is { } site && _session is { } session ? LoadAsync(site, session) : Task.CompletedTask;

    async Task LoadAsync(JiraSite site, AtlassianSession session)
    {
        Status = $"Loading your issues on {site.Name}…";
        try
        {
            var me = session.GetAsync<Myself>($"https://api.atlassian.com/ex/jira/{site.Id}/rest/api/3/myself");
            var issues = JiraSearch.SearchAsync(site, JiraSearch.AssignedToMe, session);
            await Task.WhenAll(me, issues);
            if (SelectedSite != site) return; // The user picked another site while this one loaded.
            UserName = me.Result.DisplayName;
            Board.SiteUrl = site.Url;
            Issues = issues.Result;
            Status = null;
        }
        catch (TokenRejectedException)
        {
            // The refresh token itself was refused (revoked, or unused for 90 days): only a new sign-in helps.
            if (_session == session) SignOut("Your Atlassian sign-in has expired. Sign in again to pick up where you left off.");
        }
        catch (Exception e)
        {
            if (SelectedSite == site) Status = $"Could not reach {site.Name}: {e.Message}";
        }
    }

    record Myself(string DisplayName);
}
