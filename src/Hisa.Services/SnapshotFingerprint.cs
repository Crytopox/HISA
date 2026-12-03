using System.Security.Cryptography;
using System.Text.Json;

namespace Hisa.Services;

/// <summary>
/// Content fingerprint for polled snapshots, used to skip publishing (and the expensive
/// downstream map refresh) when a poll returned the same data as last time.
/// </summary>
internal static class SnapshotFingerprint
{
    public static byte[] Compute(object? payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        return SHA256.HashData(bytes);
    }

    /// <summary>
    /// Returns true when <paramref name="payload"/> differs from the previous fingerprint,
    /// and stores the new fingerprint in <paramref name="previous"/>.
    /// </summary>
    public static bool Update(ref byte[]? previous, object? payload)
    {
        var next = Compute(payload);
        if (previous is not null && previous.AsSpan().SequenceEqual(next))
        {
            return false;
        }

        previous = next;
        return true;
    }
}
