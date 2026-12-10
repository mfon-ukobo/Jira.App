using Jira.App.Models;
using Jira.App.Services;
using Jira.App.ViewModels;

namespace Jira.App.Tests;

public class IssueQueryTests
{
    static readonly DateOnly Today = new(2026, 12, 10);

    static Issue Make(string key, string status = "To Do", string category = "new", string? priority = "Medium",
        DateOnly? due = null, string? assignee = "Ada", string project = "App", string type = "Task",
        int updatedDaysAgo = 0, string summary = "Do a thing", params string[] labels) =>
        new(key, new IssueFields(summary, new IssueStatus(status, new Named(category, category)), new Named(type),
            priority is null ? null : new Named(priority), new Named(project),
            assignee is null ? null : new JiraUser(assignee, null), null, [.. labels], due,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(Today.ToDateTime(TimeOnly.MinValue)).AddDays(-updatedDaysAgo)));

    static string[] Keys(IEnumerable<Issue> issues) => issues.Select(i => i.Key).ToArray();

    [Fact]
    public void Priority_sort_puts_most_urgent_first_and_unprioritised_last()
    {
        Issue[] issues = [Make("A-1", priority: "Low"), Make("A-2", priority: null), Make("A-3", priority: "Highest"), Make("A-4", priority: "Medium")];

        Assert.Equal(["A-3", "A-4", "A-1", "A-2"], Keys(IssueQuery.Sort(issues, IssueSort.Priority, descending: false)));
        Assert.Equal(["A-1", "A-4", "A-3", "A-2"], Keys(IssueQuery.Sort(issues, IssueSort.Priority, descending: true)));
    }

    [Fact]
    public void Due_date_sort_keeps_issues_without_a_due_date_last_in_both_directions()
    {
        Issue[] issues = [Make("A-1"), Make("A-2", due: Today.AddDays(5)), Make("A-3", due: Today.AddDays(-1))];

        Assert.Equal(["A-3", "A-2", "A-1"], Keys(IssueQuery.Sort(issues, IssueSort.DueDate, descending: false)));
        Assert.Equal(["A-2", "A-3", "A-1"], Keys(IssueQuery.Sort(issues, IssueSort.DueDate, descending: true)));
    }

    [Fact]
    public void Key_sort_is_numeric_within_a_project()
    {
        Issue[] issues = [Make("APP-100"), Make("APP-12"), Make("API-7"), Make("APP-9")];

        Assert.Equal(["API-7", "APP-9", "APP-12", "APP-100"], Keys(IssueQuery.Sort(issues, IssueSort.Key, descending: false)));
    }

    [Fact]
    public void Updated_sort_defaults_to_newest_first()
    {
        Issue[] issues = [Make("A-1", updatedDaysAgo: 3), Make("A-2", updatedDaysAgo: 0), Make("A-3", updatedDaysAgo: 10)];

        Assert.True(IssueQuery.DefaultDescending(IssueSort.Updated));
        Assert.Equal(["A-2", "A-1", "A-3"], Keys(IssueQuery.Sort(issues, IssueSort.Updated, IssueQuery.DefaultDescending(IssueSort.Updated))));
    }

    [Fact]
    public void Status_groups_follow_workflow_order_and_keep_the_sort_inside_each_group()
    {
        var sorted = IssueQuery.Sort([
            Make("A-1", "In Review", "indeterminate"), Make("A-2", "Backlog", "new"),
            Make("A-3", "Done", "done"), Make("A-4", "Backlog", "new"), Make("A-5", "Blocked", "indeterminate"),
        ], IssueSort.Key, descending: true);

        var groups = IssueQuery.Group(sorted, IssueGrouping.Status, Today);

        Assert.Equal(["Backlog", "Blocked", "In Review", "Done"], groups.Select(g => g.Title));
        Assert.Equal(["A-4", "A-2"], Keys(groups[0].Issues));
    }

    [Fact]
    public void Due_date_groups_bucket_relative_to_today()
    {
        Issue[] issues = [
            Make("A-1"), Make("A-2", due: Today.AddDays(-2)), Make("A-3", due: Today),
            Make("A-4", due: Today.AddDays(7)), Make("A-5", due: Today.AddDays(8)),
        ];

        var groups = IssueQuery.Group(issues, IssueGrouping.DueDate, Today);

        Assert.Equal(["Overdue", "Due today", "Due in the next 7 days", "Due later", "No due date"], groups.Select(g => g.Title));
    }

    [Fact]
    public void Unassigned_and_unprioritised_groups_come_last()
    {
        Issue[] issues = [Make("A-1", assignee: null, priority: null), Make("A-2", assignee: "Zed", priority: "Low"), Make("A-3", assignee: "Ada")];

        Assert.Equal(["Ada", "Zed", "Unassigned"], IssueQuery.Group(issues, IssueGrouping.Assignee, Today).Select(g => g.Title));
        Assert.Equal(["Medium", "Low", "No priority"], IssueQuery.Group(issues, IssueGrouping.Priority, Today).Select(g => g.Title));
    }

    [Fact]
    public void No_grouping_is_one_untitled_group()
    {
        var group = Assert.Single(IssueQuery.Group([Make("A-1"), Make("A-2")], IssueGrouping.None, Today));
        Assert.Null(group.Title);
        Assert.Equal(2, group.Count);
    }

    [Fact]
    public void Kanban_columns_are_present_statuses_in_workflow_order_and_every_lane_has_a_cell_per_column()
    {
        var groups = IssueQuery.Group([
            Make("A-1", "In Progress", "indeterminate", project: "App"),
            Make("O-1", "To Do", "new", project: "Ops"),
            Make("O-2", "In Progress", "indeterminate", project: "Ops"),
        ], IssueGrouping.Project, Today);

        var (columns, lanes) = IssueQuery.Kanban(groups);

        Assert.Equal([("To Do", 1), ("In Progress", 2)], columns.Select(c => (c.Status, c.Count)));
        Assert.Equal(["App", "Ops"], lanes.Select(l => l.Title));
        Assert.All(lanes, l => Assert.Equal(columns.Count, l.Cells.Count));
        Assert.Empty(lanes[0].Cells[0].Issues);
        Assert.Equal(["A-1"], Keys(lanes[0].Cells[1].Issues));
        Assert.Equal(["O-1"], Keys(lanes[1].Cells[0].Issues));
    }

    [Theory]
    [InlineData("app-12", true)]
    [InlineData("LOGIN", true)]
    [InlineData("ada", true)]
    [InlineData("backend", true)]
    [InlineData("payments", false)]
    [InlineData("  ", true)]
    public void Text_search_matches_key_summary_assignee_and_labels(string text, bool matches) =>
        Assert.Equal(matches, IssueQuery.MatchesText(Make("APP-12", summary: "Fix login", labels: "backend"), text));

    [Fact]
    public void Board_combines_text_and_facet_filters_and_reports_what_is_shown()
    {
        var board = new IssueBoardViewModel(() => Today)
        {
            Issues = [Make("A-1", project: "App"), Make("O-1", project: "Ops"), Make("O-2", project: "Ops", summary: "Rotate keys")],
        };
        Assert.Equal(3, board.VisibleCount);

        board.Facets.Single(f => f.Title == "Project").Options.Single(o => o.Name == "Ops").IsSelected = true;
        Assert.Equal(["O-1", "O-2"], Keys(board.Groups.SelectMany(g => g.Group.Issues)));
        Assert.Equal("Project: 1", board.Facets.Single(f => f.Title == "Project").Label);

        board.SearchText = "rotate";
        Assert.Equal(["O-2"], Keys(board.Groups.SelectMany(g => g.Group.Issues)));
        Assert.Equal("Showing 1 of 3 issues", board.CountText);

        board.ClearFiltersCommand.Execute(null);
        Assert.Equal(3, board.VisibleCount);
        Assert.False(board.IsFiltered);
    }

    [Fact]
    public void Facet_selections_survive_a_reload_when_the_value_still_exists()
    {
        var board = new IssueBoardViewModel(() => Today) { Issues = [Make("A-1", project: "App"), Make("O-1", project: "Ops")] };
        board.Facets.Single(f => f.Title == "Project").Options.Single(o => o.Name == "Ops").IsSelected = true;

        board.Issues = [Make("O-1", project: "Ops"), Make("O-9", project: "Ops"), Make("A-1", project: "App")];

        Assert.Equal(["O-1", "O-9"], Keys(board.Groups.SelectMany(g => g.Group.Issues)));
    }

    [Fact]
    public void Collapse_all_and_expand_all_cover_every_group_and_its_kanban_lane()
    {
        var board = new IssueBoardViewModel(() => Today)
        {
            Issues = [Make("A-1", project: "App"), Make("O-1", project: "Ops")],
            GroupBy = IssueGrouping.Project,
        };
        Assert.True(board.IsGrouped);

        board.CollapseAllCommand.Execute(null);
        Assert.All(board.Groups, g => Assert.False(g.Section.IsExpanded));
        Assert.All(board.Lanes, l => Assert.False(l.Section.IsExpanded));

        board.ExpandAllCommand.Execute(null);
        Assert.All(board.Groups, g => Assert.True(g.Section.IsExpanded));
    }

    [Fact]
    public void A_collapsed_group_stays_collapsed_through_filtering_and_reloads()
    {
        var board = new IssueBoardViewModel(() => Today)
        {
            Issues = [Make("A-1", project: "App"), Make("O-1", project: "Ops", summary: "Rotate keys")],
            GroupBy = IssueGrouping.Project,
        };
        board.Groups.Single(g => g.Group.Title == "Ops").Section.IsExpanded = false;

        board.SearchText = "rotate";
        Assert.False(board.Groups.Single().Section.IsExpanded);
        board.SearchText = null;
        board.Issues = [Make("O-1", project: "Ops"), Make("A-1", project: "App")];

        Assert.Equal([("App", true), ("Ops", false)], board.Groups.Select(g => (g.Group.Title, g.Section.IsExpanded)));
        Assert.False(board.Lanes.Single(l => l.Lane.Title == "Ops").Section.IsExpanded);
    }

    [Fact]
    public void Ungrouped_issues_offer_no_collapse()
    {
        var board = new IssueBoardViewModel(() => Today) { Issues = [Make("A-1")] };
        Assert.False(board.IsGrouped);
    }

    [Fact]
    public void Clicking_the_current_sort_column_flips_direction_and_a_new_one_uses_its_default()
    {
        var board = new IssueBoardViewModel(() => Today) { Issues = [Make("A-1")] };

        board.SortByCommand.Execute(IssueSort.Updated);
        Assert.Equal((IssueSort.Updated, true), (board.Sort, board.Descending));
        board.SortByCommand.Execute(IssueSort.Updated);
        Assert.Equal((IssueSort.Updated, false), (board.Sort, board.Descending));
        board.SortByCommand.Execute(IssueSort.Key);
        Assert.Equal((IssueSort.Key, false), (board.Sort, board.Descending));
    }
}
