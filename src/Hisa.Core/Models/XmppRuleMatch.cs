using System.Text.RegularExpressions;

namespace Hisa.Core.Models;

public sealed record XmppRuleMatch(XmppAlertRule Rule, Match? Hit)
{
    public string? Render(string? template, XmppMessage message, int count = 1)
    {
        if (string.IsNullOrWhiteSpace(template)) return null;
        // Substitute once so braces in untrusted chat text remain literal.
        return Regex.Replace(template, @"\{(\w+)\}", token =>
        {
            var key = token.Groups[1].Value.ToLowerInvariant();
            return key switch
            {
                "sender" => XmppAlertFeedFormatting.DisplaySender(message),
                "conversation" => message.Conversation.Jid,
                "room" => message.Conversation.Kind == XmppConversationKind.Room
                    ? message.Conversation.Jid.Split('@')[0] : "",
                "body" => message.Body,
                "topic" => message.TopicEvent ? message.Body : "",
                "oldtopic" => message.PreviousTopic ?? "",
                "time" => message.Timestamp.ToLocalTime().ToString("HH:mm:ss"),
                "rule" => Rule.Name ?? Rule.FeedTitle ?? Rule.Match.ToString(),
                "match" => Hit?.Value ?? "",
                "count" => count.ToString(),
                _ => int.TryParse(key, out var index) ? Hit?.Groups[index].Value ?? "" : token.Value
            };
        });
    }
}

public static partial class XmppAlertMatching
{
    public static IOrderedEnumerable<XmppAlertRule> Ordered(IEnumerable<XmppAlertRule> rules) =>
        rules.OrderBy(r => r.Priority ?? int.MaxValue)
            .ThenByDescending(r => r.SourceScope == XmppAlertSourceScope.Conversation ? 2 :
                r.SourceScope == XmppAlertSourceScope.Anywhere ? 0 : 1)
            .ThenByDescending(r => !string.IsNullOrWhiteSpace(r.Sender) || r.Senders.Length > 0)
            .ThenByDescending(r => r.Match == XmppAlertMatch.AnyMessage ? 0 :
                r.Match == XmppAlertMatch.NicknameMention ? 1 : 2);

    private static RegexOptions Options(XmppAlertRule rule) => RegexOptions.CultureInvariant |
        (rule.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);

    public static void ValidatePatterns(XmppAlertRule rule)
    {
        if (rule.Match == XmppAlertMatch.Regex)
            _ = new Regex(rule.Text ?? "", Options(rule), TimeSpan.FromMilliseconds(100));
        var conditions = rule.Any.Concat(rule.All).Concat(rule.Exclude).ToArray();
        if (conditions.Length > 64) throw new ArgumentException("Use at most 64 advanced conditions.");
        foreach (var pattern in conditions.Where(IsRegex))
            _ = new Regex(pattern[3..], Options(rule), TimeSpan.FromMilliseconds(100));
    }

    private static bool IsRegex(string text) => text.StartsWith("re:", StringComparison.OrdinalIgnoreCase);

    public static XmppRuleMatch? Evaluate(XmppAlertRule rule, XmppMessage message, string? nickname = null)
    {
        if (!rule.Enabled || rule.Topics != message.TopicEvent || (message.TopicSnapshot && !rule.CatchUp))
            return null;
        var source = message.Conversation;
        if (rule.FleetPings)
            return !message.Outgoing && MatchesSource(rule, source) ? new(rule, null) : null;

        bool InConversation(string value) => value.Equals(source.Jid, StringComparison.OrdinalIgnoreCase)
            || value.Equals(source.Jid.Split('@')[0], StringComparison.OrdinalIgnoreCase);
        bool From(string sender) => MatchesSender(sender, message);
        var hasSenderFilter = !string.IsNullOrWhiteSpace(rule.Sender) || rule.Senders.Length > 0;
        var senderIncluded = !string.IsNullOrWhiteSpace(rule.Sender) && From(rule.Sender) || rule.Senders.Any(From);
        if (!MatchesSource(rule, source) || rule.ExceptConversations.Any(InConversation) ||
            rule.Conversations.Length > 0 && !rule.Conversations.Any(InConversation) ||
            rule.ExceptSenders.Any(From) ||
            hasSenderFilter && !senderIncluded)
            return null;

        Match? capture = null;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        bool Test(string value, bool regex, bool exact = false)
        {
            var pattern = regex ? value : Regex.Escape(value);
            if (exact) pattern = @"\A" + pattern + @"\z";
            else if (!regex && rule.WholeWords) pattern = @"(?<!\w)" + pattern + @"(?!\w)";
            var remaining = TimeSpan.FromMilliseconds(100) - System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (remaining.TotalMilliseconds < 1) throw new RegexMatchTimeoutException();
            var hit = Regex.Match(message.Body, pattern, Options(rule), remaining);
            if (!hit.Success) return false;
            if (capture is null || hit.Groups.Count > 1 && capture.Groups.Count == 1) capture = hit;
            return true;
        }
        bool Condition(string value) => IsRegex(value) ? Test(value[3..], true) : Test(value, false);
        try
        {
            var primary = rule.Match switch
            {
                XmppAlertMatch.AnyMessage => true,
                XmppAlertMatch.NicknameMention => message.Mention ||
                    nickname is { Length: > 0 } && XmppAddresses.Mentions(message.Body, nickname),
                _ => !string.IsNullOrEmpty(rule.Text) && Test(rule.Text, rule.Match == XmppAlertMatch.Regex,
                    rule.Match == XmppAlertMatch.EqualsText)
            };
            if (!primary || rule.Exclude.Any(Condition) || rule.Any.Length > 0 && !rule.Any.Any(Condition)
                || !rule.All.All(Condition)) return null;
            return new(rule, capture);
        }
        catch (ArgumentException) { return null; }
        catch (RegexMatchTimeoutException) { return null; }
    }
}
