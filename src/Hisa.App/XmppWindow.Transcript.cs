using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Hisa.Core.Models;

namespace Hisa.App;

public partial class XmppWindow
{
    private List<XmppMessageRow> BuildRows(ConversationTab tab, bool feedView)
    {
        var showPresence = XmppDisplayPreferences.NormalizeShowRoomPresenceNotices(
            _client.DisplayPreferences.ShowRoomPresenceNotices);
        var notices = showPresence ? tab.RoomNotices : tab.RoomNotices.Where(notice => !notice.RoomNotice);
        var source = tab.RoomNotices.Count == 0
            ? tab.Messages
            : tab.Messages.Concat(notices).OrderBy(message => message.Timestamp).ThenBy(message => message.LocalId).ToArray();
        return BuildRows(BuildFilteredEntries(source), feedView, previous: null, tab.UnreadMarkerId, index: 0);
    }

    /// <summary>
    /// Builds rows for <paramref name="entries"/>, continuing from the given state so rows can be
    /// appended to an existing transcript. Each row only depends on the rows before it.
    /// </summary>
    private List<XmppMessageRow> BuildRows(
        IEnumerable<(XmppMessage? Message, (string Key, string Label, XmppMessage Representative)? Collapse)> entries,
        bool feedView, XmppMessage? previous, long? unreadMarkerId, int index)
    {
        var prefs = _client.DisplayPreferences;
        var (fontFamily, fontSize) = ThemeResources.JabberTypography(prefs);
        var highlightRules = _client.Rules.Where(rule => rule.Enabled && rule.Highlight).ToArray();
        var rows = new List<XmppMessageRow>();
        foreach (var entry in entries)
        {
            if (entry.Collapse is { } collapse)
            {
                rows.Add(XmppMessageRow.Collapse(collapse.Key, collapse.Label, collapse.Representative,
                    fontFamily, fontSize));
                previous = null;
                continue;
            }

            var message = entry.Message!;
            var nickname = message.Conversation.Kind == XmppConversationKind.Room
                ? _client.Rooms.FirstOrDefault(room => room.Jid == message.Conversation.Jid)?.Nickname
                : null;
            // Live rule state only — ignore stored Highlight so toggling the rule (and
            // clearing the old fleet-ping force-flag) takes effect in Directorbot chat.
            var notice = message.RoomNotice;
            var highlight = !notice && XmppAlertMatching.ShouldHighlight(highlightRules, message, nickname);
            var dated = previous is null || previous.Timestamp.LocalDateTime.Date != message.Timestamp.LocalDateTime.Date;
            // The red line sits on the row the tab's unread marker points at (see UpdateUnreadMarker), not on
            // whatever is still flagged unread: rows are marked read a few seconds after they are seen.
            var firstUnread = unreadMarkerId is { } markerId && message.LocalId == markerId;
            var sameSpeaker = previous is not null && message.Outgoing == previous.Outgoing &&
                (message.Conversation.Kind == XmppConversationKind.Direct ||
                 string.Equals(message.Sender, previous.Sender, StringComparison.Ordinal));
            var grouped = !feedView && !prefs.AlwaysShowMessageHeaders && !dated && !firstUnread && previous is not null &&
                !notice && !previous.RoomNotice &&
                !highlight && !IsActionMessage(message) && !IsActionMessage(previous) && sameSpeaker &&
                message.Timestamp - previous.Timestamp <= TimeSpan.FromMinutes(3);
            var sender = DisplaySender(message);
            var peacetimeFleet = message.IsFleetPing &&
                XmppFeedCards.IsPeacetimePap(XmppFleetPingParsing.TryParse(message.Body)?.PapType);
            var accent = highlight
                ? (message.IsDelveBping ? DelveHelpPing :
                    message.IsFleetPing ? (peacetimeFleet ? PeacetimeFleetPing : FleetPing) :
                    AlertHighlight)
                : message.Mention ? Mention : Brushes.Transparent;
            var bar = highlight
                ? (message.IsDelveBping ? DelveHelpBar :
                    message.IsFleetPing ? (peacetimeFleet ? PeacetimeFleetBar : FleetBar) :
                    AlertHighlightBar)
                : message.Mention ? MentionBar : Brushes.Transparent;
            var rowBg = highlight || message.Mention ? accent :
                prefs.AlternatingMessageColors && index % 2 == 1 ? AltRow : Brushes.Transparent;
            var divider = prefs.ShowMessageDividers && previous is not null && !firstUnread
                ? new Thickness(0, 1, 0, 0) : new Thickness(0);
            var time = grouped ? "" : FormatMessageTime(message.Timestamp);
            var senderLabel = grouped ? "" : sender;
            var senderJid = ResolveSenderJid(message, sender);
            var feedTitle = feedView
                ? (string.IsNullOrWhiteSpace(message.FeedTitle)
                    ? (message.IsFleetPing ? "Fleet ping" : "Alert")
                    : message.FeedTitle)
                : "";
            var feedSubtitle = feedView ? message.FeedSubtitle ?? "" : "";
            rows.Add(new(message, dated ? message.Timestamp.ToLocalTime().ToString("ddd, MMM d, yyyy") : "",
                firstUnread, !grouped, sender, time, senderLabel, accent, bar,
                message.Outgoing ? Active : SenderColor(sender),
                !grouped, rowBg, divider, fontFamily, fontSize, senderJid,
                IsFeedRow: feedView, FeedTitle: feedTitle, FeedSubtitle: feedSubtitle, Html: message.Html));
            previous = message;
            index++;
        }
        return rows;
    }

    private void RenderTranscript(ConversationTab tab, ScrollAnchor? anchor, bool follow)
    {
        if (_renderedTab == tab && TranscriptText.IsSelecting)
        {
            _pendingTranscriptRender = (tab, anchor, follow);
            return;
        }
        _pendingTranscriptRender = null;
        if (_renderedTab != tab) TranscriptText.EndSelection();
        var rows = BuildRows(tab, tab.Conversation is null);
        _renderedTab = tab;
        tab.RenderedNoticeVersion = tab.NoticeVersion;
        tab.AppendedNotices = 0;
        tab.RenderedMarkerId = tab.UnreadMarkerId;
        TranscriptText.HideUnreadDivider = tab.UnreadMarkerId is null;
        tab.Follow = follow;
        var scrollToId = _pendingScrollToLocalId;
        if (scrollToId is { } pendingId && rows.Any(row => row.Message.LocalId == pendingId))
            _pendingScrollToLocalId = null;
        ApplyDisplayFonts();
        _renderedPreferences = _client.DisplayPreferences;
        _renderedRules = _client.Rules;
        _renderedRooms = _client.Rooms;
        _renderedFilters = _client.MessageFilters;
        _unresolvedSenders.Clear();
        if (tab.Conversation is null) RenderFeedCards(tab);
        else
        {
            RenderTranscriptDocument(rows);
            CollectUnresolvedSenders(rows);
        }
        UpdateOlderButton();
        NewMessagesButton.IsVisible = tab.NewMessages;
        QueueTranscriptScroll(anchor, follow, scrollToId);
    }

    /// <summary>
    /// Appends newly arrived messages to the rendered transcript instead of rebuilding it. Returns false
    /// when the change is not a plain append (inserted or re-read rows, filters, topic notices, changed
    /// display settings) so the caller does a full render.
    /// </summary>
    private bool TryAppendTranscript(ConversationTab tab, IReadOnlyList<XmppMessage> messages, bool follow)
    {
        if (tab.Conversation is null || _renderedTab != tab || tab != _active || TranscriptText.IsSelecting ||
            _pendingTranscriptRender is not null || _pendingScrollToLocalId is not null ||
            tab.RenderedNoticeVersion != tab.NoticeVersion || !TranscriptText.IsVisible ||
            tab.UnreadMarkerId != tab.RenderedMarkerId ||
            !Equals(_renderedPreferences, _client.DisplayPreferences) ||
            !SameSettings(_renderedRules, _client.Rules) || !SameSettings(_renderedRooms, _client.Rooms) ||
            !SameSettings(_renderedFilters, _client.MessageFilters) ||
            _client.MessageFilters.Any(filter => filter.Enabled))
            return false;
        var old = tab.Messages;
        if (old.Count == 0 || messages.Count == 0) return false;
        var lastId = old[^1].LocalId;
        var index = -1;
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i].LocalId != lastId) continue;
            index = i;
            break;
        }
        if (index < 0 || index == messages.Count - 1) return false;
        var overlap = index + 1;
        if (overlap > old.Count) return false;
        var start = old.Count - overlap;
        for (var k = 0; k < overlap; k++)
        {
            if (old[start + k].LocalId != messages[k].LocalId || old[start + k].Unread != messages[k].Unread)
                return false;
        }
        // Notices already rendered stay put; new messages may only follow them in time.
        var lastNotice = tab.RoomNotices.Count > 0 ? tab.RoomNotices[^1] : null;
        if (lastNotice is not null && messages.Skip(overlap).Any(message => message.Timestamp < lastNotice.Timestamp))
            return false;
        var latestPage = follow && !tab.HistoryExpanded;
        // A "from" read that no longer starts at the first rendered row was capped: rebuild.
        if (start > 0 && !latestPage) return false;
        var tail = new XmppMessage[messages.Count - overlap];
        for (var k = 0; k < tail.Length; k++) tail[k] = messages[overlap + k];
        // While following the latest page, the window slides; keep the rendered rows but rebuild
        // once it has grown half a page past a page so the document (copied on every append) stays small.
        if (latestPage && old.Count + tail.Length > PageSize + PageSize / 2) return false;

        var merged = new XmppMessage[old.Count + tail.Length];
        for (var k = 0; k < old.Count; k++) merged[k] = old[k];
        tail.CopyTo(merged, old.Count);
        var rows = BuildRows(tail.Select(message => ((XmppMessage?)message,
                ((string Key, string Label, XmppMessage Representative)?)null)),
            feedView: false,
            previous: lastNotice is not null && lastNotice.Timestamp >= old[^1].Timestamp &&
                (!lastNotice.RoomNotice || XmppDisplayPreferences.NormalizeShowRoomPresenceNotices(
                    _client.DisplayPreferences.ShowRoomPresenceNotices)) ? lastNotice : old[^1],
            tab.UnreadMarkerId, index: old.Count);
        if (!follow) tab.NewMessages = true;
        tab.Messages = merged;
        tab.Follow = follow;
        TranscriptText.AppendDocument(BuildDocument(rows));
        CollectUnresolvedSenders(rows);
        UpdateOlderButton();
        NewMessagesButton.IsVisible = tab.NewMessages;
        QueueTranscriptScroll(null, follow, null);
        return true;
    }

    /// <summary>
    /// Appends new topic or enter/leave lines when they belong at the very end. Returns false when the
    /// transcript has to be rendered in full.
    /// </summary>
    private bool TryAppendNotices(ConversationTab tab, bool follow)
    {
        var added = tab.NoticeVersion - tab.RenderedNoticeVersion;
        if (tab.Conversation is null || _renderedTab != tab || tab != _active || TranscriptText.IsSelecting ||
            _pendingTranscriptRender is not null || _pendingScrollToLocalId is not null || !TranscriptText.IsVisible ||
            tab.RenderedNoticeVersion < 0 || added <= 0 || added > tab.RoomNotices.Count ||
            tab.AppendedNotices + added > MaxAppendedNotices ||
            !Equals(_renderedPreferences, _client.DisplayPreferences) ||
            !SameSettings(_renderedRules, _client.Rules) || !SameSettings(_renderedRooms, _client.Rooms) ||
            !SameSettings(_renderedFilters, _client.MessageFilters) ||
            _client.MessageFilters.Any(filter => filter.Enabled))
            return false;
        var known = tab.RoomNotices.Count - added;
        var previous = tab.Messages.Count > 0 ? tab.Messages[^1] : null;
        if (known > 0 && (previous is null || tab.RoomNotices[known - 1].Timestamp >= previous.Timestamp))
            previous = tab.RoomNotices[known - 1];
        if (previous is null) return false;
        var latest = tab.Messages.Concat(tab.RoomNotices.Take(known)).Max(message => message.Timestamp);
        var notices = tab.RoomNotices.GetRange(known, added);
        foreach (var notice in notices)
        {
            if (notice.Timestamp <= latest) return false; // equal times are ordered by id, newest first
            latest = notice.Timestamp;
        }

        var rows = BuildRows(notices.Select(notice => ((XmppMessage?)notice,
                ((string Key, string Label, XmppMessage Representative)?)null)),
            feedView: false, previous, tab.UnreadMarkerId, index: tab.Messages.Count + known);
        tab.RenderedNoticeVersion = tab.NoticeVersion;
        tab.AppendedNotices += added;
        tab.Follow = follow;
        TranscriptText.AppendDocument(BuildDocument(rows));
        CollectUnresolvedSenders(rows);
        QueueTranscriptScroll(null, follow, null);
        return true;
    }

    private const int MaxAppendedNotices = 100;

    /// <summary>Settings records compare by value, so saving unrelated settings does not force a rebuild.</summary>
    private static bool SameSettings<T>(IReadOnlyList<T>? rendered, IReadOnlyList<T> current) =>
        rendered is not null && (ReferenceEquals(rendered, current) || rendered.SequenceEqual(current));

    private void CollectUnresolvedSenders(IEnumerable<XmppMessageRow> rows)
    {
        foreach (var row in rows)
        {
            if (!row.IsCollapseSummary && row.SenderJid is null && !row.Message.Outgoing &&
                row.Message.Conversation.Kind == XmppConversationKind.Room && row.Sender.Length > 0)
                _unresolvedSenders.Add(row.Sender);
        }
    }

    private void QueueTranscriptScroll(ScrollAnchor? anchor, bool follow, long? scrollToId)
    {
        _restoringScroll = true;
        var generation = ++_scrollGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _scrollGeneration || _closed) return;
            if (scrollToId is not { } id || !TryScrollToMessage(id))
            {
                if (follow) TranscriptScroll.ScrollToEnd();
                else if (anchor is not null) RestoreAnchor(anchor);
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != _scrollGeneration || _closed) return;
                if (scrollToId is null && follow) TranscriptScroll.ScrollToEnd();
                _restoringScroll = false;
                // Scroll events were ignored until now, and none follows if this already is the bottom.
                if (NearBottom()) FollowLatest();
                UpdateUnreadAbove();
                VisibleRowsChanged();
            }, DispatcherPriority.Loaded);
        }, DispatcherPriority.Loaded);
    }

    private void ObserveTranscriptSelection(XmppTranscript text)
    {
        text.SelectionChanged += (_, _) => QueuePendingTranscriptRenders();
        text.AddHandler(PointerReleasedEvent, (_, _) => QueuePendingTranscriptRenders(),
            RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void QueuePendingTranscriptRenders()
    {
        if (_transcriptFlushQueued || (_pendingTranscriptRender is null && _pendingSplitRender is null))
            return;
        _transcriptFlushQueued = true;
        // Selection endpoints can change separately within a single input event.
        Dispatcher.UIThread.Post(() =>
        {
            _transcriptFlushQueued = false;
            if (!_closed) FlushPendingTranscriptRenders();
        }, DispatcherPriority.Background);
    }

    private void FlushPendingTranscriptRenders()
    {
        if (_pendingTranscriptRender is { } pending && !TranscriptText.IsSelecting)
        {
            _pendingTranscriptRender = null;
            if (pending.Tab == _active)
            {
                var follow = pending.Follow && _active.Follow && NearBottom();
                RenderTranscript(pending.Tab, follow ? null : CaptureAnchor() ?? pending.Anchor, follow);
            }
        }
        if (_pendingSplitRender is { } split && !SplitTranscriptText.IsSelecting)
        {
            _pendingSplitRender = null;
            if (_splitTab == split && SplitPane.IsVisible) RenderSplit(split);
        }
    }

    private bool TryScrollToMessage(long id)
    {
        if (FeedList.IsVisible) return TryScrollToFeedMessage(id);
        foreach (var bounds in TranscriptText.MessageBounds())
        {
            if (bounds.Id != id) continue;
            TranscriptScroll.Offset = new(0, Math.Max(0, bounds.Top - 12));
            return true;
        }
        return false;
    }

    private void RestoreAnchor(ScrollAnchor anchor, bool split = false)
    {
        if (!split && FeedList.IsVisible)
        {
            foreach (var row in RealizedFeedRows(readableOnly: false))
            {
                if (row.Message.LocalId != anchor.Id) continue;
                TranscriptScroll.Offset = new(0, Math.Max(0, row.Top - anchor.Top + TranscriptScroll.Offset.Y));
                return;
            }
            return;
        }
        var viewer = split ? SplitTranscriptScroll : TranscriptScroll;
        var text = split ? SplitTranscriptText : TranscriptText;
        foreach (var bounds in text.MessageBounds())
        {
            if (bounds.Id != anchor.Id) continue;
            viewer.Offset = new(0, Math.Max(0, bounds.Top - anchor.Top));
            return;
        }
    }

    private IEnumerable<(XmppMessage? Message, (string Key, string Label, XmppMessage Representative)? Collapse)>
        BuildFilteredEntries(IReadOnlyList<XmppMessage> messages)
    {
        var filters = _client.MessageFilters.Where(filter => filter.Enabled).ToArray();
        if (filters.Length == 0)
        {
            foreach (var message in messages)
                yield return (message, null);
            yield break;
        }

        var index = 0;
        while (index < messages.Count)
        {
            var message = messages[index];
            if (XmppMessageFilters.Matching(filters, message, XmppMessageFilterAction.Hide) is not null)
            {
                index++;
                continue;
            }

            var collapse = XmppMessageFilters.Matching(filters, message, XmppMessageFilterAction.Collapse);
            if (collapse is null || message.Outgoing)
            {
                yield return (message, null);
                index++;
                continue;
            }

            var start = index;
            index++;
            while (index < messages.Count &&
                   XmppMessageFilters.Matching(filters, messages[index], XmppMessageFilterAction.Collapse) is { } next &&
                   next.Id == collapse.Id &&
                   XmppMessageFilters.SameCollapseSender(messages[start], messages[index]) &&
                   !messages[index].Outgoing)
                index++;

            var run = messages.Skip(start).Take(index - start).ToArray();
            var key = $"{collapse.Id}:{run[0].LocalId}:{run[^1].LocalId}";
            if (_expandedFilterKeys.Contains(key))
            {
                foreach (var item in run)
                    yield return (item, null);
            }
            else
            {
                var label = run.Length == 1
                    ? $"1 message from {DisplaySender(run[0])} — expand"
                    : $"{run.Length} messages from {DisplaySender(run[0])} — expand";
                yield return (null, (key, label, run[0]));
            }
        }
    }

    private void ExpandCollapsedFilter(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key } || string.IsNullOrWhiteSpace(key)) return;
        _expandedFilterKeys.Add(key);
        RenderTranscript(_active, CaptureAnchor(), _active.Follow);
    }

    private static string DisplaySender(XmppMessage message) => XmppAlertFeedFormatting.DisplaySender(message);

    private void GoToFeedSource(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not XmppMessage message) return;
        FlashButton(button, "Opened");
        Navigate(message.Conversation, false, message.TopicEvent ? null : message.LocalId);
    }

    private async void CopyFeedBody(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not XmppMessage message) return;
        try
        {
            if (GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(message.Body);
                FlashButton(button, "Copied");
            }
        }
        catch
        {
            SetFeedback("Could not copy the message.");
        }
    }

    private string? ResolveSenderJid(XmppMessage message, string displaySender)
    {
        if (message.Outgoing) return null;
        if (message.Conversation.Kind == XmppConversationKind.Direct)
            return message.Conversation.Jid;
        var bare = XmppAddresses.Bare(message.Sender);
        if (bare is not null && !string.Equals(bare, message.Conversation.Jid, StringComparison.OrdinalIgnoreCase))
            return bare;
        return _client.Occupants(message.Conversation.Jid)
            .FirstOrDefault(occupant => occupant.Nick.Equals(displaySender, StringComparison.OrdinalIgnoreCase))
            ?.Jid is { } jid
            ? XmppAddresses.Bare(jid)
            : null;
    }

    private IEnumerable<(XmppMessage Message, double Top, double Bottom)> RealizedRows(bool split = false,
        bool readableOnly = false)
    {
        if (!split && FeedList.IsVisible)
        {
            foreach (var row in RealizedFeedRows(readableOnly))
                yield return row;
            yield break;
        }
        var tab = split ? _renderedSplitTab : _renderedTab;
        if (tab is null) yield break;
        var text = split ? SplitTranscriptText : TranscriptText;
        var offset = (split ? SplitTranscriptScroll : TranscriptScroll).Offset.Y;
        var messages = readableOnly ? tab.Messages : tab.Messages.Concat(tab.RoomNotices);
        var byId = messages.ToDictionary(message => message.LocalId);
        var collapsed = readableOnly
            ? text.Document?.Where(run => run.Action?.StartsWith("collapse:", StringComparison.Ordinal) == true)
                .Select(run => run.MessageId).ToHashSet()
            : null;
        foreach (var bounds in text.MessageBounds())
        {
            if (!byId.TryGetValue(bounds.Id, out var message) || collapsed?.Contains(bounds.Id) == true) continue;
            yield return (message, bounds.Top - offset, bounds.Bottom - offset);
        }
    }

    private ScrollAnchor? CaptureAnchor(bool split = false) => RealizedRows(split).Where(row => row.Bottom > 0 &&
        row.Top < (split ? SplitTranscriptScroll : TranscriptScroll).Viewport.Height).OrderBy(row => row.Top)
        .Select(row => new ScrollAnchor(row.Message.LocalId, row.Top)).FirstOrDefault();

    private bool NearBottom() => NearBottom(TranscriptScroll);

    private static bool NearBottom(ScrollViewer scroll) =>
        scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y <= 36;

    private void TranscriptScrolled(object? sender, ScrollChangedEventArgs args)
    {
        if (_restoringScroll) return;
        if (NearBottom()) FollowLatest();
        else _active.Follow = false;
        UpdateOlderButton();
        UpdateUnreadAbove();
        VisibleRowsChanged();
    }

    private void FollowLatest()
    {
        _active.Follow = true;
        NewMessagesButton.IsVisible = _active.NewMessages = false;
    }

    /// <summary>"Earlier messages" only appears once the reader has scrolled back to the top of what is loaded.</summary>
    private void UpdateOlderButton() =>
        OlderButton.IsVisible = _active.HasEarlier && TranscriptScroll.Offset.Y <= 36;

    private void ObserveVisibleRows()
    {
        if (_client.Account?.Jid is not { } account || account != _workspaceAccount) return;
        var split = ReadingSplit;
        var tab = split ? _splitTab! : _active;
        if (split ? _restoringSplitScroll || _renderedSplitTab != tab : _restoringScroll || _renderedTab != tab)
            return;
        var unread = tab.Messages.Where(message => message.Unread).ToArray();
        if (unread.Length == 0) return;
        _visibleChanged = false;
        var ids = unread.Select(message => message.LocalId).ToArray();
        _readFocus.Observe(account, feed: tab.Conversation is null, unread);
        // Seen rows must finish their read delay even if the window is hidden or minimized meanwhile.
        if (_ready && !_closed && _readFocus.HasPendingRows && !_refreshTimer.IsEnabled) _refreshTimer.Start();
        if (split) _lastSplitVisible = ids;
        else _lastVisible = ids;
    }

    private async void SendMessage(object? sender, RoutedEventArgs args) => await SendAsync();

    private Task SendAsync() => SendComposerAsync(Compose, SendButton, _active, split: false);

    private async Task SendComposerAsync(TextBox composer, Button button, ConversationTab? tab, bool split)
    {
        if (_sending || !button.IsEnabled || tab?.Conversation is not { } conversation ||
            string.IsNullOrWhiteSpace(composer.Text)) return;
        var body = composer.Text;
        _sending = true;
        button.IsEnabled = false;
        SetFeedback(null);
        try
        {
            var result = await _client.SubmitAsync(conversation, body);
            var sameTab = (split ? _splitTab : _active) == tab;
            if (sameTab && composer.Text == body) composer.Text = "";
            if (!split && tab.Draft == body) tab.Draft = "";
            SetFeedback(result.Feedback);
            if (sameTab && result.OpenConversation is { } destination)
            {
                FocusPane(split);
                Navigate(destination, fleetPing: false);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { SetFeedback(ex.Message); }
        catch (Exception) { SetFeedback("The message could not be sent."); }
        finally { _sending = false; Invalidate(); }
    }

    private static bool IsActionMessage(XmppMessage message) =>
        message.Body.Length > 4 && message.Body.StartsWith("/me ", StringComparison.Ordinal) &&
        string.IsNullOrEmpty(message.Html);

    private async void LoadEarlier(object? sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var tab = _active;
        if (tab.Messages.FirstOrDefault() is not { } first) return;
        var earlier = await _client.ReadAsync(tab.Conversation, tab.Conversation is null, first);
        if (tab != _active || tab.Messages.FirstOrDefault()?.LocalId != first.LocalId) return;
        tab.HasEarlier = earlier.Count == PageSize;
        if (earlier.Count == 0) { OlderButton.IsVisible = false; return; }
        var scrollAnchor = CaptureAnchor();
        tab.Messages = earlier.Concat(tab.Messages).ToArray();
        tab.HistoryExpanded = true;
        tab.LoadedCount = tab.Messages.Count;
        RenderTranscript(tab, scrollAnchor, false);
    });

    private void JumpToLatest(object? sender, RoutedEventArgs args)
    {
        CollapseLoadedHistory(_active);
        _active.Follow = true;
        _active.NewMessages = false;
        NewMessagesButton.IsVisible = false;
        if (_active.Messages.Count > 0) TranscriptScroll.ScrollToEnd();
        Invalidate();
    }

    /// <summary>
    /// Returning to the latest messages (jump to latest, or opening a tab at its latest) drops history that
    /// "Earlier messages" loaded, so the next refresh goes back to the recent window. Scrolling down alone
    /// keeps it, so a short transcript doesn't lose what was just loaded.
    /// </summary>
    private static void CollapseLoadedHistory(ConversationTab tab)
    {
        if (tab.Conversation is null || !tab.HistoryExpanded) return;
        tab.HistoryExpanded = false;
        tab.LoadedCount = 0;
    }

    internal async Task ClearLocalHistoryAsync(bool confirm = true)
    {
        if (confirm && !await XmppDialog.ConfirmAsync(this, "Clear local history",
                "Remove saved messages and unread counts from this device?"))
            return;
        _readFocus.ClearPending();
        await _client.ClearHistoryAsync();
        _readFocus.ClearPending();
        foreach (var tab in _tabs.Concat(_closedTabs.Values))
            tab.ResetHistory();
        _lastVisible = [];
        _expandedFilterKeys.Clear();
        RenderTranscript(_active, null, true);
        if (SplitPane.IsVisible && _splitTab is { } split) RenderSplit(split);
    }

    private void TranscriptAction(object? sender, RoutedEventArgs e)
    {
        // Raised by the message block that was clicked, inside the transcript.
        if ((e.Source as XmppLinkText ?? sender as XmppLinkText) is not { ActivatedAction: { } action }) return;
        if (action.StartsWith("collapse:", StringComparison.Ordinal))
        {
            _expandedFilterKeys.Add(action["collapse:".Length..]);
            var split = ReferenceEquals(sender, SplitTranscriptText);
            if (split && _splitTab is { } splitTab) RenderSplit(splitTab);
            else RenderTranscript(_active, CaptureAnchor(), _active.Follow);
            return;
        }
        if (!long.TryParse(action.Split(':').ElementAtOrDefault(1), out var id)) return;
        var message = FindLoadedMessage(id);
        if (message is null) return;
        if (action.StartsWith("feed-goto:", StringComparison.Ordinal))
            Navigate(message.Conversation, false, message.TopicEvent ? null : message.LocalId);
        else if (action.StartsWith("feed-copy:", StringComparison.Ordinal))
            _ = CopyTextAsync(message.Body);
    }

    private XmppMessage? FindLoadedMessage(long id)
    {
        foreach (var tab in _tabs)
        {
            var found = tab.Messages.FirstOrDefault(message => message.LocalId == id)
                ?? tab.RoomNotices.FirstOrDefault(message => message.LocalId == id);
            if (found is not null) return found;
        }
        return null;
    }

    private async Task CopyTextAsync(string text)
    {
        try
        {
            if (GetTopLevel(this)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(text);
        }
        catch
        {
            SetFeedback("Could not copy the message.");
        }
    }

    private IReadOnlyList<XmppTranscriptRun> BuildDocument(IReadOnlyList<XmppMessageRow> rows) =>
        BuildTranscriptRuns(rows, TranscriptText.FontFamily, _client.DisplayPreferences.MessageBlockPadding);

    private static IReadOnlyList<XmppTranscriptRun> BuildTranscriptRuns(
        IReadOnlyList<XmppMessageRow> rows, FontFamily fontFamily, double? padding)
    {
        var runs = new List<XmppTranscriptRun>();
        var timestamp = ThemeResources.Brush("Text.Muted");
        var pad = XmppDisplayPreferences.NormalizeMessageBlockPadding(padding);
        var spacer = pad > 0 ? SpacerFontSize(fontFamily, pad) : 0;
        foreach (var row in rows)
        {
            if (runs.Count > 0 && !runs[^1].Text.EndsWith('\n'))
                runs.Add(new() { Text = "\n" });
            if (row.HasDate)
                runs.Add(new()
                {
                    Text = row.DateLabel + "\n",
                    Foreground = Brushes.Transparent,
                    DateRule = true,
                    DateLabel = row.DateLabel
                });
            if (row.IsCollapseSummary)
            {
                runs.Add(new()
                {
                    Text = row.CollapseLabel + "\n",
                    Foreground = Active,
                    Underline = true,
                    Action = "collapse:" + row.CollapseKey,
                    MessageId = row.Message.LocalId
                });
                continue;
            }

            var highlight = ReferenceEquals(row.RowBackground, Brushes.Transparent) ? null : row.RowBackground;
            var bar = row.HasAccentBar ? row.AccentBar : null;
            var divider = row.DividerThickness.Top > 0;
            // Use the same standalone line on both sides. The content's line break
            // is separate so its metrics cannot become part of either padding line.
            var blockStart = runs.Count;
            var paddingLine = pad > 0 ? new XmppTranscriptRun
            {
                Text = "\u00a0\n", FontSize = spacer, Foreground = Brushes.Transparent,
                Highlight = highlight, Bar = bar, Divider = divider, MessageId = row.Message.LocalId
            } : null;
            if (paddingLine is not null)
                runs.Add(paddingLine);
            var contentStart = runs.Count;
            if (row.ShowFeedChrome)
            {
                runs.Add(new() { Text = row.FeedTitle, Foreground = Primary, Bold = true, Highlight = highlight, Bar = bar, Divider = divider, MessageId = row.Message.LocalId });
                if (row.HasFeedSubtitle)
                    runs.Add(new() { Text = "\n" + row.FeedSubtitle, Foreground = Secondary, Highlight = highlight, Bar = bar, Divider = divider, MessageId = row.Message.LocalId });
                runs.Add(new()
                {
                    Text = "  Go to source",
                    Foreground = Active,
                    Underline = true,
                    Action = "feed-goto:" + row.Message.LocalId,
                    Highlight = highlight,
                    Bar = bar,
                    Divider = divider,
                    MessageId = row.Message.LocalId
                });
                runs.Add(new()
                {
                    Text = "  Copy",
                    Foreground = Active,
                    Underline = true,
                    Action = "feed-copy:" + row.Message.LocalId,
                    Highlight = highlight,
                    Bar = bar,
                    Divider = divider,
                    MessageId = row.Message.LocalId
                });
                runs.Add(new() { Text = "\n", Highlight = highlight, Bar = bar, Divider = divider, MessageId = row.Message.LocalId });
            }
            if (!string.IsNullOrEmpty(row.Time))
                runs.Add(new() { Text = $"[{row.Time}] ", Foreground = timestamp, TabularDigits = true, Highlight = highlight, Bar = bar, Divider = divider, MessageId = row.Message.LocalId });
            if (row.Message.RoomNotice)
            {
                runs.Add(new()
                {
                    Text = row.Body, Foreground = Secondary, Italic = true,
                    Highlight = highlight, Bar = bar, Divider = divider, MessageId = row.Message.LocalId
                });
                runs.Add(new() { Text = "\n", MessageId = row.Message.LocalId, FontSize = XmppLinkText.TranscriptBaseFontSize,
                    Highlight = highlight, Bar = bar, Divider = divider });
                if (paddingLine is not null)
                    runs.Add(paddingLine);
                if (row.IsUnreadStart)
                    runs[blockStart] = runs[blockStart] with { UnreadDivider = true };
                continue;
            }
            var action = !row.IsFeedRow && IsActionMessage(row.Message);
            if (!string.IsNullOrEmpty(row.SenderLabel))
                runs.Add(new()
                {
                    Text = action ? $"* {row.SenderLabel} " : $"{row.SenderLabel}: ",
                    Foreground = row.SenderBrush,
                    Bold = true,
                    SenderJid = row.CanOpenSender ? row.SenderJid : null,
                    Highlight = highlight,
                    Bar = bar,
                    Divider = divider,
                    MessageId = row.Message.LocalId
                });
            AppendBody(runs, action ? row.Body[4..] : row.Body, row.Html, highlight, bar, divider, row.Message.LocalId);
            if (runs.Count == contentStart || !runs[^1].Text.EndsWith('\n'))
                runs.Add(new() { Text = "\n", MessageId = row.Message.LocalId, FontSize = XmppLinkText.TranscriptBaseFontSize,
                    Highlight = highlight, Bar = bar, Divider = divider });
            if (paddingLine is not null)
                runs.Add(paddingLine);
            if (row.IsUnreadStart)
                runs[blockStart] = runs[blockStart] with { UnreadDivider = true };
        }
        return runs;
    }

    private static double SpacerFontSize(FontFamily fontFamily, double pixels)
    {
        var typeface = new Typeface(fontFamily);
        if (FontManager.Current is not { } fonts || !fonts.TryGetGlyphTypeface(typeface, out var face)) return pixels;
        var metrics = face.Metrics;
        var units = (metrics.Descent - metrics.Ascent + metrics.LineGap) / (double)metrics.DesignEmHeight;
        return units <= 0.01 ? pixels : pixels / units;
    }

    private static void AppendBody(List<XmppTranscriptRun> runs, string body, string? html, IBrush? highlight,
        IBrush? bar, bool divider, long id)
    {
        var formatted = XmppHtmlFormatting.Parse(html);
        if (formatted is { Count: > 0 })
        {
            foreach (var run in formatted)
            {
                if (run.Link is not null && Uri.TryCreate(run.Link, UriKind.Absolute, out var url))
                {
                    runs.Add(new()
                    {
                        Text = run.Text, Link = url, Underline = true, Bold = run.Bold, Highlight = highlight,
                        Bar = bar, Divider = divider, MessageId = id, FontSize = run.FontSize
                    });
                    continue;
                }
                foreach (var span in XmppLinkSpans.Split(run.Text))
                    runs.Add(new()
                    {
                        Text = span.Text,
                        Link = span.Url,
                        Underline = run.Underline || span.Url is not null,
                        Bold = run.Bold,
                        Highlight = highlight,
                        Bar = bar,
                        Divider = divider,
                        MessageId = id,
                        FontSize = run.FontSize
                    });
            }
            return;
        }

        foreach (var span in XmppLinkSpans.Split(body))
            runs.Add(new()
            {
                Text = span.Text,
                Link = span.Url,
                Underline = span.Url is not null,
                Highlight = highlight,
                Bar = bar,
                Divider = divider,
                MessageId = id
            });
    }
}

public sealed record XmppMessageRow(XmppMessage Message, string DateLabel, bool IsUnreadStart, bool ShowSender,
    string Sender, string Time, string SenderLabel, IBrush Accent, IBrush AccentBar, IBrush SenderBrush,
    bool SpeakerStart, IBrush RowBackground, Thickness DividerThickness, FontFamily FontFamily, double FontSize,
    string? SenderJid = null, bool IsCollapseSummary = false, string? CollapseKey = null, string CollapseLabel = "",
    bool IsFeedRow = false, string FeedTitle = "", string FeedSubtitle = "", string? Html = null)
{
    public string? HtmlBody => Html;
    public bool HasDate => DateLabel.Length > 0;
    public string Body => Message.Body;
    public bool HasAccentBar => !IsCollapseSummary && !ReferenceEquals(AccentBar, Brushes.Transparent) &&
        !ReferenceEquals(Accent, Brushes.Transparent);
    public Thickness BlockMargin => SpeakerStart ? new(0, 2, 0, 0) : default;
    public bool CanOpenSender => !IsCollapseSummary && !string.IsNullOrWhiteSpace(SenderJid) &&
        !string.IsNullOrEmpty(SenderLabel);
    public bool ShowMessage => !IsCollapseSummary;
    public bool ShowFeedChrome => IsFeedRow && !IsCollapseSummary;
    public bool HasFeedSubtitle => !string.IsNullOrWhiteSpace(FeedSubtitle);

    public static XmppMessageRow Collapse(string key, string label, XmppMessage representative,
        FontFamily fontFamily, double fontSize) =>
        new(representative, "", false, false, "", "", "", Brushes.Transparent, Brushes.Transparent,
            Brushes.Transparent, true, Brushes.Transparent, new Thickness(0), fontFamily, fontSize,
            IsCollapseSummary: true, CollapseKey: key, CollapseLabel: label);
}
