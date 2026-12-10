using System;
using System.Collections.Generic;
using System.Globalization;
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

public static class JiraSearch
{
    /// <summary>Open issues assigned to the signed-in user. Ordering is done client-side by IssueQuery.</summary>
    public const string AssignedToMe = "assignee = currentUser() AND statusCategory != Done";
    const string Fields = "summary,status,issuetype,priority,project,assignee,parent,labels,duedate,created,updated";

    /// <summary>Every issue matching the JQL on the site, following all pages.</summary>
    public static async Task<List<Issue>> SearchAsync(JiraSite site, string jql, AtlassianSession session, CancellationToken ct = default)
    {
        var issues = new List<Issue>();
        string? pageToken = null;
        do
        {
            var url = $"https://api.atlassian.com/ex/jira/{site.Id}/rest/api/3/search/jql" +
                      $"?jql={Uri.EscapeDataString(jql)}&fields={Fields}&maxResults=100" +
                      (pageToken is null ? "" : "&nextPageToken=" + Uri.EscapeDataString(pageToken));
            var page = await session.GetAsync<SearchPage>(url, ct); // Per page, so a long search survives a renewal.
            issues.AddRange(page.Issues);
            pageToken = page.NextPageToken;
        } while (pageToken is not null);
        return issues;
    }
}

/// <summary>Jira writes "2024-01-15T10:30:00.000+0000"; System.Text.Json only reads offsets with a colon.</summary>
public class JiraTimestampConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        DateTimeOffset.ParseExact(reader.GetString()!, "yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
}
