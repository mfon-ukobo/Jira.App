using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Jira.App.Services;

/// <summary>A Jira Cloud site the user granted access to. Id is the cloud id used in api.atlassian.com/ex/jira/{Id}.</summary>
public record JiraSite(string Id, string Name, string Url);

/// <summary>Atlassian OAuth 2.0 (3LO) authorization-code flow for a desktop app, using a loopback redirect.</summary>
public static class AtlassianOAuth
{
    // Must match the callback URL registered for the app at developer.atlassian.com exactly.
    public const string RedirectUri = "http://localhost:8765/callback";
    // offline_access returns a refresh token, so the login survives restarts.
    const string Scopes = "read:jira-work read:jira-user offline_access";

    public static readonly HttpClient Http = new();

    public static async Task<Tokens> LoginAsync(
        string clientId, string clientSecret, CancellationToken ct)
    {
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var authorizeUrl = "https://auth.atlassian.com/authorize?audience=api.atlassian.com" +
                           $"&client_id={Uri.EscapeDataString(clientId)}" +
                           $"&scope={Uri.EscapeDataString(Scopes)}" +
                           $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
                           $"&state={state}&response_type=code&prompt=consent";

        using var listener = new HttpListener();
        listener.Prefixes.Add(RedirectUri + "/");
        listener.Start();
        Process.Start(new ProcessStartInfo(authorizeUrl) { UseShellExecute = true });

        string code;
        using (ct.Register(listener.Stop))
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }

            try
            {
                code = ReadCallback(ctx.Request.QueryString, state);
                Respond(ctx, "Signed in. You can close this tab and return to Jira.App.");
            }
            catch (Exception e)
            {
                Respond(ctx, "Sign-in failed: " + e.Message);
                throw;
            }
        }

        return await RequestTokensAsync(new
        {
            grant_type = "authorization_code",
            client_id = clientId,
            client_secret = clientSecret,
            code,
            redirect_uri = RedirectUri,
        }, ct);
    }

    /// <summary>Trades a refresh token for new tokens. Atlassian rotates refresh tokens: save the returned one.</summary>
    public static Task<Tokens> RefreshAsync(string clientId, string clientSecret, string refreshToken, CancellationToken ct) =>
        RequestTokensAsync(new
        {
            grant_type = "refresh_token",
            client_id = clientId,
            client_secret = clientSecret,
            refresh_token = refreshToken,
        }, ct);

    public static Task<List<JiraSite>> GetSitesAsync(AtlassianSession session, CancellationToken ct = default) =>
        session.GetAsync<List<JiraSite>>("https://api.atlassian.com/oauth/token/accessible-resources", ct);

    /// <summary>Throws TokenRejectedException when Atlassian refuses the grant, HttpRequestException when unreachable.</summary>
    static async Task<Tokens> RequestTokensAsync(object body, CancellationToken ct)
    {
        using var response = await Http.PostAsJsonAsync("https://auth.atlassian.com/oauth/token", body, ct);
        if (!response.IsSuccessStatusCode)
            throw new TokenRejectedException(
                $"Atlassian refused the token request ({(int)response.StatusCode}): {await response.Content.ReadAsStringAsync(ct)}");
        return await response.Content.ReadFromJsonAsync<Tokens>(ct)
               ?? throw new TokenRejectedException("Empty token response.");
    }

    /// <summary>Validates the redirect query and returns the authorization code.</summary>
    public static string ReadCallback(NameValueCollection query, string expectedState)
    {
        if (query["error"] is { } error)
            throw new InvalidOperationException(query["error_description"] ?? error);
        // Rejecting a mismatched state stops another page from completing a login we did not start.
        if (query["state"] != expectedState)
            throw new InvalidOperationException("State mismatch.");
        return query["code"] is { Length: > 0 } code
            ? code
            : throw new InvalidOperationException("No authorization code in callback.");
    }

    public static async Task<T> GetAsync<T>(string url, string accessToken, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(ct))!;
    }

    static void Respond(HttpListenerContext ctx, string message)
    {
        var body = Encoding.UTF8.GetBytes(
            $"<!doctype html><meta charset=utf-8><title>Jira.App</title><p>{WebUtility.HtmlEncode(message)}</p>");
        ctx.Response.ContentType = "text/html; charset=utf-8";
        // Blocking close sends the whole page before the listener is disposed, which would abort it.
        ctx.Response.Close(body, willBlock: true);
    }

}

/// <summary>ExpiresIn is the access token's lifetime in seconds (Atlassian issues 3600).</summary>
public record Tokens(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("expires_in")] int ExpiresIn = 3600);

public class TokenRejectedException(string message) : Exception(message);
