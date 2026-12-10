using Jira.App.Services;
using Jira.App.ViewModels;

namespace Jira.App.Tests;

public class IssueSearchTests
{
    static Issue Make(string key) =>
        new(key, new IssueFields("Summary " + key, new IssueStatus("To Do", new Named("To Do", "new")), new Named("Task"),
            null, new Named("App"), null, null, [], null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch));

    [Theory]
    [InlineData("fix login", "text ~ \"fix login*\" ORDER BY updated DESC")]
    [InlineData("  Rotate   KEYS ", "text ~ \"rotate keys*\" ORDER BY updated DESC")]
    [InlineData("say \"hi\" OR drop", "text ~ \"say hi or drop*\" ORDER BY updated DESC")]
    [InlineData("a+b (c) [d] ~e:f/g\\h", "text ~ \"a b c d e f g h*\" ORDER BY updated DESC")]
    public void Typed_text_becomes_a_safe_prefix_full_text_search(string text, string jql) =>
        Assert.Equal(jql, JiraSearch.TextSearch(text).Jql);

    [Fact]
    public void Only_reserved_characters_means_no_text_search() =>
        Assert.Null(JiraSearch.TextSearch(" *?! ").Jql);

    [Theory]
    [InlineData("fet-77", "FET-77")]
    [InlineData(" MANDATE_X-1253 ", "MANDATE_X-1253")]
    [InlineData("fet 77", null)]
    [InlineData("77", null)]
    [InlineData("-77", null)]
    public void Text_that_looks_like_an_issue_key_is_also_looked_up_by_key(string text, string? key) =>
        Assert.Equal(key, JiraSearch.TextSearch(text).Key);

    sealed class FakeSearch
    {
        public readonly List<string> Queries = [];
        public readonly List<Issue> Opened = [];
        public Func<string, Task<IReadOnlyList<Issue>>> Respond = q => Task.FromResult<IReadOnlyList<Issue>>([Make("A-1"), Make("A-2"), Make("A-3")]);

        public IssueSearchViewModel Create() => new(
            (q, ct) => { Queries.Add(q); return Respond(q); },
            Opened.Add,
            TimeSpan.Zero);
    }

    [Fact]
    public async Task Typing_searches_opens_the_dropdown_and_highlights_the_first_result()
    {
        var fake = new FakeSearch();
        var search = fake.Create();

        search.Query = " login ";
        await search.Settled;

        Assert.Equal(["login"], fake.Queries);
        Assert.True(search.IsOpen);
        Assert.False(search.IsSearching);
        Assert.Equal("A-1", search.Selected?.Key);
        Assert.Null(search.Message);
    }

    [Fact]
    public async Task One_letter_does_not_search_and_closes_the_dropdown()
    {
        var fake = new FakeSearch();
        var search = fake.Create();
        search.Query = "lo";
        await search.Settled;

        search.Query = "l";
        await search.Settled;

        Assert.Equal(["lo"], fake.Queries);
        Assert.False(search.IsOpen);
        Assert.Empty(search.Results);
    }

    [Fact]
    public async Task A_slow_older_search_never_overwrites_a_newer_one()
    {
        var fake = new FakeSearch();
        var slow = new TaskCompletionSource<IReadOnlyList<Issue>>();
        fake.Respond = q => q == "old" ? slow.Task : Task.FromResult<IReadOnlyList<Issue>>([Make("NEW-1")]);
        var search = fake.Create();

        search.Query = "old";
        var oldSearch = search.Settled;
        search.Query = "new";
        await search.Settled;
        slow.SetResult([Make("OLD-1")]);
        await oldSearch;

        Assert.Equal(["NEW-1"], search.Results.Select(i => i.Key));
        Assert.False(search.IsSearching);
    }

    [Fact]
    public async Task Arrow_keys_wrap_and_enter_opens_the_highlighted_issue_then_closes()
    {
        var fake = new FakeSearch();
        var search = fake.Create();
        search.Query = "login";
        await search.Settled;

        search.MoveSelection(-1);
        Assert.Equal("A-3", search.Selected?.Key);
        search.MoveSelection(+1);
        search.MoveSelection(+1);
        Assert.Equal("A-2", search.Selected?.Key);

        search.OpenSelected();
        Assert.Equal(["A-2"], fake.Opened.Select(i => i.Key));
        Assert.False(search.IsOpen);
    }

    [Fact]
    public async Task Escape_closes_first_then_clears()
    {
        var search = new FakeSearch().Create();
        search.Query = "login";
        await search.Settled;

        search.Dismiss();
        Assert.False(search.IsOpen);
        Assert.Equal("login", search.Query);
        search.Reopen();
        Assert.True(search.IsOpen);

        search.Dismiss();
        search.Dismiss();
        Assert.Null(search.Query);
    }

    [Fact]
    public async Task No_matches_and_failures_say_so_in_the_dropdown()
    {
        var fake = new FakeSearch();
        var search = fake.Create();

        fake.Respond = _ => Task.FromResult<IReadOnlyList<Issue>>([]);
        search.Query = "zebra";
        await search.Settled;
        Assert.Equal("No issues match “zebra”", search.Message);
        Assert.True(search.IsOpen);

        fake.Respond = _ => throw new HttpRequestException("offline");
        search.Query = "zebras";
        await search.Settled;
        Assert.Equal("Search failed: offline", search.Message);
        Assert.Empty(search.Results);
    }
}
