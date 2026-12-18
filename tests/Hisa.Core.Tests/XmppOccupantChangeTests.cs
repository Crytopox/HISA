using System.Text.Json;
using Hisa.Core.Models;

namespace Hisa.Core.Tests;

public sealed class XmppOccupantChangeTests
{
    [Fact]
    public void Classify_NewOccupantIsJoin() =>
        Assert.Equal(XmppOccupantChangeKind.Joined, XmppOccupantChange.Classify(null, [], wasPresent: false, null));

    [Fact]
    public void Classify_StatusUpdateFromPresentOccupantIsIgnored() =>
        Assert.Null(XmppOccupantChange.Classify(null, [], wasPresent: true, null));

    [Theory]
    [InlineData(new string[0], XmppOccupantChangeKind.Left)]
    [InlineData(new[] { "307" }, XmppOccupantChangeKind.Kicked)]
    [InlineData(new[] { "301" }, XmppOccupantChangeKind.Banned)]
    public void Classify_Unavailable(string[] codes, XmppOccupantChangeKind expected) =>
        Assert.Equal(expected, XmppOccupantChange.Classify("unavailable", codes, wasPresent: true, null));

    [Fact]
    public void Classify_NickChangeNeedsNewNick()
    {
        Assert.Equal(XmppOccupantChangeKind.NickChanged,
            XmppOccupantChange.Classify("unavailable", ["303"], wasPresent: true, "Bravo"));
        Assert.Equal(XmppOccupantChangeKind.Left,
            XmppOccupantChange.Classify("unavailable", ["303"], wasPresent: true, null));
    }

    [Fact]
    public void Classify_IgnoresUnknownLeaverAndErrors()
    {
        Assert.Null(XmppOccupantChange.Classify("unavailable", [], wasPresent: false, null));
        Assert.Null(XmppOccupantChange.Classify("error", [], wasPresent: true, null));
    }

    [Fact]
    public void Describe_IncludesReasonExceptForNickChanges()
    {
        Assert.Equal("Alpha entered the room",
            new XmppOccupantChange("r@c", "Alpha", XmppOccupantChangeKind.Joined).Describe());
        Assert.Equal("Alpha left the room (Logged out)",
            new XmppOccupantChange("r@c", "Alpha", XmppOccupantChangeKind.Left, Reason: " Logged out ").Describe());
        Assert.Equal("Alpha is now known as Bravo",
            new XmppOccupantChange("r@c", "Alpha", XmppOccupantChangeKind.NickChanged, "Bravo", "x").Describe());
        Assert.True(new XmppOccupantChange("r@c", "Alpha", XmppOccupantChangeKind.Kicked).Departure);
    }

    [Fact]
    public void DisplayPreferences_NewOptionsDefaultAndReadOldSettings()
    {
        var defaults = new XmppDisplayPreferences();
        Assert.True(XmppDisplayPreferences.NormalizeShowRoomPresenceNotices(defaults.ShowRoomPresenceNotices));
        Assert.False(defaults.HideNotificationsTab);

        var old = JsonSerializer.Deserialize<XmppDisplayPreferences>("""{"Use12HourClock":true}""")!;
        Assert.True(XmppDisplayPreferences.NormalizeShowRoomPresenceNotices(old.ShowRoomPresenceNotices));
        Assert.False(old.HideNotificationsTab);
        Assert.False(XmppDisplayPreferences.NormalizeShowRoomPresenceNotices(false));
    }
}
