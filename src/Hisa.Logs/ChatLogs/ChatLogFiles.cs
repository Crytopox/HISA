using System.Text.RegularExpressions;

namespace Hisa.Logs.ChatLogs;

public static partial class ChatLogFiles
{
    private const int MaxBytesPerRead = 512 * 1024;
    private static readonly Regex FileName = new(@"^(?<channel>.+)_\d{8}_\d{6}_\d+\.txt$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static string? ChannelFromPath(string path)
    {
        var match = FileName.Match(Path.GetFileName(path));
        return match.Success ? match.Groups["channel"].Value : null;
    }

    public static Task<(IReadOnlyList<string> Lines, long Offset)> ReadCompleteChannelLinesAsync(
        FileStream stream, long offset, CancellationToken cancellationToken, long? endOffset = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A file shorter than its BOM is decoded as UTF-8; it has no complete line yet either way.
        var encoding = LogFileText.TryDetectEncoding(stream) ?? LogFileEncoding.Utf8NoBom;
        var lines = new List<string>();
        var next = LogFileText.ReadCompleteLines(stream, offset, encoding, lines.Add, endOffset, MaxBytesPerRead);
        return Task.FromResult<(IReadOnlyList<string>, long)>((lines, next));
    }
}
