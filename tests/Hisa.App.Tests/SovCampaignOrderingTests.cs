using Avalonia.Headless.XUnit;
using Hisa.Core.Models;

namespace Hisa.App.Tests;

public sealed class SovCampaignOrderingTests
{
    [AvaloniaFact]
    public void CampaignsAreLiveFirstThenBySoonestStartWithStableTies()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        SovCampaignInfo[] campaigns =
        [
            Campaign(5, now.AddHours(2)),
            Campaign(4, now.AddMinutes(1)),
            Campaign(2, now.AddHours(-1)),
            Campaign(1, now),
            Campaign(3, now.AddMinutes(1))
        ];

        Assert.Equal(new long[] { 1, 2, 3, 4, 5 },
            MainWindowViewModel.OrderSovCampaigns(campaigns, now).Select(c => c.CampaignId));
    }

    private static SovCampaignInfo Campaign(long id, DateTimeOffset starts) => new()
    {
        CampaignId = id,
        StructureId = id,
        SolarSystemId = 30000001,
        ConstellationId = 20000001,
        EventType = "ihub_defense",
        StartTimeUtc = starts
    };
}
