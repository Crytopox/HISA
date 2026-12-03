using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hisa.Core.Models;
using Hisa.Data.Database;
using Hisa.Logs.IntelChatLogs;
using Hisa.Services.Background;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hisa.Services.Tests;

/// <summary>
/// Runs a real intel chat log through the parser and writes one row per line to a TSV,
/// so the results can be read by eye. Does nothing unless HISA_INTEL_REPLAY_LOG is set.
/// <list type="bullet">
/// <item>HISA_INTEL_REPLAY_LOG: the chat log to read.</item>
/// <item>HISA_INTEL_REPLAY_OUT: where to write the TSV (default: next to the log, ".replay.tsv").</item>
/// <item>HISA_INTEL_REPLAY_NAMES: optional JSON array of confirmed character names, standing in
/// for ESI. Without it, the network-free first pass (<see cref="IntelChatMessageParser.Parse"/>) is shown.</item>
/// <item>HISA_SDE_DB: the SDE database (default: src/Hisa.App/Data/eve-hk-sde.db).</item>
/// </list>
/// </summary>
public sealed class IntelChatLogReplayTests
{
    private static readonly Regex LineRegex = new(@"^﻿?\[\s*(?<ts>[^\]]+?)\s*\]\s*(?<who>.+?)\s>\s(?<msg>.*)$", RegexOptions.CultureInvariant);

    [Fact]
    [Trait("Category", "LocalReplay")]
    public async Task ReplayLocalIntelLog()
    {
        var logPath = Environment.GetEnvironmentVariable("HISA_INTEL_REPLAY_LOG");
        if (string.IsNullOrWhiteSpace(logPath) || !File.Exists(logPath))
        {
            return;
        }

        var sdePath = Environment.GetEnvironmentVariable("HISA_SDE_DB");
        if (string.IsNullOrWhiteSpace(sdePath))
        {
            sdePath = Path.Combine(FindRepoRoot(), "src", "Hisa.App", "Data", "eve-hk-sde.db");
        }

        var service = new IntelChatLogFeedHostedService(
            new NoopSettings(), new FileSdeDatabase(sdePath), new NoHttp(), NullLogger<IntelChatLogFeedHostedService>.Instance);
        var systems = await InvokeAsync<Dictionary<string, long>>(service, "LoadSystemNameMapAsync");
        var ships = await InvokeAsync<(Dictionary<string, IntelShipClass> ClassByName, Dictionary<string, int>, Dictionary<int, IntelShipClass>, Dictionary<int, string>)>(service, "LoadShipMapsAsync");
        var parser = new IntelChatMessageParser(systems, ships.ClassByName, IntelShipAliases.Default);

        var namesPath = Environment.GetEnvironmentVariable("HISA_INTEL_REPLAY_NAMES");
        string[]? confirmed = !string.IsNullOrWhiteSpace(namesPath) && File.Exists(namesPath)
            ? JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(namesPath))
            : null;

        var output = new StringBuilder("time\treporter\tmessage\tsystems\tpilots\tships\thostiles\tflags\tcandidates\n");
        foreach (var raw in await File.ReadAllLinesAsync(logPath))
        {
            var match = LineRegex.Match(raw.Trim());
            if (!match.Success || match.Groups["who"].Value == "EVE System")
            {
                continue;
            }

            var message = Regex.Replace(match.Groups["msg"].Value, @"https?://\S+", " ").Trim();
            var first = parser.Parse(message);
            var result = confirmed is null ? first : parser.Interpret(first, confirmed);
            var shipSummary = string.Join(", ", result.ShipNames
                .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key));
            var pairs = result.PilotShips.ToDictionary(x => x.PilotName, x => x.ShipName, StringComparer.OrdinalIgnoreCase);
            var pilots = string.Join(", ", result.HostileNames.Select(n => pairs.TryGetValue(n, out var s) ? $"{n} ({s})" : n));
            var flags = string.Join(" ", new[]
            {
                result.IsClear ? "clear" : null,
                result.IsQuery ? "query" : null,
                result.Systems.Count == 0 ? "no-system" : null
            }.Where(x => x is not null));
            output.Append(match.Groups["ts"].Value).Append('\t')
                .Append(match.Groups["who"].Value).Append('\t')
                .Append(message.Replace('\t', ' ')).Append('\t')
                .Append(string.Join(", ", result.Systems)).Append('\t')
                .Append(pilots).Append('\t')
                .Append(shipSummary).Append('\t')
                .Append(result.HostileCount).Append('\t')
                .Append(flags).Append('\t')
                .Append(string.Join(" | ", first.HostileNameCandidates)).Append('\n');
        }

        var outPath = Environment.GetEnvironmentVariable("HISA_INTEL_REPLAY_OUT");
        if (string.IsNullOrWhiteSpace(outPath))
        {
            outPath = logPath + ".replay.tsv";
        }

        await File.WriteAllTextAsync(outPath, output.ToString());
    }

    private static async Task<T> InvokeAsync<T>(IntelChatLogFeedHostedService service, string methodName)
    {
        var method = typeof(IntelChatLogFeedHostedService).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return await (Task<T>)method.Invoke(service, [CancellationToken.None])!;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Hisa.App")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }

    private sealed class FileSdeDatabase(string path) : ISdeDatabase
    {
        public SqliteConnection CreateConnection() => new($"Data Source={path};Mode=ReadOnly");
    }

    private sealed class NoHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class NoopSettings : Hisa.Core.Abstractions.ISettingsService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
