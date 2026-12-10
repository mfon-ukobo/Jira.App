using System.Text.Json;
using Jira.App.Services;

namespace Jira.App.Tests;

public class JiraSearchTests
{
    // Trimmed from a real /rest/api/3/search/jql response. GetAsync reads JSON with the Web defaults.
    const string Page = """
        {
          "issues": [
            { "id": "10001", "key": "APP-12", "fields": {
                "summary": "Fix login", "issuetype": { "name": "Bug" }, "priority": { "name": "High" },
                "project": { "key": "APP", "name": "App" },
                "status": { "name": "In Review", "statusCategory": { "key": "indeterminate", "name": "In Progress" } },
                "assignee": { "accountId": "5b10", "displayName": "Ada Lovelace", "active": true },
                "parent": { "id": "10000", "key": "APP-1", "fields": { "summary": "Auth epic" } },
                "labels": [ "backend", "auth" ],
                "duedate": "2026-12-24",
                "created": "2026-11-01T09:15:00.000+0000",
                "updated": "2026-12-09T17:45:30.123+0100" } },
            { "id": "10002", "key": "OPS-3", "fields": {
                "summary": "Rotate keys", "issuetype": { "name": "Task" }, "priority": null,
                "project": { "key": "OPS", "name": "Ops" },
                "status": { "name": "To Do", "statusCategory": { "key": "new", "name": "To Do" } },
                "assignee": null, "labels": [], "duedate": null,
                "created": "2026-12-01T00:00:00.000-0500", "updated": "2026-12-01T00:00:00.000-0500" } }
          ],
          "nextPageToken": "abc",
          "isLast": false
        }
        """;

    [Fact]
    public void Search_page_parses_every_field_the_board_shows()
    {
        var page = JsonSerializer.Deserialize<SearchPage>(Page, JsonSerializerOptions.Web)!;

        Assert.Equal("abc", page.NextPageToken);
        Assert.Equal(["APP-12", "OPS-3"], page.Issues.Select(i => i.Key));
        var bug = page.Issues[0].Fields;
        Assert.Equal(("Fix login", "Bug", "High", "In Review", "indeterminate", "App"),
            (bug.Summary, bug.IssueType.Name, bug.Priority?.Name, bug.Status.Name, bug.Status.StatusCategory.Key, bug.Project.Name));
        Assert.Equal("Ada Lovelace", bug.Assignee?.DisplayName);
        Assert.Equal(("APP-1", "Auth epic"), (bug.Parent?.Key, bug.Parent?.Fields.Summary));
        Assert.Equal(["backend", "auth"], bug.Labels!);
        Assert.Equal(new DateOnly(2026, 12, 24), bug.DueDate);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 9, 15, 0, TimeSpan.Zero), bug.Created);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 17, 45, 30, 123, TimeSpan.FromHours(1)), bug.Updated);
    }

    [Fact]
    public void Missing_optional_fields_parse_as_null()
    {
        var task = JsonSerializer.Deserialize<SearchPage>(Page, JsonSerializerOptions.Web)!.Issues[1].Fields;

        Assert.Null(task.Priority);
        Assert.Null(task.Assignee);
        Assert.Null(task.Parent);
        Assert.Null(task.DueDate);
        Assert.Equal(TimeSpan.FromHours(-5), task.Created.Offset);
    }
}
