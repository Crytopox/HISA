using System.Text;
using Hisa.Logs.GameLogs;
using Hisa.Logs.LocalChatLogs;

namespace Hisa.Logs.Tests;

public sealed class LogFileTextTests
{
    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8bom")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    public void ReadCompleteLines_FromOffset_DecodesWithDetectedEncoding_AndKeepsPartialLine(string kind)
    {
        Encoding encoding = kind switch
        {
            "utf8" => new UTF8Encoding(false),
            "utf8bom" => new UTF8Encoding(true),
            "utf16le" => new UnicodeEncoding(false, true),
            _ => new UnicodeEncoding(true, true)
        };
        var bytes = new List<byte>(encoding.GetPreamble());
        bytes.AddRange(encoding.GetBytes("first line\r\nsecond Ünïcode\r\n"));
        var firstChunkLength = bytes.Count;
        bytes.AddRange(encoding.GetBytes("third"));
        using var stream = new MemoryStream(bytes.ToArray());

        var detected = LogFileText.TryDetectEncoding(stream);
        Assert.NotNull(detected);

        var lines = new List<string>();
        var offset = LogFileText.ReadCompleteLines(stream, 0, detected, lines.Add);
        Assert.Equal(["first line", "second Ünïcode"], lines);
        Assert.Equal(firstChunkLength, offset);

        // The rest of the partial line arrives later; reading from the saved offset gets it whole.
        bytes.AddRange(encoding.GetBytes(" line\r\n"));
        using var grown = new MemoryStream(bytes.ToArray());
        lines.Clear();
        offset = LogFileText.ReadCompleteLines(grown, offset, detected, lines.Add);
        Assert.Equal(["third line"], lines);
        Assert.Equal(bytes.Count, offset);
    }

    [Fact]
    public void ReadCompleteLines_HandlesLinesLongerThanOneChunk()
    {
        var longLine = new string('x', 200_000);
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(longLine + "\nend\n")).ToArray();
        using var stream = new MemoryStream(bytes);
        var lines = new List<string>();
        var offset = LogFileText.ReadCompleteLines(stream, 0, LogFileEncoding.Utf16Le, lines.Add);
        Assert.Equal([longLine, "end"], lines);
        Assert.Equal(bytes.Length, offset);
    }
}

public sealed class LogTrackerEncodingTests
{
    private static readonly Encoding Utf16LeWithBom = new UnicodeEncoding(false, true);
    private static readonly Encoding Utf16LeNoBom = new UnicodeEncoding(false, false);

    [Fact]
    public async Task LocalTracker_ReadsUtf16LeFile_AndAppendedLinesFromOffset()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "Local_20260606_033531_2114344545.txt");
            await File.WriteAllTextAsync(path, LocalLog("Utf Pilot", ("2026.06.06 03:35:34", "GPLB-C")), Utf16LeWithBom);

            using var tracker = new LocalChatLogTracker();
            await tracker.StartAsync(directory.FullName, TimeSpan.FromDays(3650));
            try
            {
                var initial = await WaitForAsync(() => tracker.Snapshot.GetValueOrDefault(2114344545));
                Assert.Equal("Utf Pilot", initial.CharacterName);
                Assert.Equal("GPLB-C", initial.SolarSystemName);

                Append(path, Utf16LeNoBom, LocalLine("2026.06.06 03:40:00", "U104-3") + "\r\n");
                var updated = await WaitForAsync(() =>
                    tracker.Snapshot.GetValueOrDefault(2114344545) is { SolarSystemName: "U104-3" } c ? c : null);
                Assert.Equal("Utf Pilot", updated.CharacterName);
            }
            finally
            {
                await tracker.StopAsync();
            }
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalTracker_KeepsPartialTrailingLine_UntilItIsComplete(bool utf16)
    {
        var encoding = utf16 ? Utf16LeWithBom : new UTF8Encoding(true);
        var appendEncoding = utf16 ? Utf16LeNoBom : new UTF8Encoding(false);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "Local_20260606_033531_2114344545.txt");
            await File.WriteAllTextAsync(path, LocalLog("Partial Pilot", ("2026.06.06 03:35:34", "GPLB-C")), encoding);

            using var tracker = new LocalChatLogTracker();
            await tracker.StartAsync(directory.FullName, TimeSpan.FromDays(3650));
            try
            {
                await WaitForAsync(() => tracker.Snapshot.GetValueOrDefault(2114344545));

                var line = LocalLine("2026.06.06 03:40:00", "J7-BDX");
                Append(path, appendEncoding, line[..^3]);
                await Task.Delay(700);
                Assert.Equal("GPLB-C", tracker.Snapshot[2114344545].SolarSystemName);

                Append(path, appendEncoding, line[^3..] + "\r\n");
                var updated = await WaitForAsync(() =>
                    tracker.Snapshot.GetValueOrDefault(2114344545) is { SolarSystemName: not "GPLB-C" } c ? c : null);
                Assert.Equal("J7-BDX", updated.SolarSystemName);
            }
            finally
            {
                await tracker.StopAsync();
            }
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task MiningTracker_ReadsUtf16LeFile_AndAppendedLinesFromOffset()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "20260609_034500_2114344545.txt");
            await File.WriteAllTextAsync(path, GameLog("Utf Miner", MiningLine("2026.06.09 03:47:46", 15)), Utf16LeWithBom);

            using var tracker = new GameLogMiningTracker();
            await tracker.StartAsync(directory.FullName, TimeSpan.FromDays(3650));
            try
            {
                var initial = await WaitForAsync(() => tracker.Snapshot.GetValueOrDefault(2114344545));
                Assert.Equal("Utf Miner", initial.CharacterName);
                Assert.Equal(15, initial.Ores.Single().MinedUnits);

                Append(path, Utf16LeNoBom, MiningLine("2026.06.09 03:48:46", 20) + "\r\n");
                var updated = await WaitForAsync(() =>
                    tracker.Snapshot.GetValueOrDefault(2114344545) is { } s && s.Ores.Single().MinedUnits == 35 ? s : null);
                Assert.Equal("Prismaticite", updated.Ores.Single().OreName);
            }
            finally
            {
                await tracker.StopAsync();
            }
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MiningTracker_KeepsPartialTrailingLine_UntilItIsComplete(bool utf16)
    {
        var encoding = utf16 ? Utf16LeWithBom : new UTF8Encoding(true);
        var appendEncoding = utf16 ? Utf16LeNoBom : new UTF8Encoding(false);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "20260609_034500_2114344545.txt");
            await File.WriteAllTextAsync(path, GameLog("Partial Miner", MiningLine("2026.06.09 03:47:46", 15)), encoding);

            using var tracker = new GameLogMiningTracker();
            await tracker.StartAsync(directory.FullName, TimeSpan.FromDays(3650));
            try
            {
                await WaitForAsync(() => tracker.Snapshot.GetValueOrDefault(2114344545));

                var line = MiningLine("2026.06.09 03:48:46", 20);
                Append(path, appendEncoding, line[..^6]);
                await Task.Delay(700);
                Assert.Equal(15, tracker.Snapshot[2114344545].Ores.Single().MinedUnits);

                Append(path, appendEncoding, line[^6..] + "\r\n");
                var updated = await WaitForAsync(() =>
                    tracker.Snapshot.GetValueOrDefault(2114344545) is { } s && s.Ores.Sum(o => o.MinedUnits) != 15 ? s : null);
                Assert.Equal(35, updated.Ores.Single().MinedUnits);
                Assert.Equal("Prismaticite", updated.Ores.Single().OreName);
            }
            finally
            {
                await tracker.StopAsync();
            }
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static void Append(string path, Encoding encoding, string text)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        var bytes = encoding.GetBytes(text);
        stream.Write(bytes);
    }

    private static string LocalLine(string timestamp, string system) =>
        $"[ {timestamp} ] EVE System > Channel changed to Local : {system}";

    private static string LocalLog(string listener, params (string Timestamp, string System)[] changes) =>
        string.Join("\r\n", new[]
        {
            "------------------------------------------------------------",
            $"  Listener:        {listener}",
            "  Session started: 2026.06.06 03:35:31",
            "------------------------------------------------------------"
        }.Concat(changes.Select(c => LocalLine(c.Timestamp, c.System)))) + "\r\n";

    private static string MiningLine(string timestamp, int units) =>
        $"[ {timestamp} ] (mining) <color=0x77ffffff>You mined <font size=12><color=#ff8dc169>{units}<color=0x77ffffff><font size=10> units of <color=0xffffffff><font size=12>Prismaticite";

    private static string GameLog(string listener, params string[] lines) =>
        string.Join("\r\n", new[]
        {
            "------------------------------------------------------------",
            "  Gamelog",
            $"  Listener: {listener}",
            "  Session Started: 2026.06.09 03:45:00",
            "------------------------------------------------------------"
        }.Concat(lines)) + "\r\n";

    private static async Task<T> WaitForAsync<T>(Func<T?> probe) where T : class
    {
        var started = DateTime.UtcNow;
        while (DateTime.UtcNow - started < TimeSpan.FromSeconds(5))
        {
            if (probe() is { } result) return result;
            await Task.Delay(50);
        }

        throw new TimeoutException("Timed out waiting for tracker state.");
    }
}
