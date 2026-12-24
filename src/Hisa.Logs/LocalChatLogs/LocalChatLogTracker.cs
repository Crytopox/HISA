using System.Globalization;
using System.Text.RegularExpressions;
using Hisa.Core.Models;

namespace Hisa.Logs.LocalChatLogs;

/// <summary>Last known solar system of every character, from their newest Local chat log.</summary>
public sealed partial class LocalChatLogTracker : ISessionLogReader<LocalSystemChange>, IDisposable
{
    private const string FileFilter = "Local_*.txt";
    private static readonly Regex SystemChangeRegex = BuildSystemChangeRegex();
    private readonly object _stateGate = new();
    private readonly Dictionary<int, LocalCharacterSystemChange> _latestByCharacterId = [];
    private readonly SessionLogFollower<LocalSystemChange> _follower;

    public LocalChatLogTracker() : this(new SessionLogTiming())
    {
    }

    internal LocalChatLogTracker(SessionLogTiming timing) => _follower = new(this, FileFilter, timing);

    public event EventHandler<LocalCharacterSystemChange>? SystemChanged;

    /// <summary>A log or the folder could not be read or watched. The tracker keeps retrying.</summary>
    public event EventHandler<LogReadFailedEventArgs>? ReadFailed;

    public IReadOnlyDictionary<int, LocalCharacterSystemChange> Snapshot
    {
        get
        {
            lock (_stateGate)
            {
                return new Dictionary<int, LocalCharacterSystemChange>(_latestByCharacterId);
            }
        }
    }

    internal SessionLogFollower<LocalSystemChange> Follower => _follower;

    /// <param name="recentSessionLookback">
    /// Logs idle for longer than this still give a last known system, but are then rarely checked. Default 12 hours.
    /// </param>
    public Task StartAsync(string chatLogsDirectory, TimeSpan? recentSessionLookback = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chatLogsDirectory);

        var fullPath = Path.GetFullPath(chatLogsDirectory);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"ChatLogs directory was not found: {fullPath}");
        }

        lock (_stateGate)
        {
            _latestByCharacterId.Clear();
        }

        var lookback = recentSessionLookback is { } lb && lb > TimeSpan.Zero ? lb : TimeSpan.FromHours(12);
        _follower.Start(fullPath, lookback, cancellationToken);
        return Task.CompletedTask;
    }

    public Task StopAsync() => _follower.StopAsync();

    public void Dispose() => _follower.Dispose();

    bool ISessionLogReader<LocalSystemChange>.TryParseFileName(string fileName, out int characterId, out DateTime sessionStartedUtc)
    {
        var parsed = LocalChatLogFileName.TryParse(fileName, out var key);
        characterId = key.CharacterId;
        sessionStartedUtc = key.SessionStartedUtc;
        return parsed;
    }

    bool ISessionLogReader<LocalSystemChange>.TryParseLine(string line, out LocalSystemChange logEvent)
    {
        logEvent = default!;
        var match = SystemChangeRegex.Match(NormalizeLine(line));
        if (!match.Success ||
            !DateTime.TryParseExact(match.Groups["timestamp"].Value, "yyyy.MM.dd HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        var system = match.Groups["system"].Value.Trim();
        if (system.Length == 0)
        {
            return false;
        }

        logEvent = new LocalSystemChange
        {
            TimestampUtc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc),
            SolarSystemName = system
        };
        return true;
    }

    void ISessionLogReader<LocalSystemChange>.Apply(SessionLogFile file, IReadOnlyList<LocalSystemChange> events, bool fromStart)
    {
        // The jumps made before the log was found are history; only where they ended matters.
        for (var i = fromStart ? Math.Max(0, events.Count - 1) : 0; i < events.Count; i++)
        {
            Publish(new LocalCharacterSystemChange
            {
                CharacterId = file.CharacterId,
                CharacterName = file.CharacterName ?? string.Empty,
                SolarSystemName = events[i].SolarSystemName,
                TimestampUtc = events[i].TimestampUtc,
                SourceFilePath = file.Path
            });
        }
    }

    void ISessionLogReader<LocalSystemChange>.OnFileDeleted(SessionLogFile file)
    {
        // The last known system stays valid without its log.
    }

    void ISessionLogReader<LocalSystemChange>.OnPassCompleted()
    {
    }

    void ISessionLogReader<LocalSystemChange>.OnError(Exception exception, string path) =>
        ReadFailed?.Invoke(this, new LogReadFailedEventArgs(path, exception));

    private void Publish(LocalCharacterSystemChange change)
    {
        lock (_stateGate)
        {
            // An older log takes over when the newest one is deleted. It must not move the character back.
            if (_latestByCharacterId.TryGetValue(change.CharacterId, out var last) &&
                (last.TimestampUtc > change.TimestampUtc ||
                 (last.TimestampUtc == change.TimestampUtc && last.SolarSystemName == change.SolarSystemName)))
            {
                return;
            }

            _latestByCharacterId[change.CharacterId] = change;
        }

        SystemChanged?.Invoke(this, change);
    }

    private static string NormalizeLine(string line) => line.TrimStart('\uFEFF').Trim();

    [GeneratedRegex(@"^\[\s*(?<timestamp>\d{4}\.\d{2}\.\d{2}\s+\d{2}:\d{2}:\d{2})\s*\]\s*EVE System\s*>\s*Channel changed to Local\s*:\s*(?<system>.+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex BuildSystemChangeRegex();
}
