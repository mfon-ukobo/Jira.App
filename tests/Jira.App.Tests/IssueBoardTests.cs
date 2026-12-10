using Jira.App.Models;
using Jira.App.Services;
using Jira.App.ViewModels;

namespace Jira.App.Tests;

public class IssueBoardTests
{
    static readonly DateOnly Today = new(2026, 12, 10);

    static Issue Make(string key, string category = "new", DateOnly? due = null, string project = "App") =>
        new(key, new IssueFields("Summary " + key, new IssueStatus(category, new Named(category, category)), new Named("Task"),
            new Named("Medium"), new Named(project), null, null, [], due, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch));

    static string[] Shown(IssueBoardViewModel board) => board.Groups.SelectMany(g => g.Group.Issues).Select(i => i.Key).ToArray();

    static IssueBoardViewModel Board(params Issue[] issues) => new(() => Today) { Issues = issues, Sort = IssueSort.Key };

    [Fact]
    public void Quick_views_count_every_issue_and_show_one_slice()
    {
        var board = Board(
            Make("A-1", "indeterminate"), Make("A-2", due: Today.AddDays(-1)), Make("A-3", due: Today.AddDays(3)), Make("A-4"));

        Assert.Equal([("All", 4), ("In progress", 1), ("To do", 3), ("Overdue", 1), ("Due in 7 days", 1)],
            board.Views.Select(v => (v.Label, v.Count)));

        board.ShowViewCommand.Execute(QuickView.ToDo);

        Assert.Equal(["A-2", "A-3", "A-4"], Shown(board));
        Assert.Equal("To do", board.Views.Single(v => v.IsSelected).Label);
        Assert.Equal("Showing 3 of 4 issues", board.CountText);
    }

    [Fact]
    public void An_empty_view_says_what_is_missing_and_show_all_brings_everything_back()
    {
        var board = Board(Make("A-1"), Make("O-1", project: "Ops"));
        board.ShowViewCommand.Execute(QuickView.Overdue);

        Assert.True(board.HasNoMatches);
        Assert.Equal("Nothing overdue", board.EmptyTitle);

        board.ShowViewCommand.Execute(QuickView.All);
        board.SearchText = "zebra";
        Assert.Equal("No issues match these filters", board.EmptyTitle);

        board.ShowViewCommand.Execute(QuickView.Overdue);
        board.ShowAllCommand.Execute(null);
        Assert.Equal(["A-1", "O-1"], Shown(board));
    }

    [Fact]
    public void Keys_move_the_selection_in_reading_order_and_stop_at_the_ends()
    {
        var board = Board(Make("A-1"), Make("A-2"), Make("A-3"));

        board.MoveSelection(+1);
        Assert.Equal("A-1", board.Selected?.Key);
        board.MoveSelection(+1);
        board.MoveSelection(+1);
        board.MoveSelection(+1);
        Assert.Equal("A-3", board.Selected?.Key);
        board.MoveSelection(-5);
        Assert.Equal("A-1", board.Selected?.Key);

        board.CloseDetailsCommand.Execute(null);
        board.MoveSelection(-1);
        Assert.Equal("A-3", board.Selected?.Key);
    }

    [Fact]
    public void Moving_skips_collapsed_groups()
    {
        var board = Board(Make("A-1"), Make("O-1", project: "Ops"), Make("Z-1", project: "Zed"));
        board.GroupBy = IssueGrouping.Project;
        board.Groups.Single(g => g.Group.Title == "Ops").Section.IsExpanded = false;

        board.SelectCommand.Execute(board.Issues[0]);
        board.MoveSelection(+1);

        Assert.Equal("Z-1", board.Selected?.Key);
    }

    [Fact]
    public void The_selection_follows_a_reload_and_closes_when_filtered_out()
    {
        var board = Board(Make("A-1"), Make("A-2", "indeterminate"));
        board.SelectCommand.Execute(board.Issues[1]);

        var reloaded = Make("A-2", "indeterminate");
        board.Issues = [Make("A-1"), reloaded];
        Assert.Same(reloaded, board.Selected);

        board.ShowViewCommand.Execute(QuickView.ToDo);
        Assert.Null(board.Selected);
        Assert.False(board.HasSelected);
    }
}
