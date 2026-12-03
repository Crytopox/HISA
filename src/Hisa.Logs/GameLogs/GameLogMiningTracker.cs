using System.Collections.Concurrent;
using Hisa.Core.Models;

namespace Hisa.Logs.GameLogs;

public sealed class GameLogMiningTracker : IDisposable
{
    private readonly object _stateGate = new();
    private readonly ConcurrentDictionary<string, byte> _dirtyFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, TrackedGameLogFile> _activeByCharacterId = [];
    private readonly Dictionary<string, TrackedGameLogFile> _activeByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, MiningSessionSnapshot> _snapshotByCharacterId = [];
    private readonly TimeSpan _scanInterval = TimeSpan.FromSeconds(15);
    private TimeSpan _initialScanLookback = TimeSpan.FromHours(24);
    private HashSet<string> _startupSeedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _wake = new(0, 1);

    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _cts;
    private Task? _workerTask;
    private string? _gameLogsDirectory;

    public event EventHandler<IReadOnlyDictionary<int, MiningSessionSnapshot>>? SnapshotUpdated;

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

    public Task StartAsync(string gameLogsDirectory, TimeSpan? initialScanLookback = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameLogsDirectory);

        var fullPath = Path.GetFullPath(gameLogsDirectory);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"GameLogs directory was not found: {fullPath}");
        }

        StopInternal();
        lock (_stateGate)
        {
            _activeByCharacterId.Clear();
            _activeByPath.Clear();
            _snapshotByCharacterId.Clear();
        }
        _dirtyFiles.Clear();
        _startupSeedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        _gameLogsDirectory = fullPath;
        _initialScanLookback = initialScanLookback is { } lb && lb > TimeSpan.Zero ? lb : TimeSpan.FromHours(24);
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        SetupWatcher(fullPath);
        EnqueueAllKnownFiles(fullPath, treatNewestPerCharacterAsStartupSeed: true);
        _workerTask = Task.Run(() => RunAsync(_cts.Token), _cts.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        var task = _workerTask;
        StopInternal();
        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            var nextScanAtUtc = DateTime.UtcNow;
            while (!cancellationToken.IsCancellationRequested)
            {
                var now = DateTime.UtcNow;
                if (now >= nextScanAtUtc && _gameLogsDirectory is not null)
                {
                    EnqueueAllKnownFiles(_gameLogsDirectory, treatNewestPerCharacterAsStartupSeed: false);
                    nextScanAtUtc = now + _scanInterval;
                }

                await FlushDirtyFilesAsync(cancellationToken).ConfigureAwait(false);

                // Sleep until the watcher reports a change or the periodic rescan is due.
                var untilScan = nextScanAtUtc - DateTime.UtcNow;
                if (untilScan > TimeSpan.Zero && _dirtyFiles.IsEmpty)
                {
                    await _wake.WaitAsync(untilScan, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task FlushDirtyFilesAsync(CancellationToken cancellationToken)
    {
        if (_dirtyFiles.IsEmpty)
        {
            return;
        }

        foreach (var entry in _dirtyFiles.ToArray())
        {
            _dirtyFiles.TryRemove(entry.Key, out _);
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessFileAsync(entry.Key, entry.Value == 1, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task ProcessFileAsync(string fullPath, bool fromWatcherEvent, CancellationToken cancellationToken)
    {
        if (!File.Exists(fullPath))
        {
            lock (_stateGate)
            {
                if (_activeByPath.TryGetValue(fullPath, out var removed))
                {
                    _activeByPath.Remove(fullPath);
                    _activeByCharacterId.Remove(removed.CharacterId);
                    _snapshotByCharacterId.Remove(removed.CharacterId);
                }
            }

            PublishSnapshot();
            return Task.CompletedTask;
        }

        var fileName = Path.GetFileName(fullPath);
        if (!GameLogFileName.TryParse(fileName, out var key))
        {
            return Task.CompletedTask;
        }

        if (!fromWatcherEvent && !ShouldTrackSessionFromInitialScan(key, fullPath))
        {
            return Task.CompletedTask;
        }

        var created = false;
        var replaced = false;
        TrackedGameLogFile tracked;
        lock (_stateGate)
        {
            if (_activeByCharacterId.TryGetValue(key.CharacterId, out var existing))
            {
                if (existing.SessionStartedUtc > key.SessionStartedUtc)
                {
                    return Task.CompletedTask;
                }

                if (existing.SessionStartedUtc < key.SessionStartedUtc ||
                    !string.Equals(existing.FilePath, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    _activeByPath.Remove(existing.FilePath);
                    tracked = new TrackedGameLogFile(key.CharacterId, key.SessionStartedUtc, fullPath);
                    _activeByCharacterId[key.CharacterId] = tracked;
                    _activeByPath[fullPath] = tracked;
                    _snapshotByCharacterId.Remove(key.CharacterId);
                    replaced = true;
                }
                else
                {
                    tracked = existing;
                }
            }
            else
            {
                tracked = new TrackedGameLogFile(key.CharacterId, key.SessionStartedUtc, fullPath);
                _activeByCharacterId[key.CharacterId] = tracked;
                _activeByPath[fullPath] = tracked;
                created = true;
            }
        }

        if (created || replaced)
        {
            InitializeTrackedFile(tracked);
        }

        ReadNewEntries(tracked);
        return Task.CompletedTask;
    }

    private void InitializeTrackedFile(TrackedGameLogFile tracked)
    {
        using var stream = OpenForRead(tracked.FilePath);
        tracked.Encoding = LogFileText.TryDetectEncoding(stream);

        // One pass: the header names the listener, the body replays the session so far.
        var headerState = 0; // 0 = before header, 1 = in header, 2 = done
        tracked.ReadOffset = LogFileText.ReadCompleteLines(stream, 0, tracked.Encoding ?? LogFileEncoding.Utf8NoBom, line =>
        {
            if (headerState < 2)
            {
                var normalized = NormalizeLine(line);
                if (normalized.StartsWith("------------------------------------------------------------", StringComparison.Ordinal))
                {
                    headerState++;
                    return;
                }

                if (headerState == 1)
                {
                    var listener = GameLogMiningParser.TryParseListener(normalized);
                    if (!string.IsNullOrWhiteSpace(listener))
                    {
                        tracked.CharacterName = listener;
                    }

                    return;
                }
            }

            if (GameLogMiningParser.TryParseMiningEvent(line, out var miningEvent))
            {
                ApplyEvent(tracked, miningEvent);
            }
        });

        PublishTrackedSnapshot(tracked);
    }

    private void ReadNewEntries(TrackedGameLogFile tracked)
    {
        using var stream = OpenForRead(tracked.FilePath);
        if (tracked.ReadOffset > stream.Length)
        {
            tracked.ReadOffset = 0;
            tracked.Encoding = null;
        }

        tracked.Encoding ??= LogFileText.TryDetectEncoding(stream);
        if (tracked.Encoding is null)
        {
            return;
        }

        var changed = false;
        tracked.ReadOffset = LogFileText.ReadCompleteLines(stream, tracked.ReadOffset, tracked.Encoding, line =>
        {
            if (!GameLogMiningParser.TryParseMiningEvent(line, out var miningEvent))
            {
                return;
            }

            ApplyEvent(tracked, miningEvent);
            changed = true;
        });

        if (changed)
        {
            PublishTrackedSnapshot(tracked);
        }
    }

    private static void ApplyEvent(TrackedGameLogFile tracked, MiningLogEvent miningEvent)
    {
        var oreName = miningEvent.OreName.Length > 0 ? miningEvent.OreName : tracked.LastRegularOreName;
        if (miningEvent.Kind == MiningLogEventKind.Residue && oreName is null)
        {
            return;
        }

        tracked.LastActivityUtc = miningEvent.TimestampUtc;
        if (tracked.FirstActivityUtc == default || miningEvent.TimestampUtc < tracked.FirstActivityUtc)
        {
            tracked.FirstActivityUtc = miningEvent.TimestampUtc;
        }

        switch (miningEvent.Kind)
        {
            case MiningLogEventKind.Yield:
                var ore = GetOrCreateOre(tracked, miningEvent.OreName);
                if (miningEvent.IsCriticalBonus)
                {
                    ore.BonusUnits += miningEvent.Units;
                }
                else
                {
                    ore.MinedUnits += miningEvent.Units;
                    tracked.LastRegularOreName = miningEvent.OreName;
                }
                ore.LastMinedUtc = miningEvent.TimestampUtc;
                if (tracked.CurrentEfficiencyPercent is { } efficiencyPercent)
                {
                    ore.LastKnownEfficiencyPercent = efficiencyPercent;
                }
                break;
            case MiningLogEventKind.Residue:
                var residueOre = GetOrCreateOre(tracked, oreName!);
                residueOre.WasteUnits += miningEvent.Units;
                break;
            case MiningLogEventKind.SiteEfficiencyChanged:
                tracked.CurrentEfficiencyPercent = miningEvent.EfficiencyPercent;
                break;
        }
    }

    private static MutableOreTotals GetOrCreateOre(TrackedGameLogFile tracked, string oreName)
    {
        if (!tracked.OresByName.TryGetValue(oreName, out var ore))
        {
            ore = new MutableOreTotals { OreName = oreName };
            tracked.OresByName[oreName] = ore;
        }

        return ore;
    }

    private void PublishTrackedSnapshot(TrackedGameLogFile tracked)
    {
        var ores = tracked.OresByName.Values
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
            _snapshotByCharacterId[tracked.CharacterId] = new MiningSessionSnapshot
            {
                CharacterId = tracked.CharacterId,
                CharacterName = tracked.CharacterName ?? $"Character {tracked.CharacterId}",
                SessionStartedUtc = tracked.SessionStartedUtc,
                FirstActivityUtc = tracked.FirstActivityUtc == default ? tracked.SessionStartedUtc : tracked.FirstActivityUtc,
                LastActivityUtc = tracked.LastActivityUtc == default ? tracked.SessionStartedUtc : tracked.LastActivityUtc,
                SourceFilePath = tracked.FilePath,
                CurrentEfficiencyPercent = tracked.CurrentEfficiencyPercent,
                Ores = ores
            };
        }

        PublishSnapshot();
    }

    private void PublishSnapshot() => SnapshotUpdated?.Invoke(this, Snapshot);

    private void SetupWatcher(string directory)
    {
        var watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
            EnableRaisingEvents = true
        };
        watcher.Filters.Add("*.txt");
        watcher.Changed += OnWatcherChanged;
        watcher.Created += OnWatcherChanged;
        watcher.Renamed += OnWatcherRenamed;
        watcher.Deleted += OnWatcherChanged;
        watcher.Error += OnWatcherError;
        _watcher = watcher;
    }

    private void OnWatcherChanged(object sender, FileSystemEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(e.FullPath))
        {
            MarkDirty(e.FullPath);
        }
    }

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(e.OldFullPath))
        {
            MarkDirty(e.OldFullPath);
        }

        if (!string.IsNullOrWhiteSpace(e.FullPath))
        {
            MarkDirty(e.FullPath);
        }
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        if (_gameLogsDirectory is not null)
        {
            EnqueueAllKnownFiles(_gameLogsDirectory, treatNewestPerCharacterAsStartupSeed: false);
            WakeWorker();
        }
    }

    private void EnqueueAllKnownFiles(string directory, bool treatNewestPerCharacterAsStartupSeed)
    {
        var newestFileByCharacterId = new Dictionary<int, (string Path, DateTime SessionStartedUtc)>();
        foreach (var filePath in Directory.EnumerateFiles(directory, "*.txt", SearchOption.TopDirectoryOnly))
        {
            var fileName = Path.GetFileName(filePath);
            if (!GameLogFileName.TryParse(fileName, out var key))
            {
                continue;
            }

            if (!newestFileByCharacterId.TryGetValue(key.CharacterId, out var existing) ||
                key.SessionStartedUtc > existing.SessionStartedUtc ||
                (key.SessionStartedUtc == existing.SessionStartedUtc &&
                 string.Compare(filePath, existing.Path, StringComparison.OrdinalIgnoreCase) > 0))
            {
                newestFileByCharacterId[key.CharacterId] = (filePath, key.SessionStartedUtc);
            }
        }

        HashSet<string>? startupSeedPaths = null;
        if (treatNewestPerCharacterAsStartupSeed)
        {
            startupSeedPaths = newestFileByCharacterId.Values
                .Select(x => x.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            lock (_stateGate)
            {
                _startupSeedPaths = startupSeedPaths;
            }
        }

        foreach (var newest in newestFileByCharacterId.Values)
        {
            var fromWatcherEvent = startupSeedPaths is null || !startupSeedPaths.Contains(newest.Path);
            _dirtyFiles.AddOrUpdate(newest.Path, fromWatcherEvent ? (byte)1 : (byte)0, (_, old) => old == 1 || fromWatcherEvent ? (byte)1 : (byte)0);
        }
    }

    private bool ShouldTrackSessionFromInitialScan(GameLogFileKey sessionKey, string fullPath)
    {
        lock (_stateGate)
        {
            if (_startupSeedPaths.Contains(fullPath))
            {
                return true;
            }
        }

        lock (_stateGate)
        {
            if (_activeByPath.ContainsKey(fullPath) || _activeByCharacterId.ContainsKey(sessionKey.CharacterId))
            {
                return true;
            }
        }

        var sessionCutoffUtc = DateTime.UtcNow - _initialScanLookback;
        return sessionKey.SessionStartedUtc >= sessionCutoffUtc;
    }

    private static FileStream OpenForRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static string NormalizeLine(string line) => line.TrimStart('\uFEFF').Trim();

    private void MarkDirty(string path)
    {
        _dirtyFiles[path] = 1;
        WakeWorker();
    }

    private void WakeWorker()
    {
        if (_wake.CurrentCount > 0)
        {
            return;
        }

        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Another event already woke the worker.
        }
    }

    private void StopInternal()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _workerTask = null;

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnWatcherChanged;
            _watcher.Created -= OnWatcherChanged;
            _watcher.Renamed -= OnWatcherRenamed;
            _watcher.Deleted -= OnWatcherChanged;
            _watcher.Error -= OnWatcherError;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    public void Dispose() => StopInternal();

    private sealed class MutableOreTotals
    {
        public string OreName { get; init; } = string.Empty;
        public long MinedUnits { get; set; }
        public long BonusUnits { get; set; }
        public long WasteUnits { get; set; }
        public DateTime LastMinedUtc { get; set; }
        public int? LastKnownEfficiencyPercent { get; set; }
    }

    private sealed record TrackedGameLogFile(int CharacterId, DateTime SessionStartedUtc, string FilePath)
    {
        public long ReadOffset { get; set; }
        public LogFileEncoding? Encoding { get; set; }
        public string? CharacterName { get; set; }
        public string? LastRegularOreName { get; set; }
        public DateTime FirstActivityUtc { get; set; }
        public DateTime LastActivityUtc { get; set; }
        public int? CurrentEfficiencyPercent { get; set; }
        public Dictionary<string, MutableOreTotals> OresByName { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
