using System.Text.RegularExpressions;

namespace Hisa.Core.Models;

public enum BeehiveState { Unknown, Green, Blue, Yellow, Red, ThreatsIncoming, NoNewBeacons, Offline, SpoolingUp }

/// <summary>Offsets refer to the original subject, before line breaks are collapsed.</summary>
public readonly partial record struct BeehiveStatus(BeehiveState State, int Start, int Length)
{
    public string Label => State switch
    {
        BeehiveState.ThreatsIncoming => "Threats incoming",
        BeehiveState.NoNewBeacons => "No new beacons",
        BeehiveState.SpoolingUp => "Spooling up",
        _ => State.ToString()
    };

    // Anchor to a field at the start of a line. Prose and links elsewhere in the
    // topic can contain color names (notably the Red Loot buyback link).
    [GeneratedRegex(@"^[\s*#_>\[\-•]*(?<field>[a-z]{5,7})[\s:*_=–—\-\[\]：]+(?<value>[a-z]+(?:[\s_-]+[a-z]+){0,2})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Field();

    [GeneratedRegex(@"^[\s*#_>•-]*(?<phrase>Beehive\s+is\s+OFFLINE)(?=[.!*\s]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Offline();

    public static BeehiveStatus Parse(string? topic)
    {
        if (string.IsNullOrWhiteSpace(topic)) return default;
        BeehiveStatus result = default;
        var offset = 0;
        foreach (var line in topic.Split(['\r', '\n']))
        {
            var match = Field().Match(line);
            BeehiveStatus candidate;
            if (match.Success && CloseTo(match.Groups["field"].Value.ToLowerInvariant(), "status"))
            {
                var value = match.Groups["value"];
                var start = match.Groups["field"].Index;
                candidate = ReadValue(line, start, value, offset);
                if (candidate.State == BeehiveState.Unknown) return default;
            }
            else
            {
                var phrase = Offline().Match(line).Groups["phrase"];
                candidate = phrase.Success ? new(BeehiveState.Offline, offset + phrase.Index, phrase.Length) : default;
            }
            if (candidate.State != BeehiveState.Unknown)
            {
                if (result.State != BeehiveState.Unknown && result.State != candidate.State) return default;
                if (result.State == BeehiveState.Unknown) result = candidate;
            }
            offset += line.Length + 1;
        }
        return result;
    }

    private static BeehiveStatus ReadValue(string line, int start, Group value, int offset)
    {
        // Try the longest phrase first so internal hyphens in NO-NEW-BEACONS
        // remain part of the status. Only a delimiter may introduce a note.
        const string separators = "-–—|:：;,.!([";
        var end = value.Index + value.Length;
        while (end > value.Index)
        {
            var state = Identify(line[value.Index..end]);
            if (state != BeehiveState.Unknown)
            {
                var tail = line.AsSpan(end).TrimStart(" \t\u00a0*_]#");
                if (!tail.IsEmpty)
                {
                    if (!separators.Contains(tail[0])) return default;
                    var note = tail.TrimStart(separators).Trim();
                    if (note.Length <= 32 && Identify(note.ToString()) != BeehiveState.Unknown)
                        return default; // e.g. Green - Red
                }
                return new(state, offset + start, end - start);
            }
            while (end > value.Index && char.IsLetter(line[end - 1])) end--;
            while (end > value.Index && !char.IsLetter(line[end - 1])) end--;
        }
        return default;
    }

    private static BeehiveState Identify(string value)
    {
        var code = string.Concat(value.Where(char.IsLetter)).ToLowerInvariant();
        return code switch
        {
            "green" => BeehiveState.Green,
            "blue" => BeehiveState.Blue,
            "yellow" => BeehiveState.Yellow,
            "red" => BeehiveState.Red,
            "offline" => BeehiveState.Offline,
            _ when CloseTo(code, "spoolingup") => BeehiveState.SpoolingUp,
            _ when CloseTo(code, "threatsincoming") => BeehiveState.ThreatsIncoming,
            _ when CloseTo(code, "nonewbeacons") => BeehiveState.NoNewBeacons,
            _ => BeehiveState.Unknown
        };
    }

    // Allow one insertion, deletion, substitution or adjacent swap in the label
    // and long phrases only. Short color codes must be spelled exactly.
    private static bool CloseTo(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        while (!a.IsEmpty && !b.IsEmpty && a[0] == b[0])
        {
            a = a[1..];
            b = b[1..];
        }
        if (a.IsEmpty || b.IsEmpty) return true;
        if (a.Length > b.Length) return a[1..].SequenceEqual(b);
        if (b.Length > a.Length) return a.SequenceEqual(b[1..]);
        return a[1..].SequenceEqual(b[1..]) ||
            a.Length >= 2 && a[0] == b[1] && a[1] == b[0] && a[2..].SequenceEqual(b[2..]);
    }
}
