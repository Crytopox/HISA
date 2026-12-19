using Hisa.Core.Models;

namespace Hisa.Services.Xmpp;

public sealed partial class XmppClientService
{
    private readonly SemaphoreSlim _eventGate = new(1, 1);
    private readonly record struct TimerKey(string Account, Guid Rule, string Output, string Room, string Sender);
    private sealed record Window(DateTimeOffset Until, Guid Batch, int Count);
    private readonly Dictionary<TimerKey, Window> _windows = [];
    private DateTimeOffset _nextSweep;

    public async Task MoveRuleAsync(Guid id, int offset)
    {
        await ReadyAsync();
        await _gate.WaitAsync();
        try
        {
            var ordered = XmppAlertMatching.Ordered(Rules).ToList();
            var i = ordered.FindIndex(r => r.Id == id);
            if (i < 0 || i + offset < 0 || i + offset >= ordered.Count) return;
            (ordered[i], ordered[i + offset]) = (ordered[i + offset], ordered[i]);
            await SaveAsync(_saved with { Rules = ordered.Select((r, n) => r with { Priority = n }).ToArray() });
        }
        finally { _gate.Release(); }
    }

    public Task RestoreRuleAsync(XmppAlertRule rule)
    {
        var original = ApplySystemAlertRules(RequireAccount().Jid, [])
            .Single(r => r.IsBuiltIn && r.FleetPings == rule.FleetPings);
        return SaveRuleAsync(original with { Id = rule.Id, Priority = rule.Priority });
    }

    private async Task ClearAlertsAsync(string account, bool all)
    {
        await _eventGate.WaitAsync(_appToken);
        try
        {
            if (all) await _history.ClearAsync(account, _appToken);
            else await _history.ClearFeedAsync(account, _appToken);
            foreach (var key in _windows.Keys.Where(k => k.Account == account && (all || k.Output == "feed")).ToArray())
                _windows.Remove(key);
        }
        finally { _eventGate.Release(); }
    }

    internal Task RecordTopicAsync(string account, XmppRoom room, string? nick, string? value,
        bool snapshot, CancellationToken token) =>
        ProcessEventAsync(account, new(new(XmppConversationKind.Room, room.Jid),
            nick is null ? room.Jid : $"{room.Jid}/{nick}", value ?? "", DateTimeOffset.UtcNow,
            false, false, false, true, []) { TopicEvent = true, TopicSnapshot = snapshot }, token);

    private async Task ProcessEventAsync(string account, XmppMessage message, CancellationToken token,
        XmppHistoryDelivery delivery = XmppHistoryDelivery.None, DateTimeOffset? readAtJoin = null)
    {
        // Serialize cooldown reservations with deduplication and storage. Only commit timers
        // after the database accepts the event, including for non-notifying messages.
        await _eventGate.WaitAsync(token);
        try
        {
            if (message.TopicEvent)
            {
                var previous = await _history.LastTopicAsync(account, message.Conversation.Jid, token);
                if (previous == message.Body) return;
                if (previous is null)
                {
                    await _history.SaveTopicAsync(account, message, null, token);
                    return;
                }
                message = message with { PreviousTopic = previous };
            }

            if (message.Conversation.Kind == XmppConversationKind.Room)
            {
                var nick = XmppMessageFilters.SenderKey(message);
                var occupant = Occupants(message.Conversation.Jid).FirstOrDefault(o => o.Nick == nick);
                message = message with { OccupantJid = XmppAddresses.Bare(occupant?.Jid) };
            }
            var now = DateTimeOffset.UtcNow;
            if (_nextSweep <= now)
            {
                foreach (var key in _windows.Where(p => p.Value.Until <= now).Select(p => p.Key).ToArray())
                    _windows.Remove(key);
                _nextSweep = now.AddMinutes(1);
            }
            var pending = new Dictionary<TimerKey, Window>();
            Window Next(XmppAlertRule rule, string output)
            {
                var scope = rule.CooldownScope;
                var key = new TimerKey(account, rule.Id, output,
                    scope is XmppCooldownScope.Conversation or XmppCooldownScope.ConversationSender
                        ? message.Conversation.Jid : "",
                    scope is XmppCooldownScope.Sender or XmppCooldownScope.ConversationSender
                        ? (message.OccupantJid ?? XmppMessageFilters.SenderKey(message)).ToUpperInvariant() : "");
                var window = new Window(now.AddSeconds(rule.CooldownSeconds), Guid.NewGuid(), 1);
                if (rule.CooldownSeconds == 0) return window;
                if (_windows.TryGetValue(key, out var old) && old.Until > now)
                    window = old with { Count = old.Count + 1 };
                return pending[key] = window;
            }

            var live = !message.Outgoing && !message.Recovered && delivery == XmppHistoryDelivery.None;
            var matches = live ? XmppAlertMatching.Ordered(Rules)
                .Select(r => XmppAlertMatching.Evaluate(r, message)).OfType<XmppRuleMatch>().ToArray() : [];
            var feed = matches.FirstOrDefault(m => m.Rule.ShowInFleetFeed || m.Rule.SuppressFeed);
            var popup = matches.FirstOrDefault(m => m.Rule.Popup || m.Rule.SuppressPopup);
            Guid? batch = null;
            var original = message;
            message = message with { NotificationEvaluated = true, Highlight = matches.Any(m => m.Rule.Highlight) };
            if (feed is { Rule.ShowInFleetFeed: true })
            {
                var rule = feed.Rule;
                var window = Next(rule, "feed");
                if (window.Count == 1 || rule.Repeats != XmppRepeatAction.Skip)
                {
                    var group = rule.Repeats == XmppRepeatAction.Group;
                    batch = group ? window.Batch : Guid.NewGuid();
                    message = FormatCard(feed, message, group ? window.Count : 1, false)
                        with { ShowInFleetFeed = true };
                }
            }
            else if (feed is null && !message.Outgoing && message.Conversation == XmppAddresses.Directorbot(account) &&
                XmppAddresses.Bare(message.Sender) == message.Conversation.Jid &&
                (!Rules.Any(r => r.FleetPings) ||
                 message.Recovered && Rules.Any(r => r.FleetPings && r.Enabled && r.ShowInFleetFeed)))
            {
                // Keep the existing Directorbot archive without playing historical alerts.
                batch = Guid.NewGuid();
                message = message with { ShowInFleetFeed = true };
            }

            if (message.TopicEvent)
                await _history.SaveTopicAsync(account, message, batch, token);
            else if (!await _history.InsertAsync(account, message, token, delivery, readAtJoin, batch)) return;

            var audible = live && OwnPresencePreferences.Show != XmppPresenceShow.DoNotDisturb;
            var show = audible && popup is { Rule.Popup: true } && Next(popup.Rule, "popup").Count == 1;
            var sounds = new List<XmppAlertSound>();
            if (audible)
            {
                // The player uses later candidates only when a file cannot be played.
                var fallback = true;
                foreach (var match in matches)
                {
                    var rule = match.Rule;
                    if (rule.Mute) { fallback = false; break; }
                    if (string.IsNullOrWhiteSpace(rule.Sound)) continue;
                    if (sounds.Count == 0 && Next(rule, "sound").Count > 1) { fallback = false; break; }
                    sounds.Add(new(rule.Sound, rule.Volume));
                }
                var soft = AlertSoundPreferences;
                if (fallback && message.Mention && soft.SoftPingMentions && !string.IsNullOrWhiteSpace(soft.SoftPingMentionSound))
                    sounds.Add(new(soft.SoftPingMentionSound, soft.SoftPingMentionVolume));
                if (fallback && message.Conversation.Kind == XmppConversationKind.Direct &&
                    soft.SoftPingDirectMessages && !string.IsNullOrWhiteSpace(soft.SoftPingDirectSound))
                    sounds.Add(new(soft.SoftPingDirectSound, soft.SoftPingDirectVolume));
            }
            foreach (var pair in pending) _windows[pair.Key] = pair.Value;
            if (message.TopicEvent) StateChanged?.Invoke();
            else MessageReceived?.Invoke(message);
            if (!show && sounds.Count == 0) return;
            var card = show ? FormatCard(popup!, original with
                { Highlight = message.Highlight, ShowInFleetFeed = message.ShowInFleetFeed }, 1, true) : message;
            AlertReceived?.Invoke(new(card, show, sounds.FirstOrDefault()?.Sound, sounds.FirstOrDefault()?.Volume ?? 0.4)
                { SoundCandidates = sounds, PopupSeconds = popup?.Rule.PopupSeconds });
        }
        finally { _eventGate.Release(); }
    }

    public static XmppMessage FormatCard(XmppRuleMatch match, XmppMessage message, int count, bool popup)
    {
        var rule = match.Rule;
        var title = popup ? rule.PopupTitle ?? rule.FeedTitle : rule.FeedTitle;
        var body = popup ? rule.PopupBody ?? rule.FeedSubtitle : rule.FeedSubtitle;
        if (rule.FleetPings && title == "Directorbot" && message.FeedTitle is not null) title = null;
        if (rule.DelvePing && message.IsDelveBping)
        {
            if (title == "Delve911" && !string.IsNullOrWhiteSpace(message.FeedTitle)) title = null;
            if (body == "{sender}: {body}") body = null;
        }
        var custom = title is not null || body is not null;
        var renderedTitle = match.Render(title, message, count) ?? message.FeedTitle ??
            (message.TopicEvent ? $"Topic · {message.Conversation.Jid.Split('@')[0]}" : rule.Name ?? "Alert");
        if (count > 1 && title?.Contains("{count}", StringComparison.OrdinalIgnoreCase) != true)
            renderedTitle += $" ×{count}";
        return message with
        {
            RepeatCount = count, FeedTitle = renderedTitle, CustomCard = custom || count > 1 || message.TopicEvent,
            FeedSubtitle = match.Render(body, message, count) ?? message.FeedSubtitle ??
                (message.TopicEvent && message.Body.Length == 0 ? "Topic cleared" : null)
        };
    }
}
