using Hisa.Core.Models;

namespace Hisa.Logs.GameLogs;

/// <summary>Mining totals of every character's newest game log.</summary>
public sealed class GameLogMiningTracker : ISessionLogReader<MiningLogEvent>, IDisposable
{
    private const string FileFilter = "*.txt";
    private readonly object _stateGate = new();
    private readonly Dictionary<int, MiningSessionSnapshot> _snapshotByCharacterId = [];
    private readonly SessionLogFollower<MiningLogEvent> _follower;

    // Only used by the follower's worker.
    private readonly Dictionary<int, SessionTotals> _totalsByCharacterId = [];
    private bool _snapshotChanged;

    public GameLogMiningTracker() : this(new SessionLogTiming())
    {
    }

    internal GameLogMiningTracker(SessionLogTiming timing) => _follower = new(this, FileFilter, timing);

    public event EventHandler<IReadOnlyDictionary<int, MiningSessionSnapshot>>? SnapshotUpdated;

    /// <summary>A log or the folder could not be read or watched. The tracker keeps retrying.</summary>
    public event EventHandler<LogReadFailedEventArgs>? ReadFailed;

    public IReadOnlyDictionary<int, MiningSessionSnapshot> Snapshot
    {
        get
        {
            lock (_stateGate)
            {
                return new Dictionary<int, MiningSessionSnapshot>(_snapshotByCharacterId);
            }
        }
    }

    internal SessionLogFollower<MiningLogEvent> Follower => _follower;

    /// <param name="recentSessionLookback">
    /// Logs idle for longer than this still give their totals, but are then rarely checked. Default 24 hours.
    /// </param>
    public Task StartAsync(string gameLogsDirectory, TimeSpan? recentSessionLookback = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameLogsDirectory);

        var fullPath = Path.GetFullPath(gameLogsDirectory);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"GameLogs directory was not found: {fullPath}");
        }

        lock (_stateGate)
        {
            _snapshotByCharacterId.Clear();
        }

        var lookback = recentSessionLookback is { } lb && lb > TimeSpan.Zero ? lb : TimeSpan.FromHours(24);
        _follower.Start(fullPath, lookback, cancellationToken);
        return Task.CompletedTask;
    }

    public Task StopAsync() => _follower.StopAsync();

    public void Dispose() => _follower.Dispose();

    bool ISessionLogReader<MiningLogEvent>.TryParseFileName(string fileName, out int characterId, out DateTime sessionStartedUtc)
    {
        var parsed = GameLogFileName.TryParse(fileName, out var key);
        characterId = key.CharacterId;
        sessionStartedUtc = key.SessionStartedUtc;
        return parsed;
    }

    bool ISessionLogReader<MiningLogEvent>.TryParseLine(string line, out MiningLogEvent logEvent) =>
        GameLogMiningParser.TryParseMiningEvent(line, out logEvent);

    void ISessionLogReader<MiningLogEvent>.Apply(SessionLogFile file, IReadOnlyList<MiningLogEvent> events, bool fromStart)
    {
        if (fromStart)
        {
            _totalsByCharacterId[file.CharacterId] = new SessionTotals();
            lock (_stateGate)
            {
                _snapshotByCharacterId.Remove(file.CharacterId);
            }
        }

        var totals = _totalsByCharacterId[file.CharacterId];
        foreach (var miningEvent in events)
        {
            ApplyEvent(totals, miningEvent);
        }

        UpdateSnapshot(file, totals);
    }

    void ISessionLogReader<MiningLogEvent>.OnFileDeleted(SessionLogFile file)
    {
        _totalsByCharacterId.Remove(file.CharacterId);
        lock (_stateGate)
        {
            _snapshotByCharacterId.Remove(file.CharacterId);
        }

        _snapshotChanged = true;
    }

    void ISessionLogReader<MiningLogEvent>.OnPassCompleted()
    {
        if (!_snapshotChanged)
        {
            return;
        }

        _snapshotChanged = false;
        SnapshotUpdated?.Invoke(this, Snapshot);
    }

    void ISessionLogReader<MiningLogEvent>.OnError(Exception exception, string path) =>
        ReadFailed?.Invoke(this, new LogReadFailedEventArgs(path, exception));

    private static void ApplyEvent(SessionTotals totals, MiningLogEvent miningEvent)
    {
        var oreName = miningEvent.OreName.Length > 0 ? miningEvent.OreName : totals.LastRegularOreName;
        if (miningEvent.Kind == MiningLogEventKind.Residue && oreName is null)
        {
            return;
        }

        totals.LastActivityUtc = miningEvent.TimestampUtc;
        if (totals.FirstActivityUtc == default || miningEvent.TimestampUtc < totals.FirstActivityUtc)
        {
            totals.FirstActivityUtc = miningEvent.TimestampUtc;
        }

        switch (miningEvent.Kind)
        {
            case MiningLogEventKind.Yield:
                var ore = GetOrCreateOre(totals, miningEvent.OreName);
                if (miningEvent.IsCriticalBonus)
                {
                    ore.BonusUnits += miningEvent.Units;
                }
                else
                {
                    ore.MinedUnits += miningEvent.Units;
                    totals.LastRegularOreName = miningEvent.OreName;
                }
                ore.LastMinedUtc = miningEvent.TimestampUtc;
                if (totals.CurrentEfficiencyPercent is { } efficiencyPercent)
                {
                    ore.LastKnownEfficiencyPercent = efficiencyPercent;
                }
                break;
            case MiningLogEventKind.Residue:
                var residueOre = GetOrCreateOre(totals, oreName!);
                residueOre.WasteUnits += miningEvent.Units;
                break;
            case MiningLogEventKind.SiteEfficiencyChanged:
                totals.CurrentEfficiencyPercent = miningEvent.EfficiencyPercent;
                break;
        }
    }

    private static MutableOreTotals GetOrCreateOre(SessionTotals totals, string oreName)
    {
        if (!totals.OresByName.TryGetValue(oreName, out var ore))
        {
            ore = new MutableOreTotals { OreName = oreName };
            totals.OresByName[oreName] = ore;
        }

        return ore;
    }

    private void UpdateSnapshot(SessionLogFile file, SessionTotals totals)
    {
        var ores = totals.OresByName.Values
            .Where(x => x.MinedUnits > 0 || x.BonusUnits > 0 || x.WasteUnits > 0)
            .OrderByDescending(x => x.MinedUnits + x.BonusUnits)
            .Select(x => new MiningOreTotals
            {
                OreName = x.OreName,
                MinedUnits = x.MinedUnits,
                BonusUnits = x.BonusUnits,
                WasteUnits = x.WasteUnits,
                LastMinedUtc = x.LastMinedUtc,
                LastKnownEfficiencyPercent = x.LastKnownEfficiencyPercent
            })
            .ToList();

        if (ores.Count == 0)
        {
            return;
        }

        lock (_stateGate)
        {
            _snapshotByCharacterId[file.CharacterId] = new MiningSessionSnapshot
            {
                CharacterId = file.CharacterId,
                CharacterName = file.CharacterName ?? $"Character {file.CharacterId}",
                SessionStartedUtc = file.SessionStartedUtc,
                FirstActivityUtc = totals.FirstActivityUtc == default ? file.SessionStartedUtc : totals.FirstActivityUtc,
                LastActivityUtc = totals.LastActivityUtc == default ? file.SessionStartedUtc : totals.LastActivityUtc,
                SourceFilePath = file.Path,
                CurrentEfficiencyPercent = totals.CurrentEfficiencyPercent,
                Ores = ores
            };
        }

        _snapshotChanged = true;
    }

    private sealed class MutableOreTotals
    {
        public string OreName { get; init; } = string.Empty;
        public long MinedUnits { get; set; }
        public long BonusUnits { get; set; }
        public long WasteUnits { get; set; }
        public DateTime LastMinedUtc { get; set; }
        public int? LastKnownEfficiencyPercent { get; set; }
    }

    private sealed class SessionTotals
    {
        public string? LastRegularOreName { get; set; }
        public DateTime FirstActivityUtc { get; set; }
        public DateTime LastActivityUtc { get; set; }
        public int? CurrentEfficiencyPercent { get; set; }
        public Dictionary<string, MutableOreTotals> OresByName { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
