using Hisa.Core.Models;

namespace Hisa.Core.Tests;

public sealed class BeehiveStatusTests
{
    [Theory]
    [InlineData("Status: Green", BeehiveState.Green)]
    [InlineData("STATUS : BLUE", BeehiveState.Blue)]
    [InlineData("Status - yellow!", BeehiveState.Yellow)]
    [InlineData("Status: **RED**", BeehiveState.Red)]
    [InlineData("Statsu: Green", BeehiveState.Green)]
    [InlineData("Status: Threats Incomming", BeehiveState.ThreatsIncoming)]
    [InlineData("STATUS: NO NEW  BEACONS!", BeehiveState.NoNewBeacons)]
    [InlineData("Status: OFFLINE", BeehiveState.Offline)]
    [InlineData("STATUS — **Spooling-Up** (please wait)", BeehiveState.SpoolingUp)]
    [InlineData("Status: Spoling up", BeehiveState.SpoolingUp)]
    [InlineData("Status: GREEN — Fleet is ready", BeehiveState.Green)]
    [InlineData("Status: No-new-beacons | Wait for FC", BeehiveState.NoNewBeacons)]
    [InlineData("Status: Threats incoming! Dock up", BeehiveState.ThreatsIncoming)]
    [InlineData("Status: Green - Red", BeehiveState.Unknown)]
    [InlineData("Red Loot Alliance Buyback", BeehiveState.Unknown)]
    [InlineData("Status: Red Loot", BeehiveState.Unknown)]
    [InlineData("Status: Bed", BeehiveState.Unknown)]
    [InlineData("Status: Red / Green", BeehiveState.Unknown)]
    [InlineData("Status: Green\nStatus: Red", BeehiveState.Unknown)]
    [InlineData("Beehive is OFFLINE.\nStatus: Green", BeehiveState.Unknown)]
    [InlineData("Status: Stand by", BeehiveState.Unknown)]
    [InlineData("", BeehiveState.Unknown)]
    public void OnlyRecognizesClearStatusFields(string topic, BeehiveState expected) =>
        Assert.Equal(expected, BeehiveStatus.Parse(topic).State);

    [Fact]
    public void SpoolingUpExcludesBeaconInstructionsAndTranslations()
    {
        const string topic = """
            Welcome to Beehive!

            FC: Eaze Gamez
            Status: SPOOLING UP - Do Not Drop Beacons Yet!
            舰队活动即将开始，请暂勿开始。
            Начинается активность флота. Пожалуйста, пока не начинайте.
            """;
        var status = BeehiveStatus.Parse(topic);
        Assert.Equal(BeehiveState.SpoolingUp, status.State);
        Assert.Equal("Status: SPOOLING UP", topic.Substring(status.Start, status.Length));
    }

    [Fact]
    public void OfflineAnnouncementExcludesTranslationsAndBuybackText()
    {
        const string topic = """
            Welcome to Beehive!

             Beehive is OFFLINE. For Rorqual assistance, use delve911.
             Beehive 处于离线状态。 长须鯨级 - 如需协助，请使用“delve911”频道。
             Beehive не в сети. Rorqual - Для получения помощи используйте канал «delve911».

            Join the new Beehive Discord!
            https://esi.goonfleet.com/Manage/Discord
            C.R.A.B. / Abyssal Red Loot Alliance Buyback
            https://goonfleet.com/index.php/topic/331317-crab-red-loot-alliance-buyback/
            """;
        var status = BeehiveStatus.Parse(topic);
        Assert.Equal(BeehiveState.Offline, status.State);
        Assert.Equal("Beehive is OFFLINE", topic.Substring(status.Start, status.Length));
    }
}
