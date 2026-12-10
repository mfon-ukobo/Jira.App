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
    string? _accessToken;
    string? _refreshToken;

    [ObservableProperty] public partial IReadOnlyList<JiraSite> Sites { get; set; } = [];
    [ObservableProperty] public partial JiraSite? SelectedSite { get; set; }
    [ObservableProperty] public partial string? UserName { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }

    public bool IsLoggedIn => Sites.Count > 0;

    /// <summary>Signs back in with the saved refresh token, if there is one. Called once at startup.</summary>
    public async Task RestoreLoginAsync()
    {
        if (SavedLogin.Load() is not { } saved || ReadCredentials() is not (string clientId, string clientSecret)) return;
        Status = "Signing you back in…";
        try
        {
            var tokens = await AtlassianOAuth.RefreshAsync(clientId, clientSecret, saved.RefreshToken, CancellationToken.None);
            await SignInAsync(tokens, saved.SiteId);
        }
        catch (TokenRejectedException)
        {
            SavedLogin.Delete();
            Status = "Your saved login has expired. Log in again.";
        }
        catch (HttpRequestException e)
        {
            // Keep the saved login: being offline is not a reason to sign the user out.
            Status = "Could not reach Atlassian: " + e.Message;
        }
        catch (Exception e)
        {
            Status = "Could not restore your login: " + e.Message;
        }
    }

    [RelayCommand]
    async Task LoginAsync()
    {
        if (ReadCredentials() is not (string clientId, string clientSecret)) return;
        Status = "Waiting for you to approve access in the browser…";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await SignInAsync(await AtlassianOAuth.LoginAsync(clientId, clientSecret, timeout.Token), null);
        }
        catch (OperationCanceledException)
        {
            Status = "Sign-in timed out.";
        }
        catch (Exception e)
        {
            Status = "Sign-in failed: " + e.Message;
        }
    }

    [RelayCommand]
    void Logout()
    {
        SavedLogin.Delete();
        _accessToken = _refreshToken = null;
        Sites = [];
        OnPropertyChanged(nameof(IsLoggedIn));
        SelectedSite = null;
        Status = null;
    }

    async Task SignInAsync(Tokens tokens, string? siteId)
    {
        _accessToken = tokens.AccessToken;
        _refreshToken = tokens.RefreshToken;
        // Save before anything else can fail: the refresh token we were given is now the only valid one.
        Persist(siteId);

        var sites = await AtlassianOAuth.GetSitesAsync(_accessToken);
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
        if (_refreshToken is not null) new SavedLogin(_refreshToken, siteId).Save();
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
        if (value is null || _accessToken is null) return;
        Persist(value.Id);
        try
        {
            var me = await AtlassianOAuth.GetAsync<Myself>(
                $"https://api.atlassian.com/ex/jira/{value.Id}/rest/api/3/myself", _accessToken);
            if (SelectedSite == value) UserName = me.DisplayName;
        }
        catch (Exception e)
        {
            Status = $"Could not reach {value.Name}: {e.Message}";
        }
    }

    record Myself(string DisplayName);
}
