using Hisa.Core.Models;

namespace Hisa.Core.Tests;

public sealed class SovCampaignScoreTests
{
    [Theory]
    [InlineData(0.6, 0.4, 0.2)]
    [InlineData(0.4, 0.6, -0.2)]
    [InlineData(0.5, 0.5, 0.0)]
    [InlineData(1.0, 0.0, 1.0)]
    [InlineData(0.0, 1.0, -1.0)]
    public void ComputeBias_UsesDefenderAttackerScores(double defender, double attacker, double expected)
    {
        var bias = SovCampaignScore.ComputeBias(defender, attacker);
        Assert.Equal(expected, bias, 9);
    }

    [Fact]
    public void ComputeBias_FreeportParticipants_ReturnsZero()
    {
        var participants = new[]
        {
            new SovCampaignParticipant { AllianceId = 1, Score = 0.7 },
            new SovCampaignParticipant { AllianceId = 2, Score = 0.3 }
        };

        Assert.Equal(0, SovCampaignScore.ComputeBias(null, null, participants));
    }

    [Fact]
    public void SovCampaignInfo_ScoreBias_ReflectsScores()
    {
        var campaign = new SovCampaignInfo
        {
            CampaignId = 1,
            StructureId = 2,
            SolarSystemId = 30000001,
            ConstellationId = 20000001,
            EventType = "ihub_defense",
            StartTimeUtc = DateTimeOffset.UtcNow,
            DefenderScore = 0.75,
            AttackersScore = 0.25
        };

        Assert.Equal(0.5, campaign.ScoreBias, 9);
    }
}
