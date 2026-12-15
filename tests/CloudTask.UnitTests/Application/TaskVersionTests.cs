using CloudTask.Application.Tasks;

namespace CloudTask.UnitTests.Application;

public sealed class TaskVersionTests
{
    [Theory]
    [InlineData("\"123\"", 123u)]
    [InlineData("123", 123u)]
    [InlineData(" \"4294967295\" ", uint.MaxValue)]
    public void TryParseIfMatch_AcceptsQuotedOrBareVersions(string ifMatch, uint expected)
    {
        Assert.True(TaskVersion.TryParseIfMatch(ifMatch, out var version));
        Assert.Equal(expected, version);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("W/\"123\"")] // weak tags never match for writes
    [InlineData("\"-1\"")]
    [InlineData("\"1 2\"")]
    [InlineData("\"\"")]
    [InlineData("\"4294967296\"")]
    [InlineData("\"123\", \"456\"")]
    public void TryParseIfMatch_RejectsAnythingElse(string ifMatch)
    {
        Assert.False(TaskVersion.TryParseIfMatch(ifMatch, out _));
    }

    [Fact]
    public void ToETag_QuotesTheVersion()
    {
        Assert.Equal("\"42\"", TaskVersion.ToETag(TaskVersion.Format(42)));
    }
}