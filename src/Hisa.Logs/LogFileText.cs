using System.Buffers;
using System.Text;

namespace Hisa.Logs;

/// <summary>Encoding of an EVE log file, detected once from the byte-order mark at offset 0.</summary>
public sealed class LogFileEncoding
{
    public static readonly LogFileEncoding Utf8NoBom = new(new UTF8Encoding(false), 0, false, false);
    public static readonly LogFileEncoding Utf8Bom = new(new UTF8Encoding(false), 3, false, false);
    public static readonly LogFileEncoding Utf16Le = new(new UnicodeEncoding(false, false), 2, true, false);
    public static readonly LogFileEncoding Utf16Be = new(new UnicodeEncoding(true, false), 2, true, true);

    private LogFileEncoding(Encoding encoding, int bomLength, bool isUtf16, bool bigEndian)
    {
        Encoding = encoding;
        BomLength = bomLength;
        IsUtf16 = isUtf16;
        BigEndian = bigEndian;
    }

    public Encoding Encoding { get; }
    public int BomLength { get; }
    public bool IsUtf16 { get; }
    public bool BigEndian { get; }

    public static LogFileEncoding FromHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 2 && header[0] == 0xFF && header[1] == 0xFE) return Utf16Le;
        if (header.Length >= 2 && header[0] == 0xFE && header[1] == 0xFF) return Utf16Be;
        if (header.Length >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF) return Utf8Bom;
        return Utf8NoBom;
    }
}

/// <summary>Reads complete lines from log files that are still being appended to.</summary>
public static class LogFileText
{
    private const int ChunkBytes = 64 * 1024;

    /// <summary>
    /// Reads the BOM at offset 0. Returns null while the file is too short to tell, so the caller
    /// can try again later instead of caching a guess.
    /// </summary>
    public static LogFileEncoding? TryDetectEncoding(Stream stream)
    {
        Span<byte> header = stackalloc byte[3];
        stream.Position = 0;
        var length = 0;
        while (length < header.Length)
        {
            var read = stream.Read(header[length..]);
            if (read == 0) break;
            length += read;
        }

        if (length < 2) return null;
        var detected = LogFileEncoding.FromHeader(header[..length]);
        // Two bytes that are not a UTF-16 BOM could still be the start of a UTF-8 BOM.
        return length < 3 && !detected.IsUtf16 ? null : detected;
    }

    /// <summary>Normalizes a stored offset so it never points into the BOM or mid code unit.</summary>
    public static long AlignOffset(long offset, LogFileEncoding encoding)
    {
        offset = Math.Max(offset, encoding.BomLength);
        if (encoding.IsUtf16 && offset % 2 != 0) offset++;
        return offset;
    }

    /// <summary>
    /// Reads every newline-terminated line from <paramref name="offset"/> up to <paramref name="endOffset"/>
    /// (or end of stream, capped at <paramref name="maxBytes"/>) and returns the offset just after the last
    /// complete line. An unterminated trailing line is left unread so the next call picks it up whole.
    /// </summary>
    public static long ReadCompleteLines(
        Stream stream, long offset, LogFileEncoding encoding, Action<string> onLine,
        long? endOffset = null, long maxBytes = long.MaxValue)
    {
        offset = AlignOffset(offset, encoding);
        var end = Math.Min(stream.Length, endOffset ?? stream.Length);
        if (maxBytes < long.MaxValue) end = Math.Min(end, offset + maxBytes);
        if (offset >= end) return offset;

        stream.Position = offset;
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        var consumed = offset;
        var carry = 0;
        var position = offset;
        try
        {
            while (position < end)
            {
                if (carry == buffer.Length)
                {
                    var larger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                    Buffer.BlockCopy(buffer, 0, larger, 0, carry);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }

                var toRead = (int)Math.Min(buffer.Length - carry, end - position);
                var read = stream.Read(buffer, carry, toRead);
                if (read == 0) break;
                var scanFrom = carry;
                var count = carry + read;
                position += read;

                var lineStart = EmitLines(buffer, scanFrom, count, encoding, onLine);
                consumed += lineStart;
                carry = count - lineStart;
                if (carry > 0 && lineStart > 0) Buffer.BlockCopy(buffer, lineStart, buffer, 0, carry);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return consumed;
    }

    private static int EmitLines(byte[] buffer, int scanFrom, int count, LogFileEncoding encoding, Action<string> onLine)
    {
        var lineStart = 0;
        if (encoding.IsUtf16)
        {
            // lineStart is always even, so code units sit at even buffer indexes.
            var i = scanFrom - (scanFrom & 1);
            var hi = encoding.BigEndian ? 0 : 1;
            var lo = encoding.BigEndian ? 1 : 0;
            for (; i + 1 < count; i += 2)
            {
                if (buffer[i + lo] != 10 || buffer[i + hi] != 0) continue;
                onLine(Decode(buffer, lineStart, i - lineStart, encoding.Encoding));
                lineStart = i + 2;
            }
        }
        else
        {
            var span = buffer.AsSpan(0, count);
            var i = scanFrom;
            while (i < count)
            {
                var found = span[i..].IndexOf((byte)10);
                if (found < 0) break;
                var newline = i + found;
                onLine(Decode(buffer, lineStart, newline - lineStart, encoding.Encoding));
                lineStart = newline + 1;
                i = lineStart;
            }
        }

        return lineStart;
    }

    private static string Decode(byte[] buffer, int start, int length, Encoding encoding)
    {
        var text = encoding.GetString(buffer, start, length);
        return text.Length > 0 && text[^1] == '\r' ? text[..^1] : text;
    }
}
