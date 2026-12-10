using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Jira.App.Services;

/// <summary>An issue as /rest/api/3/search/jql returns it, limited to the fields JiraSearch.Fields asks for.</summary>
public record Issue(string Key, IssueFields Fields);

public record IssueFields(
    string Summary,
    IssueStatus Status,
    Named IssueType,
    Named? Priority,
    Named Project,
    JiraUser? Assignee,
    IssueParent? Parent,
    List<string>? Labels,
    DateOnly? DueDate,
    [property: JsonConverter(typeof(JiraTimestampConverter))] DateTimeOffset Created,
    [property: JsonConverter(typeof(JiraTimestampConverter))] DateTimeOffset Updated);

/// <summary>StatusCategory.Key is "new", "indeterminate" or "done".</summary>
public record IssueStatus(string Name, Named StatusCategory);
public record Named(string Name, string? Key = null);
public record JiraUser(string DisplayName, string? AccountId);
public record IssueParent(string Key, ParentFields Fields);
public record ParentFields(string Summary);
public record SearchPage(List<Issue> Issues, string? NextPageToken);

public static partial class JiraSearch
{
    /// <summary>Open issues assigned to the signed-in user. Ordering is done client-side by IssueQuery.</summary>
    public const string AssignedToMe = "assignee = currentUser() AND statusCategory != Done";
    public const string Fields = "summary,status,issuetype,priority,project,assignee,parent,labels,duedate,created,updated";

    /// <summary>Every issue matching the JQL on the site, following all pages; or only the first <paramref name="limit"/>.</summary>
    public static async Task<List<Issue>> SearchAsync(JiraSite site, string jql, AtlassianSession session,
        CancellationToken ct = default, int? limit = null)
    {
        var issues = new List<Issue>();
        string? pageToken = null;
        do
        {
            var url = $"https://api.atlassian.com/ex/jira/{site.Id}/rest/api/3/search/jql" +
                      $"?jql={Uri.EscapeDataString(jql)}&fields={Fields}&maxResults={Math.Min(limit ?? 100, 100)}" +
                      (pageToken is null ? "" : "&nextPageToken=" + Uri.EscapeDataString(pageToken));
            var page = await session.GetAsync<SearchPage>(url, ct); // Per page, so a long search survives a renewal.
            issues.AddRange(page.Issues);
            pageToken = page.NextPageToken;
        } while (pageToken is not null && (limit is null || issues.Count < limit));
        return limit is null ? issues : issues.Take(limit.Value).ToList();
    }

    /// <summary>
    /// Finds issues on the site for a search box: the issue whose key was typed (e.g. "fet-77"), then up to
    /// <paramref name="limit"/> full-text matches, most recently updated first.
    /// </summary>
    public static async Task<IReadOnlyList<Issue>> FindAsync(JiraSite site, string text, AtlassianSession session,
        CancellationToken ct = default, int limit = 20)
    {
        var (jql, key) = TextSearch(text);
        var byKey = key is null ? Task.FromResult<Issue?>(null) : GetIssueOrNullAsync(site, key, session, ct);
        var byText = jql is null ? Task.FromResult(new List<Issue>()) : SearchAsync(site, jql, session, ct, limit);
        await Task.WhenAll(byKey, byText);
        var found = new List<Issue>();
        if (byKey.Result is { } exact) found.Add(exact);
        found.AddRange(byText.Result.Where(i => i.Key != key));
        return found;
    }

    /// <summary>
    /// Turns typed text into a JQL full-text search (prefix match on the last word) and, when the text looks like
    /// an issue key, that key. Lucene's reserved characters and operator words are dropped or lower-cased, so
    /// nothing typed can break the query or change its meaning.
    /// </summary>
    public static (string? Jql, string? Key) TextSearch(string text)
    {
        var trimmed = text.Trim();
        var key = IssueKey().IsMatch(trimmed) ? trimmed.ToUpperInvariant() : null;
        var words = LuceneReserved().Replace(trimmed.ToLowerInvariant(), " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var jql = words.Length == 0 ? null : $"text ~ \"{string.Join(' ', words)}*\" ORDER BY updated DESC";
        return (jql, key);
    }

    static async Task<Issue?> GetIssueOrNullAsync(JiraSite site, string key, AtlassianSession session, CancellationToken ct)
    {
        try
        {
            return await session.GetAsync<Issue>(
                $"https://api.atlassian.com/ex/jira/{site.Id}/rest/api/3/issue/{Uri.EscapeDataString(key)}?fields={Fields}", ct);
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            return null; // Looks like a key but no such issue (or no access to it): the text matches still show.
        }
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*-\d+$")]
    private static partial Regex IssueKey();

    [GeneratedRegex(@"[+\-&|!(){}\[\]^~*?\\:/""'`]")]
    private static partial Regex LuceneReserved();
}

/// <summary>Jira writes "2024-01-15T10:30:00.000+0000"; System.Text.Json only reads offsets with a colon.</summary>
public class JiraTimestampConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        DateTimeOffset.ParseExact(reader.GetString()!, "yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
}
