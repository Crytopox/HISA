using Hisa.Core;

namespace Hisa.Core.Tests;

public sealed class ReportAgeFormatterTests
{
    [Theory]
    [InlineData(-10, "0s ago")]
    [InlineData(0, "0s ago")]
    [InlineData(59, "59s ago")]
    [InlineData(60, "1m ago")]
    [InlineData(125, "2m ago")]
    [InlineData(3599, "59m ago")]
    [InlineData(3600, "1h 00m ago")]
    [InlineData(3723, "1h 02m ago")]
    [InlineData(90061, "1d 01h 01m ago")]
    public void ReportAgesShowSecondsOnlyInTheFirstMinute(double seconds, string expected) =>
        Assert.Equal(expected, ReportAgeFormatter.Format(TimeSpan.FromSeconds(seconds)));
}
