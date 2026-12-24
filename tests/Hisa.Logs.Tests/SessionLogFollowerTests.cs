using System.Text;
using Hisa.Core.Models;
using Hisa.Logs.GameLogs;
using Hisa.Logs.LocalChatLogs;

namespace Hisa.Logs.Tests;

/// <summary>How the location and mining trackers follow a log folder while EVE writes to it.</summary>
public sealed class SessionLogFollowerTests : IDisposable
{
    private const int CharacterId = 2114344545;
    private static readonly TimeSpan Lookback = TimeSpan.FromHours(24);

    // The watcher's own notifications are off: whatever is found was found by the safety checks.
    private static readonly SessionLogTiming WithoutWatcher = new()
    {
        UseWatcher = false,
        FileCheckInterval = TimeSpan.FromMilliseconds(50),
        ListingInterval = TimeSpan.FromMilliseconds(200),
        ListingIntervalWithoutWatcher = TimeSpan.FromMilliseconds(200)
    };

    // The safety checks are out of reach: whatever is found was reported by the watcher.
    private static readonly SessionLogTiming OnlyWatcher = new()
    {
        FileCheckInterval = TimeSpan.FromHours(1),
        ListingInterval = TimeSpan.FromHours(1)
    };

    private readonly string _directory = Directory.CreateTempSubdirectory("hisa-logs-").FullName;

    public void Dispose() => Directory.Delete(_directory, true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewFile_IsFollowed(bool watcher)
    {
        using var tracker = new LocalChatLogTracker(watcher ? OnlyWatcher : WithoutWatcher);
        await StartAsync(tracker);
        await WaitAsync(() => tracker.Follower.ListingCount > 0);

        var path = LocalPath(DateTime.UtcNow);
        Append(path, Header("New Pilot") + Jump(0, "GPLB-C"));
        await WaitAsync(() => SystemOf(tracker) == "GPLB-C");
        Append(path, Jump(1, "U104-3"));
        await WaitAsync(() => SystemOf(tracker) == "U104-3");
        Assert.Equal("New Pilot", tracker.Snapshot[CharacterId].CharacterName);
        await tracker.StopAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Relog_SwitchesToTheNewLog_AndIgnoresTheOldOne(bool watcher)
    {
        var now = DateTime.UtcNow;
        var oldPath = LocalPath(now.AddHours(-2));
        Append(oldPath, Header("Pilot") + Jump(0, "GPLB-C"));
        var oldGameLog = GamePath(now.AddHours(-2));
        Append(oldGameLog, Header("Pilot") + Mined(0, 15));
        using var tracker = new LocalChatLogTracker(watcher ? OnlyWatcher : WithoutWatcher);
        using var mining = new GameLogMiningTracker(watcher ? OnlyWatcher : WithoutWatcher);
        await StartAsync(tracker);
        await StartAsync(mining);
        await WaitAsync(() => SystemOf(tracker) == "GPLB-C" && MinedBy(mining) == 15);

        var newPath = LocalPath(now);
        Append(newPath, Header("Pilot") + Jump(5, "U104-3"));
        var newGameLog = GamePath(now);
        Append(newGameLog, Header("Pilot") + Mined(5, 20));
        await WaitAsync(() => SystemOf(tracker) == "U104-3" && MinedBy(mining) == 20);

        Append(oldPath, Jump(9, "WRONG"));
        Append(oldGameLog, Mined(9, 1000));
        Append(newPath, Jump(6, "J7-BDX"));
        Append(newGameLog, Mined(6, 1));
        await WaitAsync(() => SystemOf(tracker) == "J7-BDX" && MinedBy(mining) == 21);
        Assert.Equal(newPath, tracker.Snapshot[CharacterId].SourceFilePath);
        await tracker.StopAsync();
        await mining.StopAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HalfWrittenHeaderAndLines_AreReadOnceTheyAreComplete(bool utf16)
    {
        var encoding = utf16 ? new UnicodeEncoding(false, true) : (Encoding)new UTF8Encoding(true);
        using var mining = new GameLogMiningTracker(WithoutWatcher);
        await StartAsync(mining);

        // Every piece ends in the middle of a line, and in UTF-16 also in the middle of a character.
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(Header("Slow Writer") + Mined(0, 15) + Mined(1, 20))).ToArray();
        var path = GamePath(DateTime.UtcNow);
        foreach (var piece in bytes.Chunk(101))
        {
            Append(path, piece);
            await SeenAsync(mining.Follower);
        }

        await WaitAsync(() => MinedBy(mining) == 35);
        Assert.Equal("Slow Writer", mining.Snapshot[CharacterId].CharacterName);
        await mining.StopAsync();
    }

    [Fact]
    public async Task LogKeptOpenByTheWriter_IsReadAsItGrows()
    {
        var path = LocalPath(DateTime.UtcNow);
        using var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
        writer.Write(Encoding.UTF8.GetBytes(Header("Pilot") + Jump(0, "GPLB-C")));
        writer.Flush();
        using var tracker = new LocalChatLogTracker(WithoutWatcher);
        var systems = Systems(tracker);
        await StartAsync(tracker);
        await WaitAsync(() => SystemOf(tracker) == "GPLB-C");

        for (var i = 1; i <= 20; i++)
        {
            writer.Write(Encoding.UTF8.GetBytes(Jump(i, $"SYS-{i}")));
            writer.Flush();
            if (i % 5 == 0) await SeenAsync(tracker.Follower);
        }

        await WaitAsync(() => SystemOf(tracker) == "SYS-20");
        await tracker.StopAsync();
        // Every jump once, in order.
        Assert.Equal(["GPLB-C", .. Enumerable.Range(1, 20).Select(i => $"SYS-{i}")], systems);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletedLog_FallsBackToTheOlderOne_WithoutMovingTheCharacterBack(bool watcher)
    {
        var now = DateTime.UtcNow;
        Append(LocalPath(now.AddHours(-2)), Header("Pilot") + Jump(0, "GPLB-C"));
        Append(GamePath(now.AddHours(-2)), Header("Pilot") + Mined(0, 15));
        var newLocal = LocalPath(now);
        var newGame = GamePath(now);
        Append(newLocal, Header("Pilot") + Jump(5, "U104-3"));
        Append(newGame, Header("Pilot") + Mined(5, 20));
        using var tracker = new LocalChatLogTracker(watcher ? OnlyWatcher : WithoutWatcher);
        using var mining = new GameLogMiningTracker(watcher ? OnlyWatcher : WithoutWatcher);
        await StartAsync(tracker);
        await StartAsync(mining);
        await WaitAsync(() => SystemOf(tracker) == "U104-3" && MinedBy(mining) == 20);

        File.Delete(newLocal);
        File.Delete(newGame);
        await WaitAsync(() => MinedBy(mining) == 15 && tracker.Follower.ReadCount == 2);
        Assert.Equal("U104-3", SystemOf(tracker));

        // A log created after the deletion counts again.
        Append(LocalPath(now.AddMinutes(1)), Header("Pilot") + Jump(7, "J7-BDX"));
        await WaitAsync(() => SystemOf(tracker) == "J7-BDX");
        await tracker.StopAsync();
        await mining.StopAsync();
    }

    [Fact]
    public async Task DeletedLogWithoutAnOlderOne_EndsTheMiningSession()
    {
        var path = GamePath(DateTime.UtcNow);
        Append(path, Header("Pilot") + Mined(0, 15));
        using var mining = new GameLogMiningTracker(OnlyWatcher);
        var published = 0;
        mining.SnapshotUpdated += (_, snapshot) => { if (snapshot.Count == 0) Interlocked.Increment(ref published); };
        await StartAsync(mining);
        await WaitAsync(() => MinedBy(mining) == 15);

        File.Delete(path);
        await WaitAsync(() => mining.Snapshot.Count == 0 && Volatile.Read(ref published) > 0);
        await mining.StopAsync();
    }

    [Fact]
    public async Task RewrittenLog_ReplacesTheTotals()
    {
        var path = GamePath(DateTime.UtcNow);
        Append(path, Header("Pilot") + Mined(0, 15) + Mined(1, 20));
        using var mining = new GameLogMiningTracker(WithoutWatcher);
        await StartAsync(mining);
        await WaitAsync(() => MinedBy(mining) == 35);

        File.WriteAllText(path, Header("Pilot") + Mined(2, 7));
        await WaitAsync(() => MinedBy(mining) == 7);
        await mining.StopAsync();
    }

    [Fact]
    public async Task OnlyTheNewestLogOfEachCharacterIsRead_HoweverOld_AndOnlyOnce()
    {
        var old = DateTime.UtcNow.AddDays(-200);
        for (var character = 1; character <= 3; character++)
        {
            for (var day = 0; day < 20; day++)
            {
                var path = LocalPath(old.AddDays(day), character);
                Append(path, Header($"Pilot {character}") + Jump(day, $"SYS-{character}-{day}"));
                File.SetLastWriteTimeUtc(path, old.AddDays(day));
            }
        }

        using var tracker = new LocalChatLogTracker(WithoutWatcher);
        await StartAsync(tracker);
        await WaitAsync(() => tracker.Snapshot.Count == 3);
        await WaitAsync(() => tracker.Follower.ListingCount >= 4);
        Assert.Equal(["SYS-1-19", "SYS-2-19", "SYS-3-19"], tracker.Snapshot.OrderBy(p => p.Key).Select(p => p.Value.SolarSystemName));
        Assert.Equal(3, tracker.Follower.ReadCount);

        // An idle log that is written to after all is still noticed.
        Append(LocalPath(old.AddDays(19), 2), Jump(30, "BACK"));
        await WaitAsync(() => tracker.Snapshot[2].SolarSystemName == "BACK");
        Assert.Equal(4, tracker.Follower.ReadCount);
        await tracker.StopAsync();
    }

    [Fact]
    public async Task WithAWatcher_AnUnchangedFolderIsNeitherListedNorReadAgain()
    {
        Append(LocalPath(DateTime.UtcNow), Header("Pilot") + Jump(0, "GPLB-C"));
        using var tracker = new LocalChatLogTracker(new SessionLogTiming { FileCheckInterval = TimeSpan.FromMilliseconds(20) });
        await StartAsync(tracker);
        await WaitAsync(() => SystemOf(tracker) == "GPLB-C");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(1, tracker.Follower.ListingCount);
        // A late notification of the test's own write may cause one more read.
        Assert.InRange(tracker.Follower.ReadCount, 1, 2);
        await tracker.StopAsync();
    }

    [Fact]
    public async Task LockedLog_IsReportedOnceAndReadWhenItIsFree()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to open a locked file.");
        var path = GamePath(DateTime.UtcNow);
        Append(path, Header("Pilot") + Mined(0, 15));
        using var mining = new GameLogMiningTracker(WithoutWatcher);
        var failures = 0;
        mining.ReadFailed += (_, failure) => { if (failure.Path == path) Interlocked.Increment(ref failures); };
        await StartAsync(mining);
        await WaitAsync(() => MinedBy(mining) == 15);

        using (var locked = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None))
        {
            locked.Write(Encoding.UTF8.GetBytes(Mined(1, 20)));
            locked.Flush();
            await WaitAsync(() => Volatile.Read(ref failures) > 0);
            await SeenAsync(mining.Follower);
        }

        await WaitAsync(() => MinedBy(mining) == 35);
        Assert.Equal(1, failures);
        await mining.StopAsync();
    }

    [Fact]
    public async Task MissingFolder_IsNotTreatedAsDeletedLogs()
    {
        var folder = Path.Combine(_directory, "Gamelogs");
        Directory.CreateDirectory(folder);
        var path = GamePath(DateTime.UtcNow, folder);
        Append(path, Header("Pilot") + Mined(0, 15));
        using var mining = new GameLogMiningTracker(WithoutWatcher);
        await mining.StartAsync(folder, Lookback, TestContext.Current.CancellationToken);
        await WaitAsync(() => MinedBy(mining) == 15);

        Directory.Move(folder, folder + "-away");
        var listings = mining.Follower.ListingCount;
        await WaitAsync(() => mining.Follower.ListingCount > listings + 1);
        Assert.Equal(15, MinedBy(mining));

        Directory.Move(folder + "-away", folder);
        Append(path, Mined(1, 20));
        await WaitAsync(() => MinedBy(mining) == 35);
        await mining.StopAsync();
    }

    [Fact]
    public async Task FailingListener_DoesNotEndTracking()
    {
        var path = LocalPath(DateTime.UtcNow);
        Append(path, Header("Pilot") + Jump(0, "GPLB-C"));
        using var tracker = new LocalChatLogTracker(WithoutWatcher);
        tracker.SystemChanged += (_, change) =>
        {
            if (change.SolarSystemName == "GPLB-C") throw new InvalidOperationException("listener");
        };
        await StartAsync(tracker);
        await WaitAsync(() => SystemOf(tracker) == "GPLB-C");
        Append(path, Jump(1, "U104-3"));
        await WaitAsync(() => SystemOf(tracker) == "U104-3");
        await tracker.StopAsync();
    }

    private Task StartAsync(LocalChatLogTracker tracker) => tracker.StartAsync(_directory, Lookback, TestContext.Current.CancellationToken);
    private Task StartAsync(GameLogMiningTracker tracker) => tracker.StartAsync(_directory, Lookback, TestContext.Current.CancellationToken);

    private static string? SystemOf(LocalChatLogTracker tracker) => tracker.Snapshot.GetValueOrDefault(CharacterId)?.SolarSystemName;
    private static long? MinedBy(GameLogMiningTracker tracker) => tracker.Snapshot.GetValueOrDefault(CharacterId)?.Ores.Sum(o => o.MinedUnits);

    private static List<string> Systems(LocalChatLogTracker tracker)
    {
        var systems = new List<string>();
        tracker.SystemChanged += (_, change) => systems.Add(change.SolarSystemName);
        return systems;
    }

    private string LocalPath(DateTime session, int characterId = CharacterId) =>
        Path.Combine(_directory, $"Local_{session:yyyyMMdd_HHmmss}_{characterId}.txt");

    private string GamePath(DateTime session, string? folder = null) =>
        Path.Combine(folder ?? _directory, $"{session:yyyyMMdd_HHmmss}_{CharacterId}.txt");

    private static string Header(string listener) =>
        "------------------------------------------------------------\r\n" +
        $"  Listener:        {listener}\r\n" +
        "  Session started: 2026.06.06 03:35:31\r\n" +
        "------------------------------------------------------------\r\n";

    private static string Jump(int minute, string system) =>
        $"[ 2026.06.06 04:{minute:00}:00 ] EVE System > Channel changed to Local : {system}\r\n";

    private static string Mined(int minute, int units) =>
        $"[ 2026.06.06 04:{minute:00}:00 ] (mining) <color=0x77ffffff>You mined <font size=12><color=#ff8dc169>{units}" +
        "<color=0x77ffffff><font size=10> units of <color=0xffffffff><font size=12>Prismaticite\r\n";

    private static void Append(string path, string text) => Append(path, Encoding.UTF8.GetBytes(text));

    private static void Append(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        stream.Write(bytes);
    }

    /// <summary>Waits until everything written so far has been looked at.</summary>
    private static Task SeenAsync<TEvent>(SessionLogFollower<TEvent> follower)
    {
        var listings = follower.ListingCount;
        return WaitAsync(() => follower.ListingCount >= listings + 2);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var started = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - started > 10_000) throw new TimeoutException("Timed out waiting for the tracker.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
