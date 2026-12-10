using System.Web;
using Jira.App.Services;

namespace Jira.App.Tests;

public class AtlassianOAuthTests
{
    [Fact]
    public void ReadCallback_returns_code_when_state_matches() =>
        Assert.Equal("abc", AtlassianOAuth.ReadCallback(HttpUtility.ParseQueryString("code=abc&state=s1"), "s1"));

    [Theory]
    [InlineData("code=abc&state=other", "State mismatch.")]
    [InlineData("code=abc", "State mismatch.")]
    [InlineData("state=s1", "No authorization code in callback.")]
    [InlineData("error=access_denied&error_description=User+denied&state=s1", "User denied")]
    public void ReadCallback_rejects_bad_callbacks(string query, string message) =>
        Assert.Equal(message, Assert.Throws<InvalidOperationException>(
            () => AtlassianOAuth.ReadCallback(HttpUtility.ParseQueryString(query), "s1")).Message);
}
