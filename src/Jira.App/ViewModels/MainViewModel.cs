using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Jira.App.Services;

namespace Jira.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    AtlassianSession? _session;

    [ObservableProperty] public partial IReadOnlyList<JiraSite> Sites { get; set; } = [];
    [ObservableProperty] public partial JiraSite? SelectedSite { get; set; }
    [ObservableProperty] public partial string? UserName { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }

    public MainViewModel()
    {
        Pages =
        [
            new IssuePageViewModel("Assigned to me", JiraSearch.AssignedToMe, "open issue",
                "Nothing open is assigned to you on this site."),
            new IssuePageViewModel("Recently viewed", "issuekey in issueHistory() ORDER BY lastViewed DESC", "issue",
                "Issues you open in Jira show up here.", limit: 50, sort: Models.IssueSort.JiraOrder),
            new IssuePageViewModel("Reported by me", "reporter = currentUser() ORDER BY created DESC", "issue",
                "You haven't reported any issues on this site.", limit: 200, sort: Models.IssueSort.Created, descending: true),
        ];
        SelectedPage = Pages[0];
        Search = new IssueSearchViewModel(SearchSiteAsync, issue => Pages[0].Board.OpenIssueCommand.Execute(issue));
    }

    /// <summary>The sidebar: each page is a query with its own board, filters and view.</summary>
    public IReadOnlyList<IssuePageViewModel> Pages { get; }
    [ObservableProperty] public partial IssuePageViewModel SelectedPage { get; set; }

    /// <summary>The title-bar search: every issue on the selected site, not just the ones on a page.</summary>
    public IssueSearchViewModel Search { get; }

    async Task<IReadOnlyList<Issue>> SearchSiteAsync(string text, CancellationToken ct) =>
        SelectedSite is { } site && _session is { } session
            ? await JiraSearch.FindAsync(site, text, session, ct)
            : [];

    string? _myAccountId;

    /// <summary>Re-reads every page's LoadedAt so "Updated 5m ago" keeps up with the clock. Called by the window's timer.</summary>
    public void Tick()
    {
        foreach (var page in Pages) page.Tick();
    }

    async partial void OnSelectedPageChanged(IssuePageViewModel value)
    {
        // The sidebar list can briefly report no selection while it rebuilds.
        if (value is { IsLoaded: false, IsLoading: false } && SelectedSite is { } site && _session is { } session)
            await LoadPageAsync(value, site, session);
    }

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
        _myAccountId = null;
        var issues = value is not null && _session is not null ? new JiraIssues(value, _session, () => _myAccountId) : null;
        foreach (var page in Pages)
        {
            page.Reset();
            page.Board.SiteUrl = value?.Url; // Before loading, so issues never open on the previous site.
            page.Board.DetailsFactory = issues is null ? null : issue => new IssueDetailsViewModel(issue, issues,
                changed: fresh => { foreach (var p in Pages) p.Board.Replace(fresh); },
                requestWriteAccess: () => SignOut("Sign in again and allow Jira.App to make changes, so you can change status, comment and reassign."));
        }
        Search.Reset();
        Search.Placeholder = value is null ? "Search issues" : $"Search {value.Name}";
        if (value is null || _session is null) return;
        Persist(value.Id);
        await Task.WhenAll(LoadMyselfAsync(value, _session), LoadPageAsync(SelectedPage, value, _session));
    }

    [RelayCommand]
    Task RefreshAsync() =>
        SelectedSite is { } site && _session is { } session ? LoadPageAsync(SelectedPage, site, session) : Task.CompletedTask;

    async Task LoadMyselfAsync(JiraSite site, AtlassianSession session)
    {
        try
        {
            var me = await session.GetAsync<Myself>($"https://api.atlassian.com/ex/jira/{site.Id}/rest/api/3/myself");
            if (SelectedSite != site) return;
            UserName = me.DisplayName;
            _myAccountId = me.AccountId;
        }
        catch (Exception) when (SelectedSite != site)
        {
        }
        catch (HttpRequestException)
        {
            // The page load reports the failure; the name is only decoration.
        }
    }

    async Task LoadPageAsync(IssuePageViewModel page, JiraSite site, AtlassianSession session)
    {
        page.IsLoading = true;
        Status = $"Loading {page.Title.ToLowerInvariant()} on {site.Name}…";
        try
        {
            var issues = await JiraSearch.SearchAsync(site, page.Jql, session, limit: page.Limit);
            if (SelectedSite != site) return; // The user picked another site while this one loaded.
            page.Board.Issues = issues;
            page.LoadedAt = DateTimeOffset.Now;
            if (SelectedPage == page) Status = null;
        }
        catch (TokenRejectedException)
        {
            // The refresh token itself was refused (revoked, or unused for 90 days): only a new sign-in helps.
            if (_session == session) SignOut("Your Atlassian sign-in has expired. Sign in again to pick up where you left off.");
        }
        catch (Exception e)
        {
            if (SelectedSite == site && SelectedPage == page) Status = $"Could not reach {site.Name}: {e.Message}";
        }
        finally
        {
            page.IsLoading = false;
        }
    }

    record Myself(string DisplayName, string? AccountId);
}
