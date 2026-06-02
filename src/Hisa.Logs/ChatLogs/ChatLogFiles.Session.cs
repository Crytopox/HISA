using System.Globalization;

namespace Hisa.Logs.ChatLogs;

public static partial class ChatLogFiles
{
    /// <summary>
    /// Reads the session time in UTC from an EVE chat log name without querying file metadata.
    /// </summary>
    public static bool TryGetSession(string fileName, out string channel, out DateTime startedUtc)
    {
        channel = string.Empty;
        startedUtc = default;
        var name = fileName.AsSpan();
        if (!name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            return false;

        var stem = name[..^4];
        var accountSeparator = stem.LastIndexOf('_');
        // The timestamp occupies 15 characters between the channel and account separators.
        const int timestampLength = 15;
        var timestampStart = accountSeparator - timestampLength;
        if (timestampStart < 2 || accountSeparator == stem.Length - 1 ||
            stem[timestampStart - 1] != '_')
            return false;

        foreach (var character in stem[(accountSeparator + 1)..])
        {
            if (!char.IsDigit(character))
                return false;
        }

        var channelName = stem[..(timestampStart - 1)];
        if (channelName.Contains('\n') ||
            !DateTime.TryParseExact(stem.Slice(timestampStart, timestampLength), "yyyyMMdd'_'HHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out startedUtc))
            return false;

        channel = channelName.ToString();
        return true;
    }
}
