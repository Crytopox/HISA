namespace Hisa.Core.Models;

public sealed class SovCampaignParticipant
{
    public required long AllianceId { get; init; }
    public required double Score { get; init; }
    public string? AllianceName { get; init; }
}

public sealed class SovCampaignInfo
{
    public required long CampaignId { get; init; }
    public required long StructureId { get; init; }
    public required int SolarSystemId { get; init; }
    public required int ConstellationId { get; init; }
    public required string EventType { get; init; }
    public required DateTimeOffset StartTimeUtc { get; init; }
    public long? DefenderId { get; init; }
    public string? DefenderName { get; init; }
    public double? DefenderScore { get; init; }
    public double? AttackersScore { get; init; }
    public IReadOnlyList<SovCampaignParticipant> Participants { get; init; } = [];
    public SovSystemClaimInfo? SystemClaim { get; init; }

    /// <summary>
    /// Defender-positive bias in [-1, 1]. Positive = defender ahead, negative = attackers ahead.
    /// </summary>
    public double ScoreBias => SovCampaignScore.ComputeBias(DefenderScore, AttackersScore, Participants);
}

public sealed class SovSystemClaimInfo
{
    public required int SolarSystemId { get; init; }
    public long? AllianceId { get; init; }
    public long? CorporationId { get; init; }
    public long? FactionId { get; init; }
    public bool IsUnclaimed { get; init; }
    public bool IsCapitalSystem { get; init; }
    public DateTimeOffset? ClaimedSinceUtc { get; init; }
    public long? SovereigntyHubId { get; init; }
    public DateTimeOffset? VulnerabilityStartUtc { get; init; }
    public DateTimeOffset? VulnerabilityEndUtc { get; init; }
    public double? ActivityDefenseMultiplier { get; init; }
    public int? MilitaryLevel { get; init; }
    public int? IndustrialLevel { get; init; }
    public int? StrategicLevel { get; init; }
}

public sealed class SovCampaignSnapshot
{
    public static SovCampaignSnapshot Empty { get; } = new()
    {
        FetchedAtUtc = DateTimeOffset.MinValue,
        Source = "none",
        Campaigns = [],
        ClaimsBySystemId = new Dictionary<int, SovSystemClaimInfo>(),
        ActiveSystemIds = new HashSet<int>(),
        ActiveConstellationIds = new HashSet<int>(),
        ScoreBiasBySystemId = new Dictionary<int, double>(),
        DefenderAllianceIdBySystemId = new Dictionary<int, long>(),
        CampaignNextFetchAtUtc = DateTimeOffset.MinValue,
        SystemsNextFetchAtUtc = DateTimeOffset.MinValue
    };

    public required DateTimeOffset FetchedAtUtc { get; init; }
    public required string Source { get; init; }
    public required IReadOnlyList<SovCampaignInfo> Campaigns { get; init; }
    public required IReadOnlyDictionary<int, SovSystemClaimInfo> ClaimsBySystemId { get; init; }
    public required IReadOnlySet<int> ActiveSystemIds { get; init; }
    public required IReadOnlySet<int> ActiveConstellationIds { get; init; }
    public required IReadOnlyDictionary<int, double> ScoreBiasBySystemId { get; init; }
    public IReadOnlyDictionary<int, DateTimeOffset> StartTimeBySystemId { get; init; } =
        new Dictionary<int, DateTimeOffset>();
    public required IReadOnlyDictionary<int, long> DefenderAllianceIdBySystemId { get; init; }
    public DateTimeOffset CampaignNextFetchAtUtc { get; init; }
    public DateTimeOffset SystemsNextFetchAtUtc { get; init; }
}

public static class SovCampaignScore
{
    public static double ComputeBias(
        double? defenderScore,
        double? attackersScore,
        IReadOnlyList<SovCampaignParticipant>? participants = null)
    {
        if (defenderScore is { } def && attackersScore is { } atk)
        {
            var total = def + atk;
            if (total <= 0)
            {
                return 0;
            }

            // Map defender share [0,1] onto [-1, 1] centered at 0.5.
            return Math.Clamp(((def / total) - 0.5) * 2.0, -1.0, 1.0);
        }

        if (participants is { Count: > 0 })
        {
            var max = participants.Max(p => p.Score);
            var min = participants.Min(p => p.Score);
            if (max <= min)
            {
                return 0;
            }

            // Freeport has no fixed defender; treat spread as contested intensity toward 0.
            return 0;
        }

        return 0;
    }
}
