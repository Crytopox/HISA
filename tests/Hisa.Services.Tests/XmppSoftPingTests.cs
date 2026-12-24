using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Data.Database;
using Hisa.Services.Xmpp;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hisa.Services.Tests;

public sealed class XmppSoftPingTests
{
    [Fact]
    public async Task DirectMessageSoftPingsWhenEnabled()
    {
        await using var harness = await Harness.CreateAsync();
        var alerts = harness.CaptureAlerts();
        await harness.Client.SaveAlertSoundPreferencesAsync(new(
            SoftPingDirectMessages: true, SoftPingDirectVolume: 0.2, SoftPingDirectSound: "twinkle.wav",
            SoftPingMentions: false, SoftPingMentionVolume: 0.25));

        await harness.Client.RecordAsync(Harness.Account, Dm("hello there", "dm1"), null, harness.Token);

        var alert = Assert.Single(alerts);
        Assert.False(alert.Popup);
        Assert.Equal("twinkle.wav", alert.Sound);
        Assert.Equal(0.2, alert.Volume);
    }

    [Fact]
    public async Task DirectMessageStaysSilentWhenSoftPingDisabled()
    {
        await using var harness = await Harness.CreateAsync();
        var alerts = harness.CaptureAlerts();
        await harness.Client.SaveAlertSoundPreferencesAsync(new(
            SoftPingDirectMessages: false, SoftPingMentions: false));

        await harness.Client.RecordAsync(Harness.Account, Dm("hello there", "dm2"), null, harness.Token);

        Assert.Empty(alerts);
    }

    [Fact]
    public async Task MentionInDirectUsesMentionSoftPingNotDirect()
    {
        await using var harness = await Harness.CreateAsync();
        var alerts = harness.CaptureAlerts();
        await harness.Client.SaveAlertSoundPreferencesAsync(new(
            SoftPingDirectMessages: true, SoftPingDirectVolume: 0.2, SoftPingDirectSound: "twinkle.wav",
            SoftPingMentions: true, SoftPingMentionVolume: 0.33, SoftPingMentionSound: "soft-mention.wav"));

        await harness.Client.RecordAsync(Harness.Account, Dm("hey pilot are you free?", "dm3"), "pilot", harness.Token);

        var alert = Assert.Single(alerts);
        Assert.True(alert.Message.Mention);
        Assert.Equal("soft-mention.wav", alert.Sound);
        Assert.Equal(0.33, alert.Volume);
    }

    [Fact]
    public async Task DoNotDisturbMutesSoftPingsAndRulePopups()
    {
        await using var harness = await Harness.CreateAsync();
        var alerts = harness.CaptureAlerts();
        await harness.Client.SaveAlertSoundPreferencesAsync(new(
            SoftPingDirectMessages: true, SoftPingDirectSound: "twinkle.wav", SoftPingMentions: true));
        var message = Dm("pilot, ready to go", "dnd1");
        await harness.Client.SaveRuleAsync(new(Guid.NewGuid(), message.Conversation, XmppAlertMatch.ContainsText,
            "ready", Popup: true, Sound: "soft-alert.wav"));
        await harness.Client.SetOwnPresenceAsync(XmppPresenceShow.DoNotDisturb);

        await harness.Client.RecordAsync(Harness.Account, message, "pilot", harness.Token);
        Assert.Empty(alerts);

        await harness.Client.SetOwnPresenceAsync(XmppPresenceShow.Online);
        await harness.Client.RecordAsync(Harness.Account, message with { IdentityKeys = ["dnd2"] }, "pilot", harness.Token);
        var alert = Assert.Single(alerts);
        Assert.True(alert.Popup);
    }

    [Fact]
    public async Task ShowForUsesRoomsAndDirectPresenceForPeopleOutsideTheRoster()
    {
        await using var harness = await Harness.CreateAsync();
        var client = harness.Client;
        client.SetState("Connected", online: true);
        client.SetOccupants("ops@conference.example.org",
        [
            new("Wing Man", "wingman@example.org", "none", "participant", XmppPresenceShow.Away),
            new("anon_guy", null, "none", "participant", XmppPresenceShow.DoNotDisturb)
        ]);
        client.SetPeerPresence("stranger@example.org", XmppPresenceShow.ExtendedAway);

        Assert.Equal(XmppPresenceShow.Away, client.ShowFor("wingman@example.org"));
        Assert.Equal(XmppPresenceShow.Away, client.ShowFor("ops@conference.example.org/Wing Man"));
        Assert.Equal(XmppPresenceShow.DoNotDisturb, client.ShowFor("anon_guy@example.org"));
        Assert.Equal(XmppPresenceShow.ExtendedAway, client.ShowFor("stranger@example.org"));
        Assert.Equal(XmppPresenceShow.Offline, client.ShowFor("nobody@example.org"));

        client.SetPeerPresence("stranger@example.org", XmppPresenceShow.Offline);
        Assert.Equal(XmppPresenceShow.Offline, client.ShowFor("stranger@example.org"));
        client.SetState("Disconnected");
        Assert.Equal(XmppPresenceShow.Offline, client.ShowFor("wingman@example.org"));
    }

    [Fact]
    public async Task PeopleInRoomsRaiseOnlyTheirOwnEventAndOnlyWhenSomethingChanged()
    {
        await using var harness = await Harness.CreateAsync();
        var client = harness.Client;
        client.SetState("Connected", online: true);
        int state = 0, presence = 0, occupants = 0;
        client.StateChanged += () => state++;
        client.PresenceChanged += () => presence++;
        client.OccupantsChanged += () => occupants++;
        const string ops = "ops@conference.example.org", fleet = "fleet@conference.example.org";
        XmppOccupant wing = new("Wing Man", "wingman@example.org/hisa", "none", "participant", XmppPresenceShow.Away);

        client.SetOccupants(ops, [wing, new("anon guy", null, "none", "participant", XmppPresenceShow.DoNotDisturb)]);
        Assert.Equal((0, 0, 1), (state, presence, occupants));
        var list = client.Occupants(ops);
        client.SetOccupants(ops, [wing with { }, new("anon guy", null, "none", "participant", XmppPresenceShow.DoNotDisturb)]);
        Assert.Equal((0, 0, 1), (state, presence, occupants));
        Assert.Same(list, client.Occupants(ops));

        // The best status counts when someone is in more than one room.
        client.SetOccupants(fleet, [wing with { Show = XmppPresenceShow.Online }]);
        Assert.Equal((0, 0, 2), (state, presence, occupants));
        Assert.Equal(XmppPresenceShow.Online, client.ShowFor("wingman@example.org"));
        client.SetOccupants(fleet, []);
        Assert.Equal(XmppPresenceShow.Away, client.ShowFor("wingman@example.org"));

        client.EnqueueOccupantChange(new(ops, "Wing Man", XmppOccupantChangeKind.Left));
        Assert.Equal((0, 0, 4), (state, presence, occupants));
        Assert.True(client.TryDequeueOccupantChange(out var change));
        Assert.Equal("Wing Man", change!.Nick);
        Assert.False(client.TryDequeueOccupantChange(out _));

        client.ClearOccupants(ops);
        Assert.Equal((0, 1, 4), (state, presence, occupants));
        Assert.Empty(client.Occupants(ops));
        Assert.Equal(XmppPresenceShow.Offline, client.ShowFor("wingman@example.org"));
    }

    [Fact]
    public async Task RoomMentionSoftPingsWhenEnabled()
    {
        await using var harness = await Harness.CreateAsync();
        var alerts = harness.CaptureAlerts();
        await harness.Client.SaveAlertSoundPreferencesAsync(new(
            SoftPingMentions: true, SoftPingMentionVolume: 0.18, SoftPingMentionSound: "notification-power-up.wav"));

        var room = new XmppConversation(XmppConversationKind.Room, "fleet@conference.example.org");
        await harness.Client.RecordAsync(Harness.Account,
            new(room, "ally@example.org/nick", "grey pilot warp", DateTimeOffset.UtcNow, false, false, false, true, ["room1"]),
            "grey pilot", harness.Token);

        var alert = Assert.Single(alerts);
        Assert.True(alert.Message.Mention);
        Assert.Equal("notification-power-up.wav", alert.Sound);
        Assert.Equal(0.18, alert.Volume);
    }

    private static XmppMessage Dm(string body, string key) =>
        new(new(XmppConversationKind.Direct, "friend@example.org"), "friend@example.org",
            body, DateTimeOffset.UtcNow, false, false, false, true, [key]);

    [Fact]
    public async Task DirectorbotUsesTheDefaultRuleSoundAndFallsBackWhenTheRuleIsDisabled()
    {
        const string account = "pilot@goonfleet.com";
        await using var harness = await Harness.CreateAsync(account, useDefaultRules: true);
        await harness.Client.SaveAlertSoundPreferencesAsync(new(SoftPingDirectMessages: true, SoftPingMentions: true));
        var alerts = harness.CaptureAlerts();
        var bot = XmppAddresses.Directorbot(account);
        var ping = Dm("pilot, fleet is ready", "broadcast") with { Conversation = bot, Sender = bot.Jid };

        await harness.Client.RecordAsync(account, ping, "pilot", harness.Token);
        var alert = Assert.Single(alerts);
        Assert.Equal("pidgin_receive.wav", alert.Sound);
        Assert.True(alert.Message.ShowInFleetFeed);

        var rule = Assert.Single(harness.Client.Rules, rule => rule.FleetPings);
        await harness.Client.SaveRuleAsync(rule with { Enabled = false });
        await harness.Client.RecordAsync(account, ping with { IdentityKeys = ["next-broadcast"] }, "pilot", harness.Token);
        Assert.Equal(2, alerts.Count);
        Assert.Equal("regular_notification.wav", alerts[1].Sound);
    }

    [Fact]
    public async Task MatchingRulesUseTheFirstSoundAndCooldownDoesNotFallBackToSoftPings()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Client.SaveAlertSoundPreferencesAsync(new(SoftPingDirectMessages: true, SoftPingMentions: true));
        var alerts = harness.CaptureAlerts();
        var message = Dm("pilot, ready to go", "first");
        await harness.Client.SaveRuleAsync(new(Guid.NewGuid(), message.Conversation, XmppAlertMatch.ContainsText,
            "ready", Popup: false, Sound: "twinkle.wav", Volume: 0.2, CooldownSeconds: 60));
        await harness.Client.SaveRuleAsync(new(Guid.NewGuid(), message.Conversation, XmppAlertMatch.ContainsText,
            "ready", Popup: true, Sound: "soft-alert.wav", CooldownSeconds: 60));

        await harness.Client.RecordAsync(Harness.Account, message, "pilot", harness.Token);
        var alert = Assert.Single(alerts);
        Assert.True(alert.Popup);
        Assert.Equal("twinkle.wav", alert.Sound);
        Assert.Equal(0.2, alert.Volume);

        await harness.Client.RecordAsync(Harness.Account, message with { IdentityKeys = ["cooldown"] }, "pilot", harness.Token);
        Assert.Single(alerts);
        await harness.Client.RecordAsync(Harness.Account, Dm("hello pilot", "unrelated"), "pilot", harness.Token);
        Assert.Equal(2, alerts.Count);
        Assert.Equal("regular_notification.wav", alerts[1].Sound);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PopupOnlyAndFeedOnlyRulesAllowMentionFallback(bool popup)
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Client.SaveAlertSoundPreferencesAsync(new(SoftPingDirectMessages: true, SoftPingMentions: true));
        var alerts = harness.CaptureAlerts();
        var message = Dm("hello pilot", "handled");
        await harness.Client.SaveRuleAsync(new(Guid.NewGuid(), message.Conversation, XmppAlertMatch.AnyMessage,
            null, Popup: popup, Sound: null, ShowInFleetFeed: !popup));
        await harness.Client.RecordAsync(Harness.Account, message, "pilot", harness.Token);
        var alert = Assert.Single(alerts);
        Assert.Equal(popup, alert.Popup);
        Assert.Equal("regular_notification.wav", alert.Sound);
        if (!popup) Assert.Single(await harness.Client.ReadAsync(null, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelveSpecificSoundWinsOverMentionAndBroadRulesRegardlessOfOrder(bool reverse)
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Client.SaveAlertSoundPreferencesAsync(new(SoftPingDirectMessages: true, SoftPingMentions: true));
        var source = XmppAddresses.Delve911;
        XmppAlertRule[] rules =
        [
            new(Guid.NewGuid(), source, XmppAlertMatch.NicknameMention, null, false, "broad.wav",
                SourceScope: XmppAlertSourceScope.Anywhere),
            new(Guid.NewGuid(), source, XmppAlertMatch.AnyMessage, null, false, "room.wav"),
            new(Guid.NewGuid(), source, XmppAlertMatch.ContainsText, "!bping all", true, "delve.wav",
                Volume: 0.7, CooldownSeconds: 60, ShowInFleetFeed: true)
        ];
        foreach (var rule in reverse ? rules.Reverse() : rules)
            await harness.Client.SaveRuleAsync(rule);
        var alerts = harness.CaptureAlerts();
        var message = new XmppMessage(source, source.Jid + "/Scout", "!bping all pilot needs help",
            DateTimeOffset.UtcNow, false, false, false, true, ["delve"]);
        await harness.Client.RecordAsync(Harness.Account, message, "pilot", harness.Token);
        var alert = Assert.Single(alerts);
        Assert.True(alert.Popup);
        Assert.True(alert.Message.Mention);
        Assert.True(alert.Message.ShowInFleetFeed);
        Assert.Equal("delve.wav", alert.Sound);
        Assert.Equal(0.7, alert.Volume);
        Assert.Equal(new[] { "delve.wav", "room.wav", "broad.wav", "regular_notification.wav" },
            alert.SoundCandidates!.Select(sound => sound.Sound));
        await harness.Client.RecordAsync(Harness.Account, message with { IdentityKeys = ["next"] }, "pilot", harness.Token);
        Assert.Single(alerts);
    }

    [Fact]
    public async Task SenderRestrictedRulesBeatOtherRulesInTheSameScope()
    {
        await using var harness = await Harness.CreateAsync();
        var message = Dm("hello pilot", "sender-priority");
        await harness.Client.SaveRuleAsync(new(Guid.NewGuid(), message.Conversation,
            XmppAlertMatch.ContainsText, "hello", false, "general.wav"));
        await harness.Client.SaveRuleAsync(new(Guid.NewGuid(), message.Conversation,
            XmppAlertMatch.AnyMessage, null, false, "sender.wav", Sender: message.Sender));
        var alerts = harness.CaptureAlerts();
        await harness.Client.RecordAsync(Harness.Account, message, "pilot", harness.Token);
        Assert.Equal("sender.wav", Assert.Single(alerts).Sound);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbsentCustomSoundUsesOnlyEnabledFallbacks(bool directEnabled)
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Client.SaveAlertSoundPreferencesAsync(new(SoftPingDirectMessages: directEnabled,
            SoftPingMentions: false));
        var message = Dm("hello pilot", "no-custom-sound");
        await harness.Client.SaveRuleAsync(new(Guid.NewGuid(), message.Conversation,
            XmppAlertMatch.AnyMessage, null, true, " "));
        var alerts = harness.CaptureAlerts();
        await harness.Client.RecordAsync(Harness.Account, message, "pilot", harness.Token);
        var alert = Assert.Single(alerts);
        Assert.True(alert.Popup);
        Assert.Equal(directEnabled ? "pidgin_receive.wav" : null, alert.Sound);
        Assert.Equal(directEnabled ? 1 : 0, alert.SoundCandidates!.Count);
    }

    [Theory]
    [InlineData("Strategic")]
    [InlineData("Peacetime")]
    public async Task StructuredAllBroadcastUsesFleetTitleInHistoryAndAlert(string pap)
    {
        await using var harness = await Harness.CreateAsync();
        var source = XmppAddresses.Directorbot(Harness.Account);
        var alerts = harness.CaptureAlerts();
        var message = new XmppMessage(source, source.Jid,
            $"FC Name: Test Pilot\nPAP Type: {pap}\n~~~ This was a broadcast from bot to all ~~~",
            DateTimeOffset.UtcNow, false, false, false, true, ["fleet-title"]);
        await harness.Client.RecordAsync(Harness.Account, message, null, harness.Token);
        Assert.Equal("Fleet Ping", Assert.Single(alerts).Message.FeedTitle);
        var saved = Assert.Single(await harness.Client.ReadAsync(null, true));
        Assert.Equal("Fleet Ping", saved.FeedTitle);
        Assert.True(saved.IsFleetPing);
    }

    [Fact]
    public async Task GroupingCountsOnlyUniqueMessagesAndMuteWinsIndependently()
    {
        await using var h = await Harness.CreateAsync();
        var alerts = h.CaptureAlerts();
        var message = Dm("urgent defense in 1DQ", "a");
        var group = new XmppAlertRule(Guid.NewGuid(), message.Conversation, XmppAlertMatch.AnyMessage,
            null, false, null, ShowInFleetFeed: true, FeedTitle: "{1} · {count}", CooldownSeconds: 60)
        {
            Mute = true, Repeats = XmppRepeatAction.Group, Any = ["defense", "formup"],
            All = ["urgent", @"re:in (\w+)"], Exclude = ["cancelled"], WholeWords = true
        };
        await h.Client.SaveRuleAsync(group);
        await h.Client.SaveRuleAsync(new(Guid.NewGuid(), message.Conversation, XmppAlertMatch.AnyMessage,
            null, true, "fallback.wav", CooldownSeconds: 60) { PopupSeconds = 0, PopupBody = "Private" });
        await h.Client.RecordAsync(Harness.Account, message, null, h.Token);
        await h.Client.RecordAsync(Harness.Account, message, null, h.Token);
        await h.Client.RecordAsync(Harness.Account, message with { IdentityKeys = ["b"] }, null, h.Token);
        var alert = Assert.Single(alerts);
        Assert.Null(alert.Sound);
        Assert.Equal(0, alert.PopupSeconds);
        Assert.Equal("Private", alert.Message.FeedSubtitle);
        Assert.Equal("1DQ · 2", Assert.Single(await h.Client.ReadAsync(null, true)).FeedTitle);
        Assert.Equal(2, (await h.Client.ReadAsync(message.Conversation, false)).Count);
        Assert.False(XmppAlertMatching.Matches(group, message with { Body = message.Body + " cancelled" }));
        await h.Client.ClearFeedAsync();
        Assert.Empty(await h.Client.ReadAsync(null, true));
        Assert.Equal(2, (await h.Client.ReadAsync(message.Conversation, false)).Count);
    }

    [Fact]
    public async Task TopicBaselineAndCatchUpDoNotCreateTranscriptMessages()
    {
        await using var h = await Harness.CreateAsync();
        var room = new XmppRoom("fleet@conference.example.org", "pilot", true);
        var chat = new XmppConversation(XmppConversationKind.Room, room.Jid);
        var rule = new XmppAlertRule(Guid.NewGuid(), chat, XmppAlertMatch.AnyMessage,
            null, true, null, ShowInFleetFeed: true, FeedTitle: "{oldTopic} to {topic}") { Topics = true };
        await h.Client.SaveRuleAsync(rule);
        var alerts = h.CaptureAlerts();
        Task Topic(string text, bool snapshot) =>
            h.Client.RecordTopicAsync(Harness.Account, room, "Alice", text, snapshot, h.Token);
        await Topic("A", true);
        await Topic("B", true);
        Assert.Empty(alerts);
        await h.Client.SaveRuleAsync(rule with { CatchUp = true });
        await Topic("C", true);
        await Topic("C", false);
        Assert.Equal("B to C", Assert.Single(alerts).Message.FeedTitle);
        await Topic("", false);
        Assert.Equal(2, (await h.Client.ReadAsync(null, true)).Count);
        Assert.Empty(await h.Client.ReadAsync(chat, false));
        Assert.Empty(await h.Client.CountsAsync());
        await h.Client.ClearHistoryAsync();
        Assert.Empty(await h.Client.ReadAsync(null, true));
    }

    [Fact]
    public async Task BeehiveNeedsConfirmationAfterDisconnectAndRejoinEvenForIdenticalText()
    {
        await using var harness = await Harness.CreateAsync();
        var client = harness.Client;
        const string room = XmppAddresses.BeehiveRoom;
        const string other = "beehive@conference.example.org";
        BeehiveState State() => client.RoomStatus(room).FleetStatus.State;
        client.SetState("Connected", true);
        client.PublishPresence([], [room, other]);
        client.SetRoomTopic(other, "Status: Green", null, null, true);
        Assert.Equal(BeehiveState.Unknown, client.RoomStatus(other).FleetStatus.State);
        client.SetRoomTopic(room, "Status: Green", null, null, true);
        Assert.Equal(BeehiveState.Green, State());
        client.SetState("Disconnected");
        Assert.Equal(BeehiveState.Unknown, State());
        client.SetState("Connected", true);
        Assert.Equal(BeehiveState.Unknown, State());
        client.SetRoomTopic(room, "Status: Green", null, null, true, replayed: true);
        Assert.Equal(BeehiveState.Unknown, State());
        client.SetRoomTopic(room, "Status: Green", null, null, true);
        Assert.Equal(BeehiveState.Green, State());
        client.PublishPresence([], []);
        client.PublishPresence([], [room]);
        Assert.Equal(BeehiveState.Unknown, State());
        client.SetRoomTopic(room, "Status: Red", null, null, true);
        Assert.Equal(BeehiveState.Red, State());
        client.SetRoomTopic(room, null, null, null, true);
        Assert.Equal(BeehiveState.Unknown, State());
    }

    private sealed class Harness : IAsyncDisposable
    {
        public const string Account = "pilot@example.org";
        private readonly TestDatabase _database;
        private readonly XmppHistoryStore _history;
        private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(10));

        public XmppClientService Client { get; }
        public CancellationToken Token => _stop.Token;

        private Harness(XmppClientService client, XmppHistoryStore history, TestDatabase database)
        {
            Client = client;
            _history = history;
            _database = database;
        }

        public static async Task<Harness> CreateAsync(string account = Account, bool useDefaultRules = false)
        {
            var database = new TestDatabase();
            var history = new XmppHistoryStore(database.ConnectionString);
            var settings = new SqliteSettingsService(database.ConnectionString);
            var client = new XmppClientService(settings, history, NullLogger<XmppClientService>.Instance, new NoCredentialStore());
            var harness = new Harness(client, history, database);
            await client.StartAsync(harness.Token);
            await client.ConfigureAsync(account, null, 0, XmppTlsMode.Automatic, null, false, false, connect: false);
            if (!useDefaultRules)
            {
                foreach (var rule in client.Rules.ToArray())
                    await client.SaveRuleAsync(rule with { Enabled = false });
            }
            return harness;
        }

        public List<XmppAlert> CaptureAlerts()
        {
            var alerts = new List<XmppAlert>();
            Client.AlertReceived += alerts.Add;
            return alerts;
        }

        public async ValueTask DisposeAsync()
        {
            await Client.StopAsync(Token);
            _history.Dispose();
            _database.Dispose();
            _stop.Dispose();
        }
    }

    private sealed class NoCredentialStore : IXmppCredentialStore
    {
        public string? Read(string key) => null;
        public bool Write(string key, string secret) => false;
        public bool Delete(string key) => true;
    }

    private sealed class TestDatabase : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}-xmpp-soft.db");
        public string ConnectionString => new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString();
        public void Dispose()
        {
            try { File.Delete(_path); } catch (IOException) { }
        }
    }
}
