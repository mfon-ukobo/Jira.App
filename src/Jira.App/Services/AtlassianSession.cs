using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jira.App.Services;

/// <summary>
/// A signed-in Atlassian session that keeps its access token valid. Access tokens last about an hour: the session
/// renews shortly before expiry, and renews once more if a request is still rejected as unauthorized.
/// Atlassian rotates refresh tokens on every renewal, so each new one is announced through Renewed for saving.
/// Not thread-safe: use it from one thread (the UI thread), as the app does.
/// </summary>
public sealed class AtlassianSession
{
    /// <summary>Renew this long before expiry, so a request never leaves with a token about to lapse.</summary>
    public static readonly TimeSpan RenewEarly = TimeSpan.FromMinutes(5);

    readonly Func<string, CancellationToken, Task<Tokens>> _refresh;
    readonly Func<DateTimeOffset> _now;
    Tokens _tokens;
    DateTimeOffset _expiresAt;
    Task? _renewing;

    /// <param name="tokens">Tokens from sign-in or from a saved refresh token.</param>
    /// <param name="refresh">Trades a refresh token for new tokens; throws TokenRejectedException when refused.</param>
    /// <param name="now">The clock; tests pass a fake one.</param>
    public AtlassianSession(Tokens tokens, Func<string, CancellationToken, Task<Tokens>> refresh, Func<DateTimeOffset>? now = null)
    {
        _refresh = refresh;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _tokens = tokens;
        _expiresAt = _now() + TimeSpan.FromSeconds(tokens.ExpiresIn);
    }

    public static AtlassianSession Create(string clientId, string clientSecret, Tokens tokens) =>
        new(tokens, (refreshToken, ct) => AtlassianOAuth.RefreshAsync(clientId, clientSecret, refreshToken, ct));

    /// <summary>Raised after each renewal with the new tokens. Save the refresh token: the old one no longer works.</summary>
    public event Action<Tokens>? Renewed;

    public string? RefreshToken => _tokens.RefreshToken;

    /// <summary>Whether the user granted <paramref name="scope"/>. Sign-ins from before a scope was added lack it.</summary>
    public bool HasScope(string scope) => _tokens.Scope?.Split(' ').Contains(scope) == true;

    public Task<T> GetAsync<T>(string url, CancellationToken ct = default) =>
        SendAsync((accessToken, c) => AtlassianOAuth.GetAsync<T>(url, accessToken, c), ct);

    public Task<T?> SendJsonAsync<T>(HttpMethod method, string url, object? body, CancellationToken ct = default) =>
        SendAsync((accessToken, c) => AtlassianOAuth.SendAsync<T>(method, url, body, accessToken, c), ct);

    /// <summary>
    /// Runs a request with a valid access token. Throws TokenRejectedException when Atlassian refuses to renew
    /// (the user must sign in again), HttpRequestException for other failures.
    /// </summary>
    public async Task<T> SendAsync<T>(Func<string, CancellationToken, Task<T>> request, CancellationToken ct = default)
    {
        if (_now() >= _expiresAt - RenewEarly) await RenewAsync(_tokens);
        var used = _tokens;
        try
        {
            return await request(used.AccessToken, ct);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Revoked early, or the clock is off: renew once and retry. A second refusal is a real failure.
            await RenewAsync(used);
            return await request(_tokens.AccessToken, ct);
        }
    }

    /// <summary>Renews unless another caller already replaced <paramref name="stale"/>. Concurrent callers share one renewal,
    /// because a second renewal would present a refresh token the first one already used up.</summary>
    Task RenewAsync(Tokens stale)
    {
        if (!ReferenceEquals(_tokens, stale)) return Task.CompletedTask;
        if (_renewing is { IsCompleted: false }) return _renewing;
        return _renewing = Renew();

        async Task Renew()
        {
            if (stale.RefreshToken is null) throw new TokenRejectedException("No refresh token to renew with.");
            // Not cancellable: abandoning a renewal halfway could leave the rotated refresh token unsaved.
            var fresh = await _refresh(stale.RefreshToken, CancellationToken.None);
            _tokens = fresh with { RefreshToken = fresh.RefreshToken ?? stale.RefreshToken, Scope = fresh.Scope ?? stale.Scope };
            _expiresAt = _now() + TimeSpan.FromSeconds(fresh.ExpiresIn);
            Renewed?.Invoke(_tokens);
        }
    }
}
