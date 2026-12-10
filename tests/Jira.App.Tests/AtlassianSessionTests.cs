using System.Net;
using Jira.App.Services;

namespace Jira.App.Tests;

public class AtlassianSessionTests
{
    DateTimeOffset _now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    readonly List<string> _refreshedWith = [];
    int _issued;

    AtlassianSession NewSession(Func<string, Task<Tokens>>? refresh = null) =>
        new(new Tokens("access-0", "refresh-0", 3600),
            (refreshToken, _) =>
            {
                _refreshedWith.Add(refreshToken);
                return refresh?.Invoke(refreshToken) ?? Task.FromResult(Issue());
            },
            () => _now);

    Tokens Issue() { _issued++; return new Tokens($"access-{_issued}", $"refresh-{_issued}", 3600); }

    static Task<string> Echo(string accessToken, CancellationToken _) => Task.FromResult(accessToken);

    static HttpRequestException Unauthorized() => new("401", null, HttpStatusCode.Unauthorized);

    [Fact]
    public async Task A_fresh_token_is_used_without_renewing()
    {
        var session = NewSession();
        _now += TimeSpan.FromMinutes(50);

        Assert.Equal("access-0", await session.SendAsync(Echo));
        Assert.Empty(_refreshedWith);
    }

    [Fact]
    public async Task A_token_near_expiry_is_renewed_first_and_the_rotated_refresh_token_is_announced()
    {
        var session = NewSession();
        Tokens? announced = null;
        session.Renewed += t => announced = t;
        _now += TimeSpan.FromMinutes(56);

        Assert.Equal("access-1", await session.SendAsync(Echo));
        Assert.Equal(["refresh-0"], _refreshedWith);
        Assert.Equal("refresh-1", announced?.RefreshToken);
        Assert.Equal("refresh-1", session.RefreshToken);
    }

    [Fact]
    public async Task The_next_renewal_uses_the_rotated_refresh_token()
    {
        var session = NewSession();
        _now += TimeSpan.FromMinutes(56);
        await session.SendAsync(Echo);
        _now += TimeSpan.FromMinutes(56);

        Assert.Equal("access-2", await session.SendAsync(Echo));
        Assert.Equal(["refresh-0", "refresh-1"], _refreshedWith);
    }

    [Fact]
    public async Task An_unauthorized_response_renews_once_and_retries()
    {
        var session = NewSession();
        var seen = new List<string>();

        var result = await session.SendAsync((token, _) =>
        {
            seen.Add(token);
            return token == "access-0" ? throw Unauthorized() : Task.FromResult("ok");
        });

        Assert.Equal("ok", result);
        Assert.Equal(["access-0", "access-1"], seen);
    }

    [Fact]
    public async Task A_second_unauthorized_response_is_not_retried_again()
    {
        var session = NewSession();
        var calls = 0;

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            session.SendAsync<string>((_, _) => { calls++; throw Unauthorized(); }));

        Assert.Equal(2, calls);
        Assert.Single(_refreshedWith);
    }

    [Fact]
    public async Task Other_failures_are_not_treated_as_an_expired_token()
    {
        var session = NewSession();

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            session.SendAsync<string>((_, _) => throw new HttpRequestException("down", null, HttpStatusCode.ServiceUnavailable)));

        Assert.Empty(_refreshedWith);
    }

    [Fact]
    public async Task Concurrent_requests_share_one_renewal()
    {
        var gate = new TaskCompletionSource<Tokens>();
        var session = NewSession(_ => gate.Task);
        _now += TimeSpan.FromMinutes(56);

        var first = session.SendAsync(Echo);
        var second = session.SendAsync(Echo);
        gate.SetResult(Issue());

        Assert.Equal(["access-1", "access-1"], await Task.WhenAll(first, second));
        Assert.Single(_refreshedWith);
    }

    [Fact]
    public async Task A_refused_renewal_surfaces_as_token_rejected_and_a_later_call_can_try_again()
    {
        var refuse = true;
        var session = NewSession(_ => refuse ? throw new TokenRejectedException("revoked") : Task.FromResult(Issue()));
        _now += TimeSpan.FromMinutes(56);

        await Assert.ThrowsAsync<TokenRejectedException>(() => session.SendAsync(Echo));
        refuse = false;
        Assert.Equal("access-1", await session.SendAsync(Echo));
    }

    [Fact]
    public async Task A_renewal_without_a_new_refresh_token_keeps_the_old_one()
    {
        var session = NewSession(_ => Task.FromResult(new Tokens("access-x", null, 3600)));
        _now += TimeSpan.FromMinutes(56);

        await session.SendAsync(Echo);

        Assert.Equal("refresh-0", session.RefreshToken);
    }
}
