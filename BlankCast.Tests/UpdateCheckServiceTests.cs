using BlankCast.App.Services;
using Xunit;

namespace BlankCast.Tests;

public sealed class UpdateCheckServiceTests
{
    [Theory]
    [InlineData("v1.1.1", "1.1.0", true)]
    [InlineData("v2.0.0", "1.1.0", true)]
    [InlineData("1.2.0", "1.1.0", true)]
    [InlineData("v1.1.0", "1.1.0", false)]
    [InlineData("v1.0.9", "1.1.0", false)]
    [InlineData("invalid-tag", "1.1.0", false)]
    [InlineData("", "1.1.0", false)]
    public void IsNewerVersion_EvaluatesSemVerCorrectly(string latestTag, string currentVersion, bool expected)
    {
        Assert.Equal(expected, UpdateCheckService.IsNewerVersion(latestTag, currentVersion));
    }
}
