using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Jira.App.Services;

/// <summary>A comment on an issue. Body is Atlassian Document Format (see Adf).</summary>
public record Comment(
    string Id,
    JiraUser? Author,
    JsonElement Body,
    [property: JsonConverter(typeof(JiraTimestampConverter))] DateTimeOffset Created);

/// <summary>A move the workflow allows from the issue's current status, e.g. "Start progress" to In Progress.</summary>
public record Transition(string Id, string Name, IssueStatus To);

/// <summary>What the details panel reads and changes on one issue. Tests swap in a fake.</summary>
public interface IIssueService
{
    /// <summary>False when the sign-in did not grant write access: reads still work, changes would be refused.</summary>
    bool CanWrite { get; }
    /// <summary>The signed-in user, for "Assign to me"; null until known.</summary>
    string? MyAccountId { get; }

    Task<Issue> GetIssueAsync(string key, CancellationToken ct);
    Task<JsonElement?> GetDescriptionAsync(string key, CancellationToken ct);
    Task<IReadOnlyList<Comment>> GetCommentsAsync(string key, CancellationToken ct);
    Task<IReadOnlyList<Transition>> GetTransitionsAsync(string key, CancellationToken ct);
    Task TransitionAsync(string key, string transitionId, CancellationToken ct);
    Task AddCommentAsync(string key, string text, CancellationToken ct);
    Task<IReadOnlyList<JiraUser>> FindAssigneesAsync(string key, string query, CancellationToken ct);
    /// <summary>Null account id unassigns the issue.</summary>
    Task AssignAsync(string key, string? accountId, CancellationToken ct);
}

/// <summary>IIssueService over Jira Cloud's REST API v3 on one site.</summary>
public sealed class JiraIssues(JiraSite site, AtlassianSession session, Func<string?> myAccountId) : IIssueService
{
    string Api => $"https://api.atlassian.com/ex/jira/{site.Id}/rest/api/3";
    static string Key(string key) => Uri.EscapeDataString(key);

    public bool CanWrite => session.HasScope(AtlassianOAuth.WriteScope);
    public string? MyAccountId => myAccountId();

    public Task<Issue> GetIssueAsync(string key, CancellationToken ct) =>
        session.GetAsync<Issue>($"{Api}/issue/{Key(key)}?fields={JiraSearch.Fields}", ct);

    public async Task<JsonElement?> GetDescriptionAsync(string key, CancellationToken ct) =>
        (await session.GetAsync<DescriptionOnly>($"{Api}/issue/{Key(key)}?fields=description", ct)).Fields.Description;

    public async Task<IReadOnlyList<Comment>> GetCommentsAsync(string key, CancellationToken ct) =>
        (await session.GetAsync<CommentPage>($"{Api}/issue/{Key(key)}/comment?orderBy=created&maxResults=100", ct)).Comments;

    public async Task<IReadOnlyList<Transition>> GetTransitionsAsync(string key, CancellationToken ct) =>
        (await session.GetAsync<TransitionList>($"{Api}/issue/{Key(key)}/transitions", ct)).Transitions;

    public Task TransitionAsync(string key, string transitionId, CancellationToken ct) =>
        session.SendJsonAsync<JsonElement>(HttpMethod.Post, $"{Api}/issue/{Key(key)}/transitions",
            new { transition = new { id = transitionId } }, ct);

    public Task AddCommentAsync(string key, string text, CancellationToken ct) =>
        session.SendJsonAsync<JsonElement>(HttpMethod.Post, $"{Api}/issue/{Key(key)}/comment", new { body = Adf.FromText(text) }, ct);

    public async Task<IReadOnlyList<JiraUser>> FindAssigneesAsync(string key, string query, CancellationToken ct) =>
        await session.GetAsync<List<JiraUser>>(
            $"{Api}/user/assignable/search?issueKey={Key(key)}&query={Uri.EscapeDataString(query)}&maxResults=20", ct);

    public Task AssignAsync(string key, string? accountId, CancellationToken ct) =>
        session.SendJsonAsync<JsonElement>(HttpMethod.Put, $"{Api}/issue/{Key(key)}/assignee", new { accountId }, ct);

    record DescriptionOnly(DescriptionFields Fields);
    record DescriptionFields(JsonElement? Description);
    record CommentPage(List<Comment> Comments);
    record TransitionList(List<Transition> Transitions);
}
