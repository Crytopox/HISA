using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Hisa.App.Services;
using Hisa.Core.Models;
using Hisa.Services.Xmpp;

namespace Hisa.App;

internal partial class XmppAlertRuleWindow : Window
{
    private static readonly string[] ScopeLabels =
        ["Specific conversation", "Anywhere", "Any direct message", "Any room"];
    private static readonly string[] MatchLabels =
        ["Any message", "Contains text", "Equals text", "Regular expression", "Mentions me"];

    private readonly XmppClientService _client;
    private readonly XmppAlertRule? _existing;
    private readonly XmppConversation? _defaultSource;
    private readonly bool _builtIn;
    private bool _busy;
    private bool _updating;
    private sealed record SourceFilters(string? Includes, string? Excludes, string? Sender,
        string? People, string? ExceptPeople, string? SampleChat, string? SampleSender);
    private readonly Dictionary<bool, SourceFilters> _sourceDrafts = [];
    private enum Audience { Mixed, Rooms, Direct }
    private (Audience Audience, bool Topic, bool PeopleOnly)? _listContext;
    private (Audience Audience, bool Topic)? _timerContext;
    private bool Topic => EventBox.SelectedIndex == 1;
    private int MatchIndex => Topic ? TopicMatch.SelectedIndex : MatchBox.SelectedIndex;
    private XmppAlertSourceScope Scope => Topic
        ? TopicScope.SelectedIndex == 0 ? XmppAlertSourceScope.AnyRoom : XmppAlertSourceScope.Conversation
        : (XmppAlertSourceScope)ScopeBox.SelectedIndex;

    private Audience Target => Scope switch
    {
        XmppAlertSourceScope.Anywhere => Audience.Mixed,
        XmppAlertSourceScope.AnyDirect => Audience.Direct,
        XmppAlertSourceScope.AnyRoom => Audience.Rooms,
        _ => Topic || KindBox.SelectedIndex == (int)XmppConversationKind.Room ? Audience.Rooms : Audience.Direct
    };

    public bool Saved { get; private set; }

    public XmppAlertRuleWindow(XmppClientService client, XmppAlertRule? rule, XmppConversation? defaultSource)
    {
        _client = client;
        _existing = rule;
        _defaultSource = defaultSource;
        _builtIn = rule?.IsBuiltIn == true;
        InitializeComponent();
        TitleText.Text = _builtIn ? (rule!.FleetPings ? "Directorbot fleet pings" : "Delve911 alerts") : rule is null ? "Add alert rule" : "Edit alert rule";
        LoadFields();
    }

    private void LoadFields()
    {
        var rule = _existing;
        EnabledBox.IsChecked = rule?.Enabled ?? true;
        NameBox.Text = rule?.Name;
        EventBox.ItemsSource = new[] { "Incoming message", "Room topic change" };
        EventBox.SelectedIndex = rule?.Topics == true ? 1 : 0;
        CatchUp.IsChecked = rule?.CatchUp == true;
        IncludeChats.Text = string.Join(", ", rule?.Conversations ?? []);
        ExcludeChats.Text = string.Join(", ", rule?.ExceptConversations ?? []);
        IncludePeople.Text = string.Join(", ", rule?.Senders ?? []);
        ExcludePeople.Text = string.Join(", ", rule?.ExceptSenders ?? []);
        AnyBox.Text = string.Join("\n", rule?.Any ?? []);
        AllBox.Text = string.Join("\n", rule?.All ?? []);
        ExcludeBox.Text = string.Join("\n", rule?.Exclude ?? []);
        CaseBox.IsChecked = rule?.MatchCase == true;
        WordsBox.IsChecked = rule?.WholeWords == true;
        AddressBox.TextChanged += (_, _) => RefreshSuggestions();
        TopicAddress.TextChanged += (_, _) => RefreshSuggestions();
        Destination.SelectionChanged += (_, _) => RefreshSuggestions();
        MatchPanel.IsVisible = !_builtIn;

        ScopeBox.ItemsSource = ScopeLabels;
        ScopeBox.SelectedIndex = rule is null
            ? (int)XmppAlertSourceScope.Conversation
            : (int)rule.SourceScope;
        KindBox.ItemsSource = new[] { "Direct message", "Room" };
        var source = rule?.Source ?? _defaultSource;
        KindBox.SelectedIndex = (int)(source?.Kind ?? XmppConversationKind.Direct);
        AddressBox.Text = source?.Jid;
        TopicScope.ItemsSource = new[] { "All rooms", "Specific room" };
        TopicScope.SelectedIndex = ScopeBox.SelectedIndex == (int)XmppAlertSourceScope.Conversation &&
            source?.Kind == XmppConversationKind.Room ? 1 : 0;
        TopicAddress.Text = source?.Kind == XmppConversationKind.Room ? source.Jid : null;
        TopicMatch.ItemsSource = new[] { "Any topic change", "New topic contains", "New topic equals", "Regular expression" };
        TopicMatch.SelectedIndex = rule?.Topics == true && rule.Match != XmppAlertMatch.NicknameMention
            ? MatchToIndex(rule.Match) : 0;
        SenderBox.Text = rule?.Sender;
        MatchBox.ItemsSource = MatchLabels;
        MatchBox.SelectedIndex = MatchToIndex(rule?.Match ?? XmppAlertMatch.AnyMessage);
        TextBox.Text = rule?.Text;
        PopupBox.ItemsSource = FleetFeedBox.ItemsSource = new[] { "Inherit", "Show", "Suppress" };
        PopupBox.SelectedIndex = rule?.SuppressPopup == true ? 2 : rule?.Popup != false ? 1 : 0;
        FleetFeedBox.SelectedIndex = rule?.SuppressFeed == true ? 2 : rule?.ShowInFleetFeed == true ? 1 : 0;
        HighlightBox.IsChecked = rule?.Highlight == true;
        FeedTitleBox.Text = rule?.FeedTitle;
        FeedSubtitleBox.Text = rule?.FeedSubtitle;
        PopupTitle.Text = rule?.PopupTitle;
        PopupBody.Text = rule?.PopupBody;
        DurationMode.ItemsSource = new[] { "Global popup timeout", "Custom duration", "Until dismissed" };
        DurationMode.SelectedIndex = rule?.PopupSeconds switch { null => 0, 0 => 2, _ => 1 };
        SecondsBox.Text = (rule?.PopupSeconds is > 0 ? rule.PopupSeconds : 10).ToString();
        CooldownBox.Text = (rule?.CooldownSeconds ?? 0).ToString();
        RefreshTimerLabels();
        ScopeTimer.SelectedIndex = (int)(rule?.CooldownScope ?? XmppCooldownScope.Rule);
        RepeatMode.ItemsSource = new[] { "Keep each notification", "Skip repeats", "Group repeats" };
        RepeatMode.SelectedIndex = (int)(rule?.Repeats ?? XmppRepeatAction.Keep);
        var files = AlertSoundPlayer.GetAvailableSoundFiles().Prepend("Mute").Prepend("Inherit").ToList();
        if (rule?.Sound is { } sound &&
            !files.Contains(sound, StringComparer.OrdinalIgnoreCase))
            files.Add(sound);
        SoundBox.ItemsSource = files;
        SoundBox.SelectedIndex = rule?.Sound is { } current
            ? Math.Max(0, files.FindIndex(file => file.Equals(current, StringComparison.OrdinalIgnoreCase)))
            : 0;
        if (rule?.Mute == true) SoundBox.SelectedIndex = 1;
        VolumeSlider.Value = (rule?.Volume ?? 0.4) * 100;
        EventBox.SelectionChanged += (_, _) =>
        {
            // A direct contact address must never narrow a room-topic rule. Keep
            // both drafts so switching back restores even partially typed filters.
            _sourceDrafts[!Topic] = new(IncludeChats.Text, ExcludeChats.Text, SenderBox.Text,
                IncludePeople.Text, ExcludePeople.Text, TestChat.Text, TestSender.Text);
            var filters = _sourceDrafts.GetValueOrDefault(Topic);
            IncludeChats.Text = filters?.Includes;
            ExcludeChats.Text = filters?.Excludes;
            SenderBox.Text = filters?.Sender;
            IncludePeople.Text = filters?.People;
            ExcludePeople.Text = filters?.ExceptPeople;
            TestChat.Text = filters?.SampleChat;
            TestSender.Text = filters?.SampleSender;
            if (Topic && TopicAddress.Text is not { Length: > 0 } &&
                ScopeBox.SelectedIndex == 0 && KindBox.SelectedIndex == (int)XmppConversationKind.Room)
            {
                TopicAddress.Text = AddressBox.Text;
                TopicScope.SelectedIndex = 1;
            }
        };
        AdvancedBox.IsChecked = HasAdvanced();
        AddHandler(Avalonia.Controls.TextBox.TextChangedEvent, (_, _) => Preview());
        AddHandler(CheckBox.IsCheckedChangedEvent, (_, _) => Preview());
        AddHandler(ComboBox.SelectionChangedEvent, (_, _) => Preview());
        Preview();
    }

    private static int MatchToIndex(XmppAlertMatch match) => match switch
    {
        XmppAlertMatch.ContainsText => 1,
        XmppAlertMatch.EqualsText => 2,
        XmppAlertMatch.Regex => 3,
        XmppAlertMatch.NicknameMention => 4,
        _ => 0
    };

    private static XmppAlertMatch IndexToMatch(int index) => index switch
    {
        1 => XmppAlertMatch.ContainsText,
        2 => XmppAlertMatch.EqualsText,
        3 => XmppAlertMatch.Regex,
        4 => XmppAlertMatch.NicknameMention,
        _ => XmppAlertMatch.AnyMessage
    };

    private void RefreshTimerLabels()
    {
        if (_timerContext == (Target, Topic)) return;
        _timerContext = (Target, Topic);
        var index = Math.Max(0, ScopeTimer.SelectedIndex);
        var chat = Target switch { Audience.Rooms => "room", Audience.Direct => "direct chat", _ => "conversation" };
        var person = Topic ? "topic author" : "sender";
        ScopeTimer.ItemsSource = new[] { "Whole rule", $"Per {chat}", $"Per {person}", $"Per {person} in each {chat}" };
        ScopeTimer.SelectedIndex = index;
    }

    private void RefreshLists(bool specific)
    {
        var peopleOnly = specific && Clean(IncludeChats) is null && Clean(ExcludeChats) is null;
        var showLists = !specific || Target != Audience.Direct || !peopleOnly ||
            Clean(IncludePeople) != null || Clean(ExcludePeople) != null;
        ListHeading.IsVisible = ListHint.IsVisible = PickerRow.IsVisible =
            IncludePeople.IsVisible = ExcludePeople.IsVisible = showLists;
        if (_listContext == (Target, Topic, peopleOnly)) return;
        _listContext = (Target, Topic, peopleOnly);
        var room = Target == Audience.Rooms;
        var kind = room ? "room" : Target == Audience.Direct ? "direct chat" : "chat";
        var person = Topic ? "author" : "sender";
        ListHeading.Text = peopleOnly ? (Topic ? "Topic authors" : "Senders") :
            room ? (Topic ? "Rooms and topic authors" : "Rooms and senders") :
            Target == Audience.Direct ? "Direct chats and senders" : "Chats and senders";
        ListHint.Text = "Search or enter comma-separated names or addresses." +
            (Target == Audience.Direct ? "" : " Room nicknames may refer to different people.") +
            (Topic ? " Some updates have no author." : "");
        IncludeChats.IsVisible = ExcludeChats.IsVisible = !peopleOnly;
        IncludeChats.PlaceholderText = $"Include {kind}s";
        ExcludeChats.PlaceholderText = $"Exclude {kind}s";
        IncludePeople.PlaceholderText = $"Additional {person}s";
        ExcludePeople.PlaceholderText = $"Exclude {person}s";
        Destination.ItemsSource = peopleOnly
            ? new[] { $"Include {person}", $"Exclude {person}" }
            : new[] { $"Include {kind}", $"Exclude {kind}", $"Include {person}", $"Exclude {person}" };
        Destination.SelectedIndex = 0;
        RefreshSuggestions();
    }

    private int ListIndex => Destination.SelectedIndex + (IncludeChats.IsVisible ? 0 : 2);

    private void RefreshSuggestions()
    {
        SearchBox.Text = "";
        var contacts = _client.Contacts.Select(c => c.Jid);
        var rooms = _client.Rooms.AsEnumerable();
        var address = Clean(Topic ? TopicAddress : AddressBox);
        if (Scope == XmppAlertSourceScope.Conversation && address is not null)
            rooms = rooms.Where(r => string.Equals(r.Jid, address, StringComparison.OrdinalIgnoreCase));
        var options = ListIndex < 2 ? rooms.Select(r => r.Jid) :
            rooms.SelectMany(r => _client.Occupants(r.Jid))
                .SelectMany(o => new[] { o.Nick, XmppAddresses.Bare(o.Jid) }.OfType<string>());
        if (Target == Audience.Direct) options = contacts;
        else if (Target == Audience.Mixed) options = options.Concat(contacts);
        SearchBox.ItemsSource = options.Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
    }

    private bool HasAdvancedFilters() => new[] { IncludeChats, ExcludeChats, IncludePeople, ExcludePeople,
        AnyBox, AllBox, ExcludeBox }.Any(box => Clean(box) != null) ||
        CaseBox.IsChecked == true || WordsBox.IsChecked == true;

    private bool HasAdvanced() => HasAdvancedFilters() ||
        new[] { FeedTitleBox, FeedSubtitleBox, PopupTitle, PopupBody }.Any(box => Clean(box) != null) ||
        DurationMode.SelectedIndex > 0 ||
        ScopeTimer.SelectedIndex > 0 || RepeatMode.SelectedIndex > 0;

    private void AddSelection(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SearchBox.Text)) return;
        var box = new[] { IncludeChats, ExcludeChats, IncludePeople, ExcludePeople }[ListIndex];
        box.Text = string.Join(", ", Split(box).Append(SearchBox.Text.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
        SearchBox.Text = "";
    }

    private static string[] Split(TextBox box, char separator = ',') =>
        (box.Text ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Clean(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();

    private void Preview()
    {
        if (_updating) return;
        _updating = true;
        try { UpdateEditor(); }
        finally { _updating = false; }
    }

    private void UpdateEditor()
    {
        var advanced = AdvancedBox.IsChecked == true;
        var topic = Topic;
        var specific = Scope == XmppAlertSourceScope.Conversation;
        var direct = Target == Audience.Direct;
        var mention = MatchIndex == 4;
        var popup = PopupBox.SelectedIndex == 1;
        var feed = FleetFeedBox.SelectedIndex == 1;
        var play = SoundBox.SelectedIndex > 1;
        var timer = popup || feed || play;
        var repeats = timer && int.TryParse(CooldownBox.Text, out var duration) && duration > 0;
        var conditions = Split(AnyBox, '\n').Concat(Split(AllBox, '\n')).Concat(Split(ExcludeBox, '\n')).ToArray();
        var regex = MatchIndex == 3 || conditions.Any(c => c.StartsWith("re:", StringComparison.OrdinalIgnoreCase));
        var literals = MatchIndex == 1 || conditions.Any(c => !c.StartsWith("re:", StringComparison.OrdinalIgnoreCase));

        SourceLabel.Text = topic ? "Rooms to watch" : "Source";
        ScopeBox.IsVisible = MatchBox.IsVisible = !topic;
        TopicScope.IsVisible = TopicMatch.IsVisible = topic;
        KindBox.IsVisible = KindLabel.IsVisible = specific && !topic;
        AddressLabel.IsVisible = specific;
        AddressLabel.Text = direct ? "Contact address" : "Room address";
        AddressBox.IsVisible = specific && !topic;
        AddressBox.PlaceholderText = direct ? "name@example.org" : "room@conference.example.org";
        TopicAddress.IsVisible = specific && topic;
        SenderBox.IsVisible = SenderLabel.IsVisible = !specific || !direct || Clean(SenderBox) is not null;
        SenderLabel.Text = topic ? "Changed by (optional nickname or JID)" :
            direct ? "Sender (optional account name or JID)" : "Sender (optional nickname or JID)";
        SenderBox.PlaceholderText = topic ? "Any topic author" : "Any sender";
        MatchLabel.Text = topic ? "New topic" : "Message match";
        TextBox.IsVisible = TextLabel.IsVisible = MatchIndex is 1 or 2 or 3;
        TextLabel.Text = MatchIndex switch { 3 => "Regular expression", 2 => "Exact text", _ => "Text to find" };
        TextBox.PlaceholderText = MatchIndex == 3 ? @"e.g. fleet (\w+)" : topic ? "Topic text" : "Message text";
        Filters.IsVisible = RepeatFields.IsVisible = advanced;
        CatchUp.IsVisible = TestOld.IsVisible = topic;
        if (mention) MatchLabel.Text = direct ? "Mentions of your account name" :
            Target == Audience.Rooms ? "Mentions of your room nickname" : "Mentions of your nickname or account name";
        ConditionsLabel.Text = topic ? "Additional topic conditions" : "Additional message conditions";
        CaseBox.IsVisible = literals || regex || MatchIndex == 2;
        WordsBox.IsVisible = literals;
        RefreshLists(specific);
        RefreshTimerLabels();

        HighlightBox.IsVisible = !topic;
        VolumeLabel.IsVisible = VolumeSlider.IsVisible = SoundPreview.IsVisible = play;
        CooldownLabel.IsVisible = CooldownBox.IsVisible = timer;
        TimerLabel.IsVisible = ScopeTimer.IsVisible = repeats && !(specific && direct);
        RepeatLabel.IsVisible = RepeatMode.IsVisible = repeats && feed;
        FeedFields.IsVisible = advanced && (popup || feed);
        TemplateHeading.Text = popup && feed ? "Shared notification text" : popup ? "Popup text" : "Notification text";
        PopupOverrides.IsVisible = popup && (feed || Clean(PopupTitle) != null || Clean(PopupBody) != null);
        DurationLabel.IsVisible = DurationMode.IsVisible = popup;
        SecondsBox.IsVisible = popup && DurationMode.SelectedIndex == 1;
        FieldsHint.Text = "Fields: {sender}, {time}, {rule}, " +
            (topic ? "{room}, {topic}, {oldTopic}" : (direct ? "" : "{room}, ") + "{conversation}, {body}") +
            (literals || regex || MatchIndex == 2 ? ", {match}" : "") +
            (regex ? ", {1}, {2}" : "") +
            (feed && repeats && RepeatMode.SelectedIndex == 2 ? ", {count}" : "");

        TestChat.IsVisible = !specific;
        TestChat.PlaceholderText = topic || Target == Audience.Rooms ? "Sample room address" :
            direct ? "Sample contact address" : "Sample conversation address";
        TestSender.IsVisible = !direct;
        TestSender.PlaceholderText = topic ? "Sample topic author" : "Sample sender";
        TestNick.IsVisible = mention;
        TestNick.PlaceholderText = direct ? "Your account name" : "Your nickname";
        Sample.PlaceholderText = topic ? "New topic (empty for a cleared topic)" : "Paste a message";
        var locked = !advanced && HasAdvanced() && !_builtIn;
        MatchPanel.IsEnabled = advanced || !HasAdvancedFilters();
        AdvancedHint.IsVisible = locked;
        AdvancedHint.Text = "Advanced settings retained. Switch to Advanced to review them.";
        if (advanced) UpdateSample(specific, direct, topic);
    }

    private void UpdateSample(bool specific, bool direct, bool topic)
    {
        try
        {
            var rule = Draft(true);
            var jid = specific ? rule.Source.Jid : Clean(TestChat) ?? rule.Conversations.FirstOrDefault() ??
                (direct ? rule.Sender ?? rule.Senders.FirstOrDefault() ?? "scout@example.org" :
                    _client.Rooms.FirstOrDefault()?.Jid ?? "fleet@conference.example.org");
            var kind = specific ? rule.Source.Kind :
                Target == Audience.Rooms || !direct && (_client.Rooms.Any(r => r.Jid == jid) || jid.Contains("@conference."))
                    ? XmppConversationKind.Room : XmppConversationKind.Direct;
            var sender = Clean(TestSender) ?? rule.Sender ?? rule.Senders.FirstOrDefault() ?? "Scout";
            var sample = new XmppMessage(new(kind, jid), kind == XmppConversationKind.Room ? jid + "/" + sender :
                jid, Sample.Text ?? "", DateTimeOffset.Now, false, false, false, true, [])
                { TopicEvent = topic, PreviousTopic = TestOld.Text };
            var hit = XmppAlertMatching.Evaluate(rule, sample, Clean(TestNick) ??
                (kind == XmppConversationKind.Direct ? _client.Account?.Jid.Split('@')[0] : _client.Rooms.FirstOrDefault(r => r.Jid == jid)?.Nickname));
            if (hit is null) { Result.Text = rule.Enabled ? "No match" : "Rule disabled"; return; }
            string Show(bool popup)
            {
                var card = XmppClientService.FormatCard(hit, sample, 1, popup);
                return $"{card.FeedTitle} · {card.FeedSubtitle ?? card.Body}";
            }
            Result.Text = $"Match · {jid}" + (rule.ShowInFleetFeed ? $"\nNotifications — {Show(false)}" : "") +
                (rule.Popup ? $"\nPopup — {Show(true)}" : "");
        }
        catch (ArgumentException ex) { Result.Text = ex.Message; }
    }

    private void PreviewSound(object? sender, RoutedEventArgs e)
    {
        if (SoundBox.SelectedIndex > 1 && SoundBox.SelectedItem is string file)
            AlertSoundPlayer.Play(file, VolumeSlider.Value / 100);
    }

    private void OnTitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private XmppAlertRule Draft(bool preview)
    {
        var scope = Scope;
        var topic = Topic;
        var source = _existing?.Source ?? _defaultSource ?? new(XmppConversationKind.Direct, _client.Account?.Jid ?? "local@local");
        if (scope == XmppAlertSourceScope.Conversation)
        {
            var address = Clean(topic ? TopicAddress : AddressBox);
            var jid = XmppAddresses.Bare(address);
            if (jid is null || address!.Contains('/'))
                throw new ArgumentException(Target == Audience.Rooms ? "Enter a valid room address." : "Enter a valid contact address.");
            source = new(topic ? XmppConversationKind.Room : (XmppConversationKind)KindBox.SelectedIndex, jid);
        }
        if (!int.TryParse(CooldownBox.Text, out var cooldown) || cooldown is < 0 or > 86400)
        {
            if (CooldownBox.IsVisible) throw new ArgumentException("Enter a cooldown between 0 and 86400 seconds.");
            cooldown = _existing?.CooldownSeconds ?? 0;
        }
        int? seconds = DurationMode.SelectedIndex switch
        {
            0 => null, 2 => 0,
            _ when int.TryParse(SecondsBox.Text, out var n) && n is > 0 and <= 86400 => n,
            _ when PopupBox.SelectedIndex != 1 => _existing?.PopupSeconds,
            _ => throw new ArgumentException("Enter a popup duration between 1 and 86400 seconds.")
        };
        var rule = new XmppAlertRule(_existing?.Id ?? Guid.NewGuid(), source, IndexToMatch(MatchIndex),
            Clean(TextBox), PopupBox.SelectedIndex == 1, SoundBox.SelectedIndex > 1 ? SoundBox.SelectedItem as string : null,
            VolumeSlider.Value / 100, EnabledBox.IsChecked == true, _existing?.FleetPings == true, scope, Clean(SenderBox),
            cooldown, FleetFeedBox.SelectedIndex == 1, !topic && HighlightBox.IsChecked == true, Clean(FeedTitleBox), Clean(FeedSubtitleBox))
        {
            Name = Clean(NameBox), Priority = _existing?.Priority, DelvePing = _existing?.DelvePing == true,
            Topics = topic, CatchUp = CatchUp.IsChecked == true,
            Conversations = Split(IncludeChats), ExceptConversations = Split(ExcludeChats),
            Senders = Split(IncludePeople), ExceptSenders = Split(ExcludePeople),
            Any = Split(AnyBox, '\n'), All = Split(AllBox, '\n'), Exclude = Split(ExcludeBox, '\n'),
            MatchCase = CaseBox.IsChecked == true, WholeWords = WordsBox.IsChecked == true,
            Mute = SoundBox.SelectedIndex == 1, SuppressPopup = PopupBox.SelectedIndex == 2,
            SuppressFeed = FleetFeedBox.SelectedIndex == 2, PopupTitle = Clean(PopupTitle), PopupBody = Clean(PopupBody),
            PopupSeconds = seconds, CooldownScope = (XmppCooldownScope)ScopeTimer.SelectedIndex,
            Repeats = (XmppRepeatAction)RepeatMode.SelectedIndex
        };
        if (preview) XmppAlertMatching.ValidatePatterns(rule);
        return rule;
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        StatusText.Text = "";
        try
        {
            await _client.SaveRuleAsync(Draft(false));
            Saved = true;
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            StatusText.Text = ex.Message;
        }
        catch
        {
            StatusText.Text = "The alert rule could not be saved.";
        }
        finally { _busy = false; }
    }
}
