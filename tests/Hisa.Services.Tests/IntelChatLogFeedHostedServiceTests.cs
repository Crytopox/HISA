using System.Reflection;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Data.Database;
using Hisa.Services.Background;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hisa.Services.Tests;

public class IntelChatLogFeedHostedServiceTests
{
    [Theory]
    [InlineData("Kill: Rave Maulerant (Thorax)", true)]
    [InlineData("kill: Some Pilot (Drake Navy Issue)", true)]
    [InlineData("Kill: Rave Maulerant Thorax", false)]
    [InlineData("3 in local", false)]
    public void IsIgnoredIntelMessage_MatchesInGameKillmailFormat(string message, bool expectedIgnored)
    {
        var method = typeof(IntelChatLogFeedHostedService).GetMethod(
            "IsIgnoredIntelMessage",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var result = (bool)method!.Invoke(null, [message])!;
        Assert.Equal(expectedIgnored, result);
    }

    [Theory]
    [InlineData("Alliance_Intel_20240229_000105_7.TXT", "Alliance_Intel", 2024, 2, 29, 0, 1, 5)]
    [InlineData("Local_20260101_235959_100000001.txt", "Local", 2026, 1, 1, 23, 59, 59)]
    [InlineData("Fleet.Intel_20251231_120030_12345678901234567890.txt", "Fleet.Intel", 2025, 12, 31, 12, 0, 30)]
    public void ChatLogSessionNames_KeepChannelAndUtcTime(
        string name, string expectedChannel, int year, int month, int day, int hour, int minute, int second)
    {
        Assert.True(Hisa.Logs.ChatLogs.ChatLogFiles.TryGetSession(name, out var channel, out var startedUtc));
        Assert.Equal(expectedChannel, channel);
        Assert.Equal(new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc), startedUtc);
        Assert.Equal(DateTimeKind.Utc, startedUtc.Kind);
    }

    [Theory]
    [InlineData("readme.txt")]
    [InlineData("_20240229_000000_42.txt")]
    [InlineData("Intel_20250229_000000_42.txt")]
    [InlineData("Intel_20240229_240000_42.txt")]
    [InlineData("Intel_20240229_000000_.txt")]
    [InlineData("Intel_20240229_000000_12x.txt")]
    [InlineData("Intel_20240229_000000_42.log")]
    [InlineData("Intel_202429_000000_42.txt")]
    public void ChatLogSessionNames_RejectMalformedNames(string name)
    {
        Assert.False(Hisa.Logs.ChatLogs.ChatLogFiles.TryGetSession(name, out _, out _));
    }

    [Fact]
    public void ShouldReadChannel_WhenIncludeListIsEmpty_ReturnsTrue()
    {
        var service = new IntelChatLogFeedHostedService(
            new NoopSettingsService(),
            new NoopSdeDatabase(),
            new NoopHttpClientFactory(),
            NullLogger<IntelChatLogFeedHostedService>.Instance);

        var method = typeof(IntelChatLogFeedHostedService).GetMethod(
            "ShouldReadChannel",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var result = (bool)method!.Invoke(service, ["Any Intel Channel"])!;
        Assert.True(result);
    }

    [Fact]
    public void ApplyToSystemSnapshot_WhenNamedHostileMoves_RemovesOldSystemSnapshot()
    {
        var service = CreateServiceWithSystems();

        ApplyReport(service, CreateReport("Old System", "Pilot One"));
        ApplyReport(service, CreateReport("New System", "Pilot One"));

        Assert.False(service.Snapshot.ContainsKey(1));
        Assert.Equal(["Pilot One"], service.Snapshot[2].HostilePilotNames);
    }

    [Fact]
    public void ApplyToSystemSnapshot_WhenOneOfSeveralNamedHostilesMoves_KeepsUnmovedHostiles()
    {
        var service = CreateServiceWithSystems();

        ApplyReport(service, CreateReport("Old System", "Pilot One", "Pilot Two"));
        ApplyReport(service, CreateReport("New System", "Pilot One"));

        Assert.Equal(["Pilot Two"], service.Snapshot[1].HostilePilotNames);
        Assert.Equal(1, service.Snapshot[1].HostileScore);
        Assert.Equal(["Pilot One"], service.Snapshot[2].HostilePilotNames);
    }

    [Fact]
    public void TryRegisterReport_WhenTimestampReporterAndMessageMatch_RejectsDuplicate()
    {
        var service = CreateServiceWithSystems();
        var timestampUtc = DateTime.UtcNow;
        var first = CreateReport("Old System", timestampUtc, "Reporter", "N3-JBX* 10+");
        var duplicate = CreateReport("New System", timestampUtc, "Reporter", "N3-JBX* 10+");

        Assert.True(TryRegisterReport(service, first));
        Assert.False(TryRegisterReport(service, duplicate));
    }

    [Fact]
    public void TryRegisterReport_WhenReporterDiffers_AllowsSecondReport()
    {
        var service = CreateServiceWithSystems();
        var timestampUtc = DateTime.UtcNow;
        var first = CreateReport("Old System", timestampUtc, "Reporter One", "N3-JBX* 10+");
        var second = CreateReport("Old System", timestampUtc, "Reporter Two", "N3-JBX* 10+");

        Assert.True(TryRegisterReport(service, first));
        Assert.True(TryRegisterReport(service, second));
    }

    private static IntelChatLogFeedHostedService CreateServiceWithSystems()
    {
        var service = new IntelChatLogFeedHostedService(
            new NoopSettingsService(),
            new NoopSdeDatabase(),
            new NoopHttpClientFactory(),
            NullLogger<IntelChatLogFeedHostedService>.Instance);
        var systemsField = typeof(IntelChatLogFeedHostedService).GetField(
            "_systemIdByName",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(systemsField);
        systemsField!.SetValue(service, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            ["Old System"] = 1,
            ["New System"] = 2
        });
        return service;
    }

    private static void ApplyReport(IntelChatLogFeedHostedService service, IntelChatReport report)
    {
        var method = typeof(IntelChatLogFeedHostedService).GetMethod(
            "ApplyToSystemSnapshot",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        method!.Invoke(service, [report]);
    }

    private static bool TryRegisterReport(IntelChatLogFeedHostedService service, IntelChatReport report)
    {
        var method = typeof(IntelChatLogFeedHostedService).GetMethod(
            "TryRegisterReport",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return (bool)method!.Invoke(service, [report])!;
    }

    private static IntelChatReport CreateReport(string systemName, params string[] hostileNames)
    {
        return CreateReport(systemName, DateTime.UtcNow, "Reporter", string.Join(", ", hostileNames), hostileNames);
    }

    private static IntelChatReport CreateReport(string systemName, DateTime timestampUtc, string reporterName, string messageText, params string[] hostileNames)
    {
        return new IntelChatReport
        {
            DedupeKey = $"intel:{timestampUtc:O}:{reporterName.Trim().ToUpperInvariant()}:{messageText.Trim().ToUpperInvariant()}",
            TimestampUtc = timestampUtc,
            ChannelName = "Intel",
            ReporterName = reporterName,
            MessageText = messageText,
            SourceFilePath = "test://intel",
            Systems = [systemName],
            ShipClasses = [],
            ReportedShipNames = [],
            ReportedShipTypeIds = [],
            Alerts = [],
            ReportedHostileNames = hostileNames,
            ReportedHostileCount = hostileNames.Length
        };
    }

    private sealed class NoopSettingsService : ISettingsService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<T?>(default);
        }

        public Task SetAsync<T>(string key, T value, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class NoopSdeDatabase : ISdeDatabase
    {
        public SqliteConnection CreateConnection()
        {
            throw new NotSupportedException();
        }
    }

    private sealed class NoopHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
