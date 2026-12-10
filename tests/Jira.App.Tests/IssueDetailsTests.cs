using System.Text.Json;
using Jira.App.Models;
using Jira.App.Services;
using Jira.App.ViewModels;

namespace Jira.App.Tests;

public class AdfTests
{
    static IReadOnlyList<DocLine> Lines(string json) => Adf.ToLines(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void Paragraphs_keep_their_styles_links_mentions_and_breaks()
    {
        var lines = Lines("""
            {"type":"doc","version":1,"content":[
              {"type":"paragraph","content":[
                {"type":"text","text":"Ship "},
                {"type":"text","text":"today","marks":[{"type":"strong"},{"type":"em"}]},
                {"type":"hardBreak"},
                {"type":"mention","attrs":{"id":"1","text":"@Ada"}},
                {"type":"text","text":" see ","marks":[]},
                {"type":"text","text":"docs","marks":[{"type":"link","attrs":{"href":"https://example.com"}}]}]}]}
            """);

        var line = Assert.Single(lines);
        Assert.Equal("Ship today\n@Ada see docs", line.Text);
        Assert.Contains(line.Spans, s => s is { Text: "today", Bold: true, Italic: true });
        Assert.Contains(line.Spans, s => s is { Text: "docs", Link: "https://example.com" });
    }

    [Fact]
    public void Lists_become_indented_lines_with_markers_and_numbers()
    {
        var lines = Lines("""
            {"type":"doc","content":[
              {"type":"heading","attrs":{"level":2},"content":[{"type":"text","text":"Steps"}]},
              {"type":"orderedList","attrs":{"order":3},"content":[
                {"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"Build"}]},
                  {"type":"bulletList","content":[{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"tests"}]}]}]}]},
                {"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"Deploy"}]}]}]},
              {"type":"codeBlock","content":[{"type":"text","text":"dotnet test"}]},
              {"type":"rule"}]}
            """);

        Assert.Equal(
            [(DocLineKind.Heading, 0, null, "Steps"), (DocLineKind.Paragraph, 1, "3.", "Build"), (DocLineKind.Paragraph, 2, "•", "tests"),
             (DocLineKind.Paragraph, 1, "4.", "Deploy"), (DocLineKind.Code, 0, null, "dotnet test"), (DocLineKind.Rule, 0, null, "")],
            lines.Select(l => (l.Kind, l.Indent, l.Marker, l.Text)));
        Assert.Equal(2, lines[0].Level);
    }

    [Fact]
    public void Tables_media_and_unknown_nodes_keep_their_text()
    {
        var lines = Lines("""
            {"type":"doc","content":[
              {"type":"table","content":[
                {"type":"tableRow","content":[{"type":"tableHeader","content":[{"type":"paragraph","content":[{"type":"text","text":"Env"}]}]},
                                              {"type":"tableHeader","content":[{"type":"paragraph","content":[{"type":"text","text":"Url"}]}]}]},
                {"type":"tableRow","content":[{"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"text","text":"UAT"}]}]},
                                              {"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"text","text":"uat.example"}]}]}]}]},
              {"type":"mediaSingle","content":[{"type":"media","attrs":{"id":"x"}}]},
              {"type":"somethingNew","content":[{"type":"text","text":"still here"}]}]}
            """);

        Assert.Equal(["Env  │  Url", "UAT  │  uat.example", "[Attachment: open in Jira to view]", "still here"], lines.Select(l => l.Text));
        Assert.True(lines[0].Spans[0].Bold);
    }

    [Fact]
    public void No_description_is_no_lines() => Assert.Empty(Adf.ToLines(null));

    [Fact]
    public void Comment_text_becomes_paragraphs_with_line_breaks() =>
        Assert.Equal(
            """{"type":"doc","version":1,"content":[{"type":"paragraph","content":[{"type":"text","text":"Done."},{"type":"hardBreak"},{"type":"text","text":"Deployed to UAT"}]},{"type":"paragraph","content":[{"type":"text","text":"Thanks"}]}]}""",
            JsonSerializer.Serialize(Adf.FromText("Done.\r\nDeployed to UAT\n\n\nThanks\n")));
}

public class IssueDetailsTests
{
    static Issue Make(string key, string status = "To Do", string category = "new", string? assignee = null) =>
        new(key, new IssueFields("Summary " + key, new IssueStatus(status, new Named(category, category)), new Named("Task"),
            new Named("Medium"), new Named("App"), assignee is null ? null : new JiraUser(assignee, assignee + "-id"), null, [], null,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch));

    static readonly JsonElement Doc = JsonDocument.Parse(
        """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Hello"}]}]}""").RootElement;

    /// <summary>A Jira that remembers what was asked of it and applies changes to one issue.</summary>
    sealed class FakeJira : IIssueService
    {
        public bool CanWrite { get; set; } = true;
        public string? MyAccountId => "me-id";
        public Issue Current = Make("A-1");
        public readonly List<string> Calls = [];
        public readonly List<Comment> CommentList = [];
        public Exception? FailNext;

        public Task<Issue> GetIssueAsync(string key, CancellationToken ct) => Task.FromResult(Current);
        public Task<JsonElement?> GetDescriptionAsync(string key, CancellationToken ct) => Task.FromResult<JsonElement?>(Doc);
        public Task<IReadOnlyList<Comment>> GetCommentsAsync(string key, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Comment>>(CommentList.ToList());
        public Task<IReadOnlyList<Transition>> GetTransitionsAsync(string key, CancellationToken ct)
        {
            Calls.Add("transitions");
            return Task.FromResult<IReadOnlyList<Transition>>(
                [new Transition("21", "Start", new IssueStatus("In Progress", new Named("indeterminate", "indeterminate")))]);
        }

        public Task TransitionAsync(string key, string transitionId, CancellationToken ct) => Change($"move {key} {transitionId}",
            () => Current = Make(key, "In Progress", "indeterminate"));

        public Task AddCommentAsync(string key, string text, CancellationToken ct) => Change($"comment {key} {text}",
            () => CommentList.Add(new Comment("1", new JiraUser("Me", "me-id"), JsonDocument.Parse(
                $$"""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"{{text}}"}]}]}""").RootElement, DateTimeOffset.Now)));

        public Task<IReadOnlyList<JiraUser>> FindAssigneesAsync(string key, string query, CancellationToken ct)
        {
            Calls.Add($"find '{query}'");
            return Task.FromResult<IReadOnlyList<JiraUser>>([new JiraUser("Ada", "ada-id"), new JiraUser("Zed", "zed-id")]);
        }

        public Task AssignAsync(string key, string? accountId, CancellationToken ct) => Change($"assign {key} {accountId ?? "nobody"}",
            () => Current = Make(key, assignee: accountId switch { "zed-id" => "Zed", "me-id" => "Me", null => null, _ => "Ada" }));

        Task Change(string call, Action apply)
        {
            Calls.Add(call);
            if (FailNext is { } e)
            {
                FailNext = null;
                return Task.FromException(e);
            }
            apply();
            return Task.CompletedTask;
        }
    }

    static IssueDetailsViewModel Open(FakeJira jira, List<Issue>? changed = null) =>
        new(jira.Current, jira, fresh => changed?.Add(fresh), loadDelay: TimeSpan.Zero, searchDelay: TimeSpan.Zero);

    [Fact]
    public async Task Opening_loads_description_comments_and_the_allowed_status_moves()
    {
        var jira = new FakeJira();
        jira.CommentList.Add(new Comment("9", new JiraUser("Ada", "ada-id"), Doc, DateTimeOffset.UnixEpoch));
        var details = Open(jira);
        await details.Loaded;

        Assert.Equal("Hello", Assert.Single(details.Description!).Text);
        Assert.Equal("Ada", Assert.Single(details.Comments).Author);
        Assert.Equal("Comments (1)", details.CommentsTitle);
        Assert.Equal("Start", Assert.Single(details.Transitions).Name);
        Assert.False(details.IsLoading);
    }

    [Fact]
    public async Task Changing_status_sends_the_move_then_shows_and_reports_the_new_fields()
    {
        var jira = new FakeJira();
        var changed = new List<Issue>();
        var details = Open(jira, changed);
        await details.Loaded;

        await details.ChangeStatusCommand.ExecuteAsync(details.Transitions[0]);

        Assert.Contains("move A-1 21", jira.Calls);
        Assert.Equal("In Progress", details.Issue.Fields.Status.Name);
        Assert.Equal("In Progress", Assert.Single(changed).Fields.Status.Name);
        Assert.Equal(2, jira.Calls.Count(c => c == "transitions")); // Re-read: the allowed moves depend on the status.
        Assert.False(details.IsBusy);
    }

    [Fact]
    public async Task Commenting_posts_trimmed_text_clears_the_box_and_shows_the_comment()
    {
        var jira = new FakeJira();
        var details = Open(jira);
        await details.Loaded;
        Assert.False(details.AddCommentCommand.CanExecute(null));

        details.NewComment = "  Deployed to UAT ";
        await details.AddCommentCommand.ExecuteAsync(null);

        Assert.Contains("comment A-1 Deployed to UAT", jira.Calls);
        Assert.Null(details.NewComment);
        Assert.Equal("Deployed to UAT", Assert.Single(details.Comments).Body.Single().Text);
    }

    [Fact]
    public async Task Reassigning_searches_people_assigns_and_can_unassign_or_take_it()
    {
        var jira = new FakeJira();
        var details = Open(jira);
        await details.Loaded;

        details.BeginAssign();
        await details.AssigneesSearched;
        details.AssigneeQuery = "ze";
        await details.AssigneesSearched;
        Assert.Equal(["find ''", "find 'ze'"], jira.Calls.Where(c => c.StartsWith("find")));

        await details.AssignCommand.ExecuteAsync(details.AssigneeOptions[1]);
        Assert.Equal("Zed", details.Issue.Fields.Assignee?.DisplayName);

        await details.AssignToMeCommand.ExecuteAsync(null);
        await details.AssignCommand.ExecuteAsync(null);
        Assert.Equal(["assign A-1 zed-id", "assign A-1 me-id", "assign A-1 nobody"], jira.Calls.Where(c => c.StartsWith("assign")));
        Assert.Null(details.Issue.Fields.Assignee);
    }

    [Fact]
    public async Task A_refused_change_says_why_and_keeps_the_old_fields()
    {
        var jira = new FakeJira { FailNext = new JiraRequestException(System.Net.HttpStatusCode.BadRequest, "Resolution is required.") };
        var changed = new List<Issue>();
        var details = Open(jira, changed);
        await details.Loaded;

        await details.ChangeStatusCommand.ExecuteAsync(details.Transitions[0]);

        Assert.Equal("Could not change the status: Resolution is required.", details.ActionError);
        Assert.Equal("To Do", details.Issue.Fields.Status.Name);
        Assert.Empty(changed);
        Assert.False(details.IsBusy);
    }

    [Fact]
    public async Task Without_write_access_it_reads_but_offers_a_new_sign_in_instead_of_changes()
    {
        var jira = new FakeJira { CanWrite = false };
        var asked = 0;
        var details = new IssueDetailsViewModel(jira.Current, jira, requestWriteAccess: () => asked++, loadDelay: TimeSpan.Zero);
        await details.Loaded;

        Assert.False(details.CanEdit);
        Assert.True(details.NeedsWriteAccess);
        Assert.Equal("Hello", details.Description!.Single().Text);
        Assert.Empty(details.Transitions);

        await details.AssignToMeCommand.ExecuteAsync(null);
        Assert.DoesNotContain(jira.Calls, c => c.StartsWith("assign"));
        details.RequestWriteAccessCommand.Execute(null);
        Assert.Equal(1, asked);
    }

    [Fact]
    public void The_board_keeps_one_details_panel_per_selected_issue_and_shows_changes_in_the_list()
    {
        var jira = new FakeJira();
        var made = 0;
        var board = new IssueBoardViewModel(() => new DateOnly(2026, 12, 10))
        {
            Issues = [Make("A-1"), Make("A-2")],
            DetailsFactory = i => { made++; return new IssueDetailsViewModel(i, jira, loadDelay: TimeSpan.FromHours(1)); },
        };

        board.SelectCommand.Execute(board.Issues[0]);
        var first = board.Details;
        board.Issues = [Make("A-1"), Make("A-2")]; // A reload keeps the open panel.
        Assert.Same(first, board.Details);

        board.Replace(Make("A-1", "In Progress", "indeterminate"));
        Assert.Equal("In Progress", board.Selected?.Fields.Status.Name);
        Assert.Equal("In Progress", board.Details?.Issue.Fields.Status.Name);

        board.MoveSelection(+1);
        Assert.Equal("A-2", board.Details?.Issue.Key);
        Assert.Equal(2, made);
        board.CloseDetailsCommand.Execute(null);
        Assert.Null(board.Details);
    }

    [Fact]
    public void Pages_summarise_what_they_hold_once_loaded()
    {
        var page = new IssuePageViewModel("Reported by me", "reporter = currentUser()", "issue", "None yet.", sort: IssueSort.Created, descending: true);
        Assert.Null(page.Summary);
        Assert.Null(page.Count);

        page.Board.Issues = [Make("A-1"), Make("A-2")];
        page.LoadedAt = DateTimeOffset.Now;
        Assert.Equal("2 issues across 1 project", page.Summary);
        Assert.Equal(2, page.Count);

        page.Reset();
        Assert.False(page.IsLoaded);
        Assert.Empty(page.Board.Issues);
    }
}
