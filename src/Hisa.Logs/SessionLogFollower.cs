using System.Collections.Concurrent;

namespace Hisa.Logs;

/// <summary>What a tracker looks for in the logs that <see cref="SessionLogFollower{TEvent}"/> reads for it.</summary>
internal interface ISessionLogReader<TEvent>
{
    bool TryParseFileName(string fileName, out int characterId, out DateTime sessionStartedUtc);

    /// <summary>Parses one line below the header. Must not change state: a failed read is parsed again.</summary>
    bool TryParseLine(string line, out TEvent logEvent);

    /// <summary>
    /// Events in file order, each delivered once. <paramref name="fromStart"/> means they are all the file holds so
    /// far and replace whatever was known about the character's session; the list may then be empty.
    /// </summary>
    void Apply(SessionLogFile file, IReadOnlyList<TEvent> events, bool fromStart);

    /// <summary>The log was deleted. An older one for the same character may take its place.</summary>
    void OnFileDeleted(SessionLogFile file);

    /// <summary>All changes noticed together have been applied.</summary>
    void OnPassCompleted();

    /// <summary>Something could not be read or watched. It is retried, and reported again only after it has worked.</summary>
    void OnError(Exception exception, string path);
}

/// <summary>The newest log of one character, and how far it has been read.</summary>
internal sealed class SessionLogFile(int characterId, DateTime sessionStartedUtc, string path)
{
    public int CharacterId { get; } = characterId;
    public DateTime SessionStartedUtc { get; } = sessionStartedUtc;
    public string Path { get; } = path;

    /// <summary>The header's Listener, once it has been written.</summary>
    public string? CharacterName { get; internal set; }

    internal long ReadOffset { get; set; }
    internal LogFileEncoding? Encoding { get; set; }
    internal int HeaderRulesSeen { get; set; }

    /// <summary>Length at the last successful read; -1 until then and after a failed one.</summary>
    internal long CheckedLength { get; set; } = -1;
    internal DateTime LastActivityUtc { get; set; } = sessionStartedUtc;
}

/// <summary>How often <see cref="SessionLogFollower{TEvent}"/> looks for changes the watcher did not report.</summary>
internal sealed record SessionLogTiming
{
    /// <summary>
    /// EVE keeps its logs open, so Windows can report a write late or not at all. Logs in use are therefore checked
    /// one by one; the size in a folder listing can lag behind in the same way and is never used.
    /// </summary>
    public TimeSpan FileCheckInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Safety net for new files the watcher missed.</summary>
    public TimeSpan ListingInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Listing interval while there is no working watcher.</summary>
    public TimeSpan ListingIntervalWithoutWatcher { get; init; } = TimeSpan.FromSeconds(15);

    public bool UseWatcher { get; init; } = true;
}

/// <summary>
/// Follows the newest session log of every character in an EVE log folder. Older logs are never opened. A character's
/// newest log is read once however old it is, then only when it grows. All reading happens on one worker.
/// </summary>
internal sealed class SessionLogFollower<TEvent>(ISessionLogReader<TEvent> reader, string filter, SessionLogTiming timing) : IDisposable
{
    private const string WatcherFailure = "watcher";
    private static readonly HashSet<string> NoPaths = [];
    private const string HeaderRule = "------------------------------------------------------------";

    private readonly ConcurrentDictionary<string, byte> _changedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, SessionLogFile> _files = [];
    private readonly HashSet<string> _reportedFailures = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private FileSystemWatcher? _watcher;
    private volatile bool _watcherFailed;
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private int _listingCount;
    private int _readCount;

    /// <summary>Folder listings and file reads so far, so tests can tell that idle checks do neither.</summary>
    internal int ListingCount => Volatile.Read(ref _listingCount);
    internal int ReadCount => Volatile.Read(ref _readCount);

    /// <param name="activeWindow">Logs without activity for longer than this are only checked along with a listing.</param>
    public void Start(string directory, TimeSpan activeWindow, CancellationToken cancellationToken)
    {
        var previous = _worker;
        Stop();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _cts.Token;
        _worker = Task.Run(async () =>
        {
            if (previous is not null) await previous.ConfigureAwait(false);
            await RunAsync(directory, activeWindow, token).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    public async Task StopAsync()
    {
        var worker = _worker;
        Stop();
        if (worker is not null) await worker.ConfigureAwait(false);
    }

    private void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _worker = null;
    }

    public void Dispose() => Stop();

    private async Task RunAsync(string directory, TimeSpan activeWindow, CancellationToken cancellationToken)
    {
        _files.Clear();
        _reportedFailures.Clear();
        _changedPaths.Clear();
        // Watch before listing, so a file created in between is not missed.
        StartWatcher(directory);
        var listingDue = true;
        var lastListing = Environment.TickCount64;
        var lastCheck = lastListing;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var now = Environment.TickCount64;
                if (_watcherFailed || (_watcher is null && timing.UseWatcher && now - lastListing >= ListingInterval))
                {
                    // Notifications were lost: watch again, then look at everything once.
                    StartWatcher(directory);
                    listingDue = true;
                }

                listingDue |= now - lastListing >= ListingInterval;
                var checkDue = listingDue || now - lastCheck >= (long)timing.FileCheckInterval.TotalMilliseconds;
                var changed = TakeChangedPaths();
                foreach (var path in changed) Observe(path);
                if (listingDue)
                {
                    lastListing = now;
                    ListFolder(directory);
                }

                var deleted = false;
                if (changed.Count > 0 || checkDue)
                {
                    if (checkDue) lastCheck = now;
                    // Without the folder (an unplugged or unreachable drive) every file would look deleted.
                    if (Directory.Exists(directory)) deleted = CheckFiles(changed, listingDue, checkDue, activeWindow, cancellationToken);
                    Guard(reader.OnPassCompleted, directory);
                }

                if (deleted)
                {
                    // An older log may be the character's newest now. It is read before waiting for the next change.
                    ListFolder(directory);
                    CheckFiles(NoPaths, includeIdle: true, includeActive: true, activeWindow, cancellationToken);
                    Guard(reader.OnPassCompleted, directory);
                }

                listingDue = false;
                now = Environment.TickCount64;
                var wait = Math.Min(lastListing + ListingInterval, lastCheck + (long)timing.FileCheckInterval.TotalMilliseconds) - now;
                await _wake.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(0, wait)), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            StopWatcher();
        }
    }

    private long ListingInterval =>
        (long)(_watcher is null ? timing.ListingIntervalWithoutWatcher : timing.ListingInterval).TotalMilliseconds;

    /// <returns>True when a followed log turned out to be deleted.</returns>
    private bool CheckFiles(
        HashSet<string> changed, bool includeIdle, bool includeActive, TimeSpan activeWindow, CancellationToken cancellationToken)
    {
        var activeSince = DateTime.UtcNow - activeWindow;
        var deleted = false;
        foreach (var file in _files.Values.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var notified = changed.Contains(file.Path);
            // A log that failed to read is retried with the active ones, whatever its age.
            var active = file.LastActivityUtc >= activeSince || file.CheckedLength < 0;
            if (notified || includeIdle || (includeActive && active)) deleted |= !CheckFile(file, notified);
        }

        return deleted;
    }

    private HashSet<string> TakeChangedPaths()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in _changedPaths.Keys)
        {
            if (_changedPaths.TryRemove(path, out _)) paths.Add(path);
        }

        return paths;
    }

    /// <summary>Takes a reported file on if it is its character's newest.</summary>
    private void Observe(string path)
    {
        // A followed file that is gone is noticed when it is checked.
        if (reader.TryParseFileName(Path.GetFileName(path), out var characterId, out var sessionStartedUtc) && File.Exists(path))
        {
            Follow(characterId, sessionStartedUtc, path);
        }
    }

    private void ListFolder(string directory)
    {
        Interlocked.Increment(ref _listingCount);
        var newest = new Dictionary<int, (DateTime SessionStartedUtc, string Path)>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, filter, SearchOption.TopDirectoryOnly))
            {
                if (!reader.TryParseFileName(Path.GetFileName(path), out var characterId, out var sessionStartedUtc)) continue;
                if (!newest.TryGetValue(characterId, out var known) ||
                    IsNewer(sessionStartedUtc, path, known.SessionStartedUtc, known.Path))
                {
                    newest[characterId] = (sessionStartedUtc, path);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report(ex, directory, directory);
            return;
        }

        _reportedFailures.Remove(directory);
        foreach (var (characterId, file) in newest) Follow(characterId, file.SessionStartedUtc, file.Path);
    }

    private void Follow(int characterId, DateTime sessionStartedUtc, string path)
    {
        if (_files.TryGetValue(characterId, out var current) &&
            !IsNewer(sessionStartedUtc, path, current.SessionStartedUtc, current.Path)) return;
        _files[characterId] = new SessionLogFile(characterId, sessionStartedUtc, path);
    }

    // Two logs of one session: always the same one wins, so the tracker does not switch back and forth.
    private static bool IsNewer(DateTime session, string path, DateTime otherSession, string otherPath) =>
        session > otherSession ||
        (session == otherSession && string.Compare(path, otherPath, StringComparison.OrdinalIgnoreCase) > 0);

    /// <summary>Reads the file if it changed. False when it no longer exists.</summary>
    private bool CheckFile(SessionLogFile file, bool notified)
    {
        try
        {
            var info = new FileInfo(file.Path);
            if (!info.Exists)
            {
                _files.Remove(file.CharacterId);
                Guard(() => reader.OnFileDeleted(file), file.Path);
                return false;
            }

            var length = info.Length;
            if (file.CheckedLength < 0)
            {
                if (info.LastWriteTimeUtc > file.LastActivityUtc) file.LastActivityUtc = info.LastWriteTimeUtc;
            }
            else if (length != file.CheckedLength)
            {
                file.LastActivityUtc = DateTime.UtcNow;
            }
            else if (!notified)
            {
                return true;
            }

            file.CheckedLength = -1;
            ReadNewLines(file);
            // The length from before the read: anything written meanwhile shows up as a change next time.
            file.CheckedLength = length;
            _reportedFailures.Remove(file.Path);
        }
        catch (Exception ex)
        {
            // Usually locked, or deleted just now. The length stays unknown, so the next check tries again.
            Report(ex, file.Path, file.Path);
        }

        return true;
    }

    private void ReadNewLines(SessionLogFile file)
    {
        Interlocked.Increment(ref _readCount);
        using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.ReadOffset > stream.Length)
        {
            // Not the file it was: start over.
            file.ReadOffset = 0;
            file.Encoding = null;
            file.HeaderRulesSeen = 0;
        }

        file.Encoding ??= LogFileText.TryDetectEncoding(stream);
        if (file.Encoding is null) return;

        var fromStart = file.ReadOffset == 0;
        var name = file.CharacterName;
        var headerRulesSeen = file.HeaderRulesSeen;
        var events = new List<TEvent>();
        var offset = LogFileText.ReadCompleteLines(stream, file.ReadOffset, file.Encoding, line =>
        {
            if (headerRulesSeen < 2)
            {
                var text = line.TrimStart('\uFEFF').Trim();
                if (text.StartsWith(HeaderRule, StringComparison.Ordinal))
                {
                    headerRulesSeen++;
                    return;
                }

                if (headerRulesSeen == 1)
                {
                    if (ParseListener(text) is { } listener) name = listener;
                    return;
                }
            }

            if (reader.TryParseLine(line, out var logEvent)) events.Add(logEvent);
        });

        // Only now is everything read. After an exception above, the next attempt starts from the old offset.
        file.ReadOffset = offset;
        file.CharacterName = name;
        file.HeaderRulesSeen = headerRulesSeen;
        if (fromStart || events.Count > 0) Guard(() => reader.Apply(file, events, fromStart), file.Path);
    }

    private static string? ParseListener(string headerLine)
    {
        var separator = headerLine.IndexOf(':');
        if (separator <= 0 || !headerLine.AsSpan(0, separator).Trim().Equals("Listener", StringComparison.OrdinalIgnoreCase)) return null;
        var name = headerLine[(separator + 1)..].Trim();
        return name.Length > 0 ? name : null;
    }

    private void Guard(Action action, string path)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            // One bad file or listener must not end tracking for every character.
            reader.OnError(ex, path);
        }
    }

    private void Report(Exception exception, string path, string failureKey)
    {
        if (_reportedFailures.Add(failureKey)) reader.OnError(exception, path);
    }

    private void StartWatcher(string directory)
    {
        StopWatcher();
        _watcherFailed = false;
        if (!timing.UseWatcher) return;
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(directory, filter)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024
            };
            watcher.Changed += OnChanged;
            watcher.Created += OnChanged;
            watcher.Deleted += OnChanged;
            watcher.Renamed += OnRenamed;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
            _reportedFailures.Remove(WatcherFailure);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Some network folders cannot be watched. Listing often takes over until this works.
            watcher?.Dispose();
            Report(ex, directory, WatcherFailure);
        }
    }

    private void StopWatcher()
    {
        var watcher = _watcher;
        _watcher = null;
        watcher?.Dispose();
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => MarkChanged(e.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        MarkChanged(e.OldFullPath);
        MarkChanged(e.FullPath);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _watcherFailed = true;
        Wake();
    }

    private void MarkChanged(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        _changedPaths[path] = 1;
        Wake();
    }

    private void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0) _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Another notification already woke the worker.
        }
    }
}
