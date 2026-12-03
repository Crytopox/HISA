using System.Globalization;
using System.Text.RegularExpressions;
using Hisa.Core.Models;

namespace Hisa.Logs.IntelChatLogs;

/// <summary>
/// Reads one intel chat line into systems, pilots, ships with counts and a hostile count.
/// <para>
/// The EVE client joins things dragged into chat (local members, ships, systems) with two
/// spaces, and ends ship and system links with <c>*</c>; typed text uses single spaces. The
/// parser splits on those double spaces first, so each linked item stays one segment.
/// </para>
/// <para>
/// Parsing has two phases. <see cref="Parse"/> needs no network: it finds systems, ships,
/// counts and the name candidates to check with ESI, and guesses pilots from name shape.
/// <see cref="Interpret(IntelParseResult, IEnumerable{string})"/> then redoes the line with
/// the names ESI confirmed, so a confirmed pilot such as "Golem 2" is not read as two Golems.
/// </para>
/// </summary>
public sealed partial class IntelChatMessageParser
{
    private const int MaxQuantity = 999;
    private const int MaxExpandedShips = 500;
    private const int MaxNameWords = 3;
    private const int MaxCandidates = 64;
    private const int MaxShipPhraseWords = 5;

    private static readonly Regex SegmentSplitRegex = BuildSegmentSplitRegex();
    private static readonly Regex TokenRegex = BuildTokenRegex();

    private static readonly IReadOnlyDictionary<string, int> CountWords = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = 1,
        ["an"] = 1,
        ["one"] = 1,
        ["two"] = 2,
        ["three"] = 3,
        ["four"] = 4,
        ["five"] = 5,
        ["both"] = 2
    };

    // "clr", "clear" and the same with a Cyrillic "с", matched as whole tokens so "clear." counts.
    private static readonly HashSet<string> ClearWords = new(StringComparer.OrdinalIgnoreCase) { "clr", "clear", "сlr", "сlear" };

    private readonly Dictionary<string, string> _systemNameByKey;
    private readonly IReadOnlyDictionary<string, IntelShipClass> _shipClassByName;
    private readonly Dictionary<string, string> _shipAliases;

    public IntelChatMessageParser(
        IReadOnlyDictionary<string, long> systemIdByName,
        IReadOnlyDictionary<string, IntelShipClass>? shipClassByName = null,
        IReadOnlyDictionary<string, string>? shipAliases = null)
    {
        _systemNameByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in systemIdByName.Keys)
        {
            _systemNameByKey.TryAdd(name, name);
        }

        _shipClassByName = shipClassByName ?? new Dictionary<string, IntelShipClass>(StringComparer.OrdinalIgnoreCase);
        _shipAliases = new Dictionary<string, string>(IntelShipAliases.Default, StringComparer.OrdinalIgnoreCase);
        if (shipAliases is not null)
        {
            foreach (var pair in shipAliases)
            {
                _shipAliases[pair.Key] = pair.Value;
            }
        }
    }

    /// <summary>First pass, without network: pilots are guessed from name shape.</summary>
    public IntelParseResult Parse(string messageText) => Analyze(messageText, confirmedCharacterNames: null);

    /// <summary>Final pass: only names ESI confirmed become pilots.</summary>
    public IntelParseResult Interpret(IntelParseResult preliminary, IEnumerable<string> confirmedCharacterNames) =>
        Analyze(preliminary.MessageText, confirmedCharacterNames);

    /// <summary>Final pass from raw text, for callers that have not run <see cref="Parse"/>.</summary>
    public IntelParseResult Interpret(string messageText, IEnumerable<string> confirmedCharacterNames) =>
        Analyze(messageText, confirmedCharacterNames);

    private IntelParseResult Analyze(string? messageText, IEnumerable<string>? confirmedCharacterNames)
    {
        var message = (messageText ?? string.Empty).Trim();
        var lower = $" {message.ToLowerInvariant()} ";
        var tokens = Tokenize(message, out var segmentCount);

        var systems = MarkSystems(tokens);
        MarkQuantities(tokens);

        var isQuery = IsQueryOrAdvert(message, tokens);
        var isClear = !isQuery && (IsClear(lower) || tokens.Any(t => t.Kind == TokenKind.Word && ClearWords.Contains(t.Text)));
        var alerts = DetectAlerts(lower);
        if (isClear)
        {
            alerts.Add(IntelAlertType.Clear);
        }

        // "Caracal Navy Issue" is always a ship: claim multi-word hulls before names.
        var multiWordShips = MarkShips(tokens, minimumWords: 2);
        var candidates = isClear ? [] : BuildNameCandidates(tokens);

        List<PilotSpan> pilots;
        if (isClear)
        {
            pilots = [];
        }
        else if (confirmedCharacterNames is not null)
        {
            pilots = MarkConfirmedPilots(tokens, confirmedCharacterNames);
        }
        else
        {
            pilots = MarkGuessedPilots(tokens, segmentCount);
        }

        var ships = multiWordShips.Concat(MarkShips(tokens, minimumWords: 1)).OrderBy(x => x.Start).ToList();
        var pilotShips = PairPilotShips(tokens, pilots, ships);
        AssignShipCounts(tokens, ships, guessedPilots: confirmedCharacterNames is null);

        var pilotNames = pilots.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var (hostileCount, explicitCount) = isClear
            ? (0, 0)
            : ComputeHostileCount(tokens, pilotNames.Count, ships);

        var shipNames = new List<string>();
        var shipClasses = new List<IntelShipClass>();
        foreach (var ship in ships)
        {
            for (var c = 0; c < ship.Count && shipNames.Count < MaxExpandedShips; c++)
            {
                shipNames.Add(ship.Name);
                shipClasses.Add(ship.Class);
            }
        }

        return new IntelParseResult
        {
            MessageText = message,
            Systems = systems,
            ShipClasses = shipClasses,
            ShipNames = shipNames,
            Alerts = alerts.ToList(),
            IsClear = isClear,
            IsQuery = isQuery,
            HostileCount = hostileCount,
            ExplicitHostileCount = explicitCount,
            HostileNames = pilotNames,
            HostileNameCandidates = candidates,
            PilotShips = pilotShips
        };
    }

    // ---------------------------------------------------------------- tokens

    private enum TokenKind
    {
        Word,
        Paren,
        Separator,
        Plus
    }

    private enum QuantityKind
    {
        None,
        Number,
        Plus,
        Total,
        XPrefix,
        XSuffix,
        Range
    }

    private enum TokenRole
    {
        None,
        System,
        Pilot,
        Ship,
        ShipCount,
        Consumed
    }

    private sealed class Token
    {
        public required string Text { get; init; }
        public required TokenKind Kind { get; init; }
        public int Segment { get; init; }
        public bool Star { get; init; }
        public QuantityKind Quantity { get; set; }
        public int Value { get; set; }
        public int WordCount { get; set; }
        public TokenRole Role { get; set; }
        public string? Canonical { get; set; }
    }

    private sealed class ShipItem
    {
        public required int Start { get; init; }
        public required int End { get; init; }
        public required string Name { get; init; }
        public required IntelShipClass Class { get; init; }
        public int Count { get; set; } = 1;
        public bool HasCount { get; set; }
        public bool CountIsRelative { get; set; }
        public bool Paired { get; set; }
    }

    private sealed record PilotSpan(int Start, int End, string Name);

    private static List<Token> Tokenize(string message, out int segmentCount)
    {
        var tokens = new List<Token>();
        segmentCount = 0;
        foreach (var rawSegment in SegmentSplitRegex.Split(message))
        {
            var segment = rawSegment.Trim();
            if (segment.Length == 0)
            {
                continue;
            }

            var added = false;
            foreach (Match match in TokenRegex.Matches(segment))
            {
                var token = CreateToken(match, segmentCount);
                if (token is not null)
                {
                    tokens.Add(token);
                    added = true;
                }
            }

            if (added)
            {
                segmentCount++;
            }
        }

        return tokens;
    }

    private static Token? CreateToken(Match match, int segment)
    {
        if (match.Groups["paren"].Success)
        {
            var inner = match.Value[1..^1].Trim().TrimEnd('*').Trim();
            if (inner.Length == 0)
            {
                return null;
            }

            var paren = new Token { Text = inner, Kind = TokenKind.Paren, Segment = segment };
            if (TryParseXCount(inner, out var parenCount))
            {
                paren.Quantity = QuantityKind.XSuffix;
                paren.Value = parenCount;
            }

            return paren;
        }

        if (match.Groups["relpost"].Success || match.Groups["rel"].Success)
        {
            var compact = match.Value.Replace(" ", string.Empty);
            var isTotal = compact.Contains('=');
            var digits = compact.Trim('+', '=');
            if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                return null;
            }

            return new Token
            {
                Text = compact,
                Kind = TokenKind.Word,
                Segment = segment,
                Quantity = isTotal ? QuantityKind.Total : QuantityKind.Plus,
                Value = Math.Min(value, MaxQuantity)
            };
        }

        if (match.Groups["sep"].Success)
        {
            return new Token { Text = match.Value, Kind = TokenKind.Separator, Segment = segment };
        }

        if (match.Groups["plus"].Success)
        {
            return new Token { Text = "+", Kind = TokenKind.Plus, Segment = segment };
        }

        var text = match.Value;
        var star = false;
        if (text.EndsWith('*'))
        {
            star = true;
            text = text.TrimEnd('*');
        }

        text = text.TrimEnd('.', ':', '-', '_', '\'');
        if (text.Length == 0)
        {
            return null;
        }

        return new Token { Text = text, Kind = TokenKind.Word, Segment = segment, Star = star };
    }

    private static bool TryParseXCount(string text, out int value)
    {
        value = 0;
        var t = text.Trim();
        string digits;
        if (t.Length > 1 && (t[0] == 'x' || t[0] == 'X'))
        {
            digits = t[1..];
        }
        else if (t.Length > 1 && (t[^1] == 'x' || t[^1] == 'X'))
        {
            digits = t[..^1];
        }
        else
        {
            return false;
        }

        if (digits.Length is 0 or > 4 || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        value = Math.Min(value, MaxQuantity);
        return value > 0;
    }

    private HashSet<string> MarkSystems(List<Token> tokens)
    {
        var systems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind != TokenKind.Word || token.Quantity != QuantityKind.None || token.Text.Length < 3)
            {
                continue;
            }

            if (!_systemNameByKey.TryGetValue(token.Text, out var canonical))
            {
                continue;
            }

            token.Role = TokenRole.System;
            token.Canonical = canonical;
            systems.Add(canonical);

            // "GPLB-C Solar System" is how the client pastes a location link.
            if (i + 2 < tokens.Count &&
                tokens[i + 1].Text.Equals("Solar", StringComparison.OrdinalIgnoreCase) &&
                tokens[i + 2].Text.Equals("System", StringComparison.OrdinalIgnoreCase))
            {
                tokens[i + 1].Role = TokenRole.Consumed;
                tokens[i + 2].Role = TokenRole.Consumed;
            }
        }

        return systems;
    }

    private static void MarkQuantities(List<Token> tokens)
    {
        foreach (var token in tokens)
        {
            if (token.Kind != TokenKind.Word || token.Role != TokenRole.None || token.Quantity != QuantityKind.None)
            {
                continue;
            }

            var text = token.Text;
            if (CountWords.TryGetValue(text, out var wordCount))
            {
                token.WordCount = wordCount;
                continue;
            }

            // "10ish", "~10": an approximate count is still a count.
            var digitsOnly = text.EndsWith("ish", StringComparison.OrdinalIgnoreCase) ? text[..^3] : text.TrimStart('~');
            if (digitsOnly.Length is > 0 and <= 4 && digitsOnly.All(char.IsAsciiDigit))
            {
                var value = int.Parse(digitsOnly, CultureInfo.InvariantCulture);
                if (value > 0)
                {
                    token.Quantity = QuantityKind.Number;
                    token.Value = Math.Min(value, MaxQuantity);
                }

                continue;
            }

            if (TryParseXCount(text, out var xValue))
            {
                token.Quantity = text[0] is 'x' or 'X' ? QuantityKind.XSuffix : QuantityKind.XPrefix;
                token.Value = xValue;
                continue;
            }

            var dash = text.IndexOf('-');
            if (dash > 0 && dash < text.Length - 1 &&
                text[..dash].Length <= 3 && text[(dash + 1)..].Length <= 3 &&
                text[..dash].All(char.IsAsciiDigit) && text[(dash + 1)..].All(char.IsAsciiDigit))
            {
                var low = int.Parse(text[..dash], CultureInfo.InvariantCulture);
                var high = int.Parse(text[(dash + 1)..], CultureInfo.InvariantCulture);
                if (high > low && low > 0)
                {
                    token.Quantity = QuantityKind.Range;
                    token.Value = Math.Min(high, MaxQuantity);
                }
            }
        }
    }

    // ---------------------------------------------------------------- pilots

    private List<PilotSpan> MarkConfirmedPilots(List<Token> tokens, IEnumerable<string> confirmedCharacterNames)
    {
        var confirmed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in confirmedCharacterNames)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                confirmed.TryAdd(name.Trim(), name.Trim());
            }
        }

        var pilots = new List<PilotSpan>();
        if (confirmed.Count == 0)
        {
            return pilots;
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            if (!IsNameSpanToken(tokens[i]))
            {
                continue;
            }

            for (var len = Math.Min(MaxNameWords, tokens.Count - i); len >= 1; len--)
            {
                if (!IsNameSpan(tokens, i, len))
                {
                    continue;
                }

                var name = JoinTokens(tokens, i, len);
                if (!confirmed.TryGetValue(name, out var canonical))
                {
                    continue;
                }

                // A lone word that is also a hull ("Nyx") is the ship unless the report
                // ties a ship to it: "Nyx (Sabre)" or "Nyx  Sabre*".
                if (len == 1 && IsShipWord(tokens[i].Text) && !HasShipAfter(tokens, i))
                {
                    continue;
                }

                for (var j = i; j < i + len; j++)
                {
                    tokens[j].Role = TokenRole.Pilot;
                }

                pilots.Add(new PilotSpan(i, i + len - 1, canonical));
                i += len - 1;
                break;
            }
        }

        return pilots;
    }

    private List<PilotSpan> MarkGuessedPilots(List<Token> tokens, int segmentCount)
    {
        var pilots = new List<PilotSpan>();
        var chatterSegments = tokens.GroupBy(t => t.Segment).Where(IsChatterSegment).Select(g => g.Key).ToHashSet();

        // Several linked segments: a segment made only of name-shaped words is one pilot.
        if (segmentCount >= 2)
        {
            foreach (var group in tokens.Select((t, i) => (Token: t, Index: i)).GroupBy(x => x.Token.Segment))
            {
                var items = group.ToList();
                if (items.Count is 0 or > MaxNameWords)
                {
                    continue;
                }

                // A hull word may start a pilot's name ("Nado Toralen"), but "Pilot Sabre" is a pilot and a ship.
                var all = items.All(x =>
                    IsNameSpanToken(x.Token) &&
                    !IsLowercaseStopWord(x.Token.Text)) &&
                    !IsShipWord(items[^1].Token.Text);
                if (!all || items.All(x => x.Token.Quantity == QuantityKind.Number) ||
                    (items.Count == 1 && !LooksLikeCharacterWord(items[0].Token.Text, allowLowercase: true)))
                {
                    continue;
                }

                var start = items[0].Index;
                var end = items[^1].Index;
                if (IsShipPhrase(JoinTokens(tokens, start, end - start + 1)))
                {
                    continue;
                }

                foreach (var item in items)
                {
                    item.Token.Role = TokenRole.Pilot;
                }

                pilots.Add(new PilotSpan(start, end, JoinTokens(tokens, start, end - start + 1)));
            }
        }

        // Typed text: capitalised first/last-name pairs, then single capitalised words.
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Role != TokenRole.None || chatterSegments.Contains(token.Segment) || !IsNameSpanToken(token) ||
                IsShipWord(token.Text) || !LooksLikeCharacterWord(token.Text, allowLowercase: false))
            {
                continue;
            }

            if (i + 1 < tokens.Count && tokens[i + 1].Segment == token.Segment &&
                tokens[i + 1].Role == TokenRole.None && IsNameSpanToken(tokens[i + 1]) &&
                !IsShipWord(tokens[i + 1].Text) && LooksLikeCharacterWord(tokens[i + 1].Text, allowLowercase: false))
            {
                token.Role = TokenRole.Pilot;
                tokens[i + 1].Role = TokenRole.Pilot;
                pilots.Add(new PilotSpan(i, i + 1, $"{token.Text} {tokens[i + 1].Text}"));
                i++;
                continue;
            }

            token.Role = TokenRole.Pilot;
            pilots.Add(new PilotSpan(i, i, token.Text));
        }

        return pilots.OrderBy(p => p.Start).ToList();
    }

    private List<string> BuildNameCandidates(List<Token> tokens)
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var chatterSegments = tokens
            .GroupBy(t => t.Segment)
            .Where(IsChatterSegment)
            .Select(g => g.Key)
            .ToHashSet();

        for (var i = 0; i < tokens.Count && candidates.Count < MaxCandidates; i++)
        {
            if (chatterSegments.Contains(tokens[i].Segment) || !IsCandidateToken(tokens[i]))
            {
                continue;
            }

            for (var len = 1; len <= MaxNameWords && i + len <= tokens.Count; len++)
            {
                var last = tokens[i + len - 1];
                if (last.Segment != tokens[i].Segment || !IsCandidateToken(last))
                {
                    break;
                }

                if (!IsAcceptableCandidate(tokens, i, len))
                {
                    continue;
                }

                var name = JoinTokens(tokens, i, len);
                if (seen.Add(name))
                {
                    candidates.Add(name);
                }
            }
        }

        return candidates;
    }

    private bool IsAcceptableCandidate(List<Token> tokens, int start, int len)
    {
        var first = tokens[start];
        if (len == 1)
        {
            var text = first.Text;
            if (text.Length < 3 || IntelVocabulary.IsStopWord(text) || first.Quantity != QuantityKind.None ||
                LooksLikeWormholeSignature(text) || text.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Short all-caps words are callouts ("NV", "FWC"), not pilots.
            if (text.Length <= 3 && text.All(c => !char.IsLetter(c) || char.IsUpper(c)) && !text.Any(char.IsDigit))
            {
                return false;
            }

            return !IsShipWord(text) || HasShipAfter(tokens, start);
        }

        var name = JoinTokens(tokens, start, len);
        if (IsShipPhrase(name) || first.Quantity != QuantityKind.None)
        {
            return false;
        }

        // A number makes a span worth asking about ("Golem 2", "Bad Santa 13").
        var allNoise = true;
        for (var j = start; j < start + len; j++)
        {
            var text = tokens[j].Text;
            if (tokens[j].Quantity != QuantityKind.None || (!IntelVocabulary.IsStopWord(text) && !IsShipWord(text)))
            {
                allNoise = false;
                break;
            }
        }

        return !allNoise;
    }

    private static bool IsChatterSegment(IGrouping<int, Token> segment)
    {
        var words = segment
            .Where(t => t.Kind == TokenKind.Word && t.Role is TokenRole.None or TokenRole.System && t.Quantity == QuantityKind.None)
            .ToList();
        if (words.Count < 4)
        {
            return false;
        }

        var common = words.Count(w => w.Role == TokenRole.None && IntelVocabulary.IsStopWord(w.Text));
        return common * 2 > words.Count;
    }

    private static bool IsCandidateToken(Token token) =>
        token.Kind == TokenKind.Word &&
        token.Role is TokenRole.None &&
        !token.Star &&
        token.Quantity is QuantityKind.None or QuantityKind.Number &&
        IsNameChars(token.Text) &&
        !IsLowercaseStopWord(token.Text) &&
        !IsBareXCountToken(token.Text);

    private static bool IsNameSpanToken(Token token) =>
        token.Kind == TokenKind.Word &&
        token.Role == TokenRole.None &&
        !token.Star &&
        token.Quantity is QuantityKind.None or QuantityKind.Number &&
        IsNameChars(token.Text);

    private static bool IsNameSpan(List<Token> tokens, int start, int len)
    {
        for (var j = start; j < start + len; j++)
        {
            if (tokens[j].Segment != tokens[start].Segment || !IsNameSpanToken(tokens[j]))
            {
                return false;
            }
        }

        return len > 1 || tokens[start].Quantity == QuantityKind.None;
    }

    private static bool IsNameChars(string text) =>
        text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '\'' or '-');

    /// <summary>A stop word written as a callout ("nv", "NV"), as opposed to Title-case inside a name ("I Forgot Who").</summary>
    private static bool IsLowercaseStopWord(string text) =>
        IntelVocabulary.IsStopWord(text) && (!char.IsUpper(text[0]) || (text.Length > 1 && text.All(c => !char.IsLetter(c) || char.IsUpper(c))));

    private static bool LooksLikeCharacterWord(string token, bool allowLowercase)
    {
        if (token.Length < 3 || IntelVocabulary.IsStopWord(token) || !char.IsAsciiLetter(token[0]))
        {
            return false;
        }

        if (!allowLowercase && !char.IsUpper(token[0]))
        {
            return false;
        }

        if (!allowLowercase && token.Skip(1).Any(c => !(char.IsLetter(c) || c is '\'' or '-')))
        {
            return false;
        }

        // Short all-uppercase tokens ("FWC") and short dashed ones ("C-J") are callouts or
        // system shorthand, not pilot names.
        return !(token.Length <= 5 && (token.All(char.IsUpper) || token.Contains('-')));
    }

    private static bool LooksLikeWormholeSignature(string token) =>
        WormholeSignatureRegex().IsMatch(token);

    private static bool IsBareXCountToken(string token) => TryParseXCount(token, out _);

    // ---------------------------------------------------------------- ships

    private List<ShipItem> MarkShips(List<Token> tokens, int minimumWords)
    {
        var ships = new List<ShipItem>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Role != TokenRole.None)
            {
                continue;
            }

            if (token.Kind == TokenKind.Paren)
            {
                if (minimumWords == 1 && token.Quantity == QuantityKind.None && TryResolveShip(token.Text, out var parenName, out var parenClass))
                {
                    token.Role = TokenRole.Ship;
                    ships.Add(new ShipItem { Start = i, End = i, Name = parenName, Class = parenClass });
                }

                continue;
            }

            if (token.Kind != TokenKind.Word || token.Quantity != QuantityKind.None || token.WordCount > 0 && !IsShipWord(token.Text))
            {
                continue;
            }

            if (!TryMatchShipAt(tokens, i, out var len, out var name, out var shipClass) || len < minimumWords)
            {
                continue;
            }

            for (var j = i; j < i + len; j++)
            {
                tokens[j].Role = TokenRole.Ship;
            }

            ships.Add(new ShipItem { Start = i, End = i + len - 1, Name = name, Class = shipClass });
            i += len - 1;
        }

        return ships;
    }

    private bool TryMatchShipAt(List<Token> tokens, int start, out int length, out string name, out IntelShipClass shipClass)
    {
        length = 0;
        name = string.Empty;
        shipClass = IntelShipClass.Unknown;
        for (var len = Math.Min(MaxShipPhraseWords, tokens.Count - start); len >= 1; len--)
        {
            var ok = true;
            for (var j = start; j < start + len; j++)
            {
                var t = tokens[j];
                if (t.Kind != TokenKind.Word || t.Role != TokenRole.None || t.Segment != tokens[start].Segment ||
                    (t.Quantity != QuantityKind.None && j == start))
                {
                    ok = false;
                    break;
                }
            }

            if (!ok || !TryResolveShip(JoinTokens(tokens, start, len), out name, out shipClass))
            {
                continue;
            }

            length = len;
            return true;
        }

        return false;
    }

    private bool HasShipAfter(List<Token> tokens, int index)
    {
        var next = index + 1;
        if (next >= tokens.Count)
        {
            return false;
        }

        var token = tokens[next];
        if (token.Kind == TokenKind.Paren)
        {
            return token.Quantity == QuantityKind.None && TryResolveShip(token.Text, out _, out _);
        }

        if (token.Kind != TokenKind.Word || token.Role is TokenRole.System or TokenRole.Pilot)
        {
            return false;
        }

        for (var len = Math.Min(MaxShipPhraseWords, tokens.Count - next); len >= 1; len--)
        {
            if (Enumerable.Range(next, len).All(j => tokens[j].Segment == token.Segment && tokens[j].Kind == TokenKind.Word) &&
                TryResolveShip(JoinTokens(tokens, next, len), out _, out _))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsShipWord(string text) => TryResolveShip(text, out _, out _);

    private bool IsShipPhrase(string text) => TryResolveShip(text, out _, out _);

    private bool TryResolveShip(string phrase, out string name, out IntelShipClass shipClass)
    {
        name = string.Empty;
        shipClass = IntelShipClass.Unknown;
        var key = phrase.Trim().ToLowerInvariant();
        if (key.Length < 2)
        {
            return false;
        }

        foreach (var form in PhraseForms(key))
        {
            var resolved = _shipAliases.TryGetValue(form, out var canonical) ? canonical : form;
            if (_shipClassByName.TryGetValue(resolved, out shipClass) && shipClass != IntelShipClass.Unknown)
            {
                name = resolved;
                return true;
            }

            // "hurrican fleet issue": an alias for the first word of a longer hull name.
            var space = form.IndexOf(' ');
            if (space > 0 && _shipAliases.TryGetValue(form[..space], out var firstWord) && !firstWord.Contains(' '))
            {
                var expanded = firstWord + form[space..];
                if (_shipClassByName.TryGetValue(expanded, out shipClass) && shipClass != IntelShipClass.Unknown)
                {
                    name = expanded;
                    return true;
                }
            }
        }

        foreach (var form in PhraseForms(key))
        {
            if (IntelShipAliases.ClassWords.TryGetValue(form, out shipClass))
            {
                name = shipClass.ToString();
                return true;
            }
        }

        shipClass = IntelShipClass.Unknown;
        return false;
    }

    private static IEnumerable<string> PhraseForms(string key)
    {
        yield return key;
        if (key.EndsWith(" fi", StringComparison.Ordinal))
        {
            yield return key[..^3] + " fleet issue";
        }
        else if (key.EndsWith(" fleet", StringComparison.Ordinal))
        {
            yield return key + " issue";
        }
        else if (key.EndsWith(" ni", StringComparison.Ordinal))
        {
            yield return key[..^3] + " navy issue";
        }
        else if (key.EndsWith(" navy", StringComparison.Ordinal))
        {
            yield return key + " issue";
        }

        if (key.Length > 3 && key.EndsWith('s'))
        {
            yield return key[..^1];
            if (key.EndsWith("es", StringComparison.Ordinal))
            {
                yield return key[..^2];
            }
        }
    }

    private static List<IntelPilotShip> PairPilotShips(List<Token> tokens, List<PilotSpan> pilots, List<ShipItem> ships)
    {
        var result = new List<IntelPilotShip>();
        foreach (var pilot in pilots)
        {
            var next = pilot.End + 1;
            if (next >= tokens.Count ||
                result.Any(p => string.Equals(p.PilotName, pilot.Name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var ship = ships.FirstOrDefault(s => s.Start == next && !s.Paired);
            if (ship is null || tokens[next].Segment - tokens[pilot.End].Segment > 1)
            {
                continue;
            }

            // "Pilot Leshak x9" is a group of nine, not this pilot's ship.
            if (next + 1 < tokens.Count && ship.End + 1 < tokens.Count &&
                tokens[ship.End + 1].Segment == tokens[ship.End].Segment &&
                tokens[ship.End + 1].Quantity is QuantityKind.XSuffix or QuantityKind.XPrefix)
            {
                continue;
            }

            ship.Paired = true;
            result.Add(new IntelPilotShip { PilotName = pilot.Name, ShipName = ship.Name });
        }

        return result;
    }

    private static void AssignShipCounts(List<Token> tokens, List<ShipItem> ships, bool guessedPilots)
    {
        // Prefix counts first ("2x Sabre", "+30 jackdaw", "10-15 sacs", "both pods"), so
        // "1x Blackbird 2x Sabre" gives the 2 to the Sabre, not the Blackbird.
        foreach (var ship in ships)
        {
            var prev = ship.Start - 1;
            if (prev < 0 || tokens[prev].Segment != tokens[ship.Start].Segment || tokens[prev].Role != TokenRole.None)
            {
                continue;
            }

            var token = tokens[prev];
            if (token.Quantity == QuantityKind.Number && NumberMayBelongToName(tokens, prev, guessedPilots))
            {
                continue;
            }

            int value;
            if (token.Quantity is QuantityKind.Number or QuantityKind.XPrefix or QuantityKind.Plus or QuantityKind.Range)
            {
                value = token.Value;
            }
            else if (token.WordCount > 0)
            {
                value = token.WordCount;
            }
            else
            {
                continue;
            }

            token.Role = TokenRole.ShipCount;
            ship.Count = value;
            ship.HasCount = true;
            // "4 drekavac + 1 oneiros": a "+" right after a ship joins a list, it is not "N more".
            var joinsList = prev > 0 && tokens[prev - 1].Segment == token.Segment &&
                            tokens[prev - 1].Role is TokenRole.Ship or TokenRole.ShipCount;
            ship.CountIsRelative = token.Quantity == QuantityKind.Plus && !joinsList;
        }

        // Then suffix counts: "Leshak x9", "Malediction 2x", "raven (x2)", "Magus 1".
        foreach (var ship in ships.Where(s => !s.HasCount))
        {
            var next = ship.End + 1;
            if (next >= tokens.Count || tokens[next].Segment != tokens[ship.End].Segment || tokens[next].Role != TokenRole.None)
            {
                continue;
            }

            var token = tokens[next];
            if (token.Quantity is not (QuantityKind.XSuffix or QuantityKind.XPrefix or QuantityKind.Number))
            {
                continue;
            }

            token.Role = TokenRole.ShipCount;
            ship.Count = token.Value;
            ship.HasCount = true;
        }
    }

    /// <summary>
    /// "DANILA 82 cyclone fleet issue": without ESI we cannot tell a pilot's number from a
    /// count, so a bare number straight after an unconfirmed name word is left alone.
    /// </summary>
    private static bool NumberMayBelongToName(List<Token> tokens, int index, bool guessedPilots)
    {
        if (index == 0 || tokens[index - 1].Segment != tokens[index].Segment)
        {
            return false;
        }

        var before = tokens[index - 1];
        if (before.Role == TokenRole.Pilot)
        {
            return guessedPilots;
        }

        return before.Role == TokenRole.None && IsNameSpanToken(before) && before.Quantity == QuantityKind.None &&
               !IntelVocabulary.IsStopWord(before.Text);
    }

    // ---------------------------------------------------------------- counts

    private static bool IsLocationNumber(List<Token> tokens, int index)
    {
        if (index == 0)
        {
            return false;
        }

        var before = tokens[index - 1].Text;
        return before.Equals("moon", StringComparison.OrdinalIgnoreCase) ||
               before.Equals("planet", StringComparison.OrdinalIgnoreCase) ||
               before.Equals("belt", StringComparison.OrdinalIgnoreCase) ||
               RomanNumeralRegex().IsMatch(before);
    }

    private static (int HostileCount, int ExplicitCount) ComputeHostileCount(List<Token> tokens, int pilotCount, List<ShipItem> ships)
    {
        var explicitTotal = 0;
        var relative = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Role != TokenRole.None || token.Quantity == QuantityKind.None)
            {
                continue;
            }

            switch (token.Quantity)
            {
                case QuantityKind.Total:
                    explicitTotal = Math.Max(explicitTotal, token.Value);
                    break;
                case QuantityKind.Plus:
                    relative = Math.Max(relative, token.Value);
                    break;
                case QuantityKind.XSuffix:
                    // "Pilot x15" / "M4-GJ6 x4" next to named pilots: the size of the group.
                    if (pilotCount > 0 && i > 0 && tokens[i - 1].Role is TokenRole.Pilot or TokenRole.System)
                    {
                        explicitTotal = Math.Max(explicitTotal, token.Value);
                    }

                    break;
                case QuantityKind.Number:
                case QuantityKind.Range:
                    if (i + 1 < tokens.Count && IntelVocabulary.HostileCountNouns.Contains(tokens[i + 1].Text) &&
                        !IsLocationNumber(tokens, i))
                    {
                        explicitTotal = Math.Max(explicitTotal, token.Value);
                    }

                    break;
            }
        }

        foreach (var ship in ships.Where(s => s.CountIsRelative))
        {
            relative = Math.Max(relative, ship.Count);
        }

        var shipTotal = ships.Sum(s => s.Count);
        if (explicitTotal > 0)
        {
            var total = Math.Max(explicitTotal, pilotCount);
            return (total, explicitTotal);
        }

        if (relative > 0)
        {
            // Ships counted by the "+N" itself ("+13 interceptors and bc/cruiser") describe
            // the N, so only the other ships can raise the total past pilots + N.
            var withNamed = pilotCount + relative;
            var otherShips = ships.Where(s => !s.CountIsRelative).Sum(s => s.Count);
            return (Math.Max(withNamed, otherShips), withNamed);
        }

        return (Math.Max(pilotCount, shipTotal), 0);
    }

    // ---------------------------------------------------------------- flags

    private static bool IsQueryOrAdvert(string message, List<Token> tokens)
    {
        var trimmed = message.TrimEnd(' ', '>', ']', ')');
        if (trimmed.EndsWith('?'))
        {
            return true;
        }

        if (tokens.Count > 0 && tokens[0].Kind == TokenKind.Word && IntelVocabulary.AdvertWords.Contains(tokens[0].Text))
        {
            return true;
        }

        return tokens.Any(t => t.Kind == TokenKind.Word && t.Text.Equals("status", StringComparison.OrdinalIgnoreCase));
    }

    private static HashSet<IntelAlertType> DetectAlerts(string lower)
    {
        var alerts = new HashSet<IntelAlertType>();
        if (lower.Contains(" gate camp ") || lower.Contains(" gatecamp ") || lower.Contains(" camp ") || lower.Contains(" camped "))
        {
            alerts.Add(IntelAlertType.GateCamp);
        }
        if (lower.Contains(" cyno ") || lower.Contains(" blops "))
        {
            alerts.Add(IntelAlertType.Cyno);
        }
        if (lower.Contains(" bubble ") || lower.Contains(" bubbles ") || lower.Contains(" bubbled ") || lower.Contains(" buble "))
        {
            alerts.Add(IntelAlertType.Bubble);
        }
        if (lower.Contains(" spike "))
        {
            alerts.Add(IntelAlertType.Spike);
        }
        if (lower.Contains(" wormhole ") || lower.Contains(" k162 "))
        {
            alerts.Add(IntelAlertType.Wormhole);
        }
        if (lower.Contains(" fight ") || lower.Contains(" combat ") || lower.Contains(" engaged ") || lower.Contains(" engaging "))
        {
            alerts.Add(IntelAlertType.Fight);
        }

        return alerts;
    }

    private static bool IsClear(string lower)
    {
        // Include common typos/variants and cyrillic "c" variants used by intel tools.
        return lower.Contains(" clr ")
            || lower.StartsWith("clr ")
            || lower.Contains(" сlr ")
            || lower.StartsWith("сlr ")
            || lower.Contains(" clear ")
            || lower.StartsWith("clear ")
            || lower.Contains(" сlear ")
            || lower.StartsWith("сlear ");
    }

    private static string JoinTokens(List<Token> tokens, int start, int len) =>
        string.Join(" ", tokens.Skip(start).Take(len).Select(t => t.Text));

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex BuildSegmentSplitRegex();

    // Order matters: "(Sabre)", "7=" / "15+", "+10" / "+ 15" / "=5", separators, words, a lone "+".
    [GeneratedRegex(@"(?<paren>\([^()]{0,60}\))|(?<relpost>(?<![\p{L}\p{N}])\d{1,4}[+=](?![\p{L}\p{N}]))|(?<rel>[+=]\s?\d{1,4}(?!\d))|(?<sep>[,/&;|])|(?<word>[\p{L}\p{N}][\p{L}\p{N}'\-._:%]*\*?)|(?<plus>\+)", RegexOptions.CultureInvariant)]
    private static partial Regex BuildTokenRegex();

    [GeneratedRegex(@"^[IVX]{1,5}$", RegexOptions.CultureInvariant)]
    private static partial Regex RomanNumeralRegex();

    [GeneratedRegex(@"^(?:[A-Za-z]\d-[A-Za-z]\d|[A-Za-z]\d{2}-\d{3})$", RegexOptions.CultureInvariant)]
    private static partial Regex WormholeSignatureRegex();
}

public sealed class IntelParseResult
{
    public string MessageText { get; init; } = string.Empty;
    public required HashSet<string> Systems { get; init; }
    public required IReadOnlyList<IntelShipClass> ShipClasses { get; init; }
    public required IReadOnlyList<string> ShipNames { get; init; }
    public required IReadOnlyList<IntelAlertType> Alerts { get; init; }
    public required IReadOnlyList<string> HostileNames { get; init; }
    public required IReadOnlyList<string> HostileNameCandidates { get; init; }
    public IReadOnlyList<IntelPilotShip> PilotShips { get; init; } = [];
    public bool IsClear { get; init; }
    /// <summary>A question or a trade ad, not a sighting: it must not refresh the map.</summary>
    public bool IsQuery { get; init; }
    public int HostileCount { get; init; }
    public int ExplicitHostileCount { get; init; }
}
