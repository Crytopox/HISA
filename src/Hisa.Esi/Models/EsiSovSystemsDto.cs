using System.Text.Json.Serialization;

namespace Hisa.Esi.Models;

internal sealed class EsiSovSystemsRootDto
{
    [JsonPropertyName("solar_systems")]
    public List<EsiSovSystemDto> SolarSystems { get; init; } = [];
}

internal sealed class EsiSovSystemDto
{
    [JsonPropertyName("solar_system_id")]
    public long SolarSystemId { get; init; }

    [JsonPropertyName("claim")]
    public EsiSovSystemClaimDto? Claim { get; init; }
}

internal sealed class EsiSovSystemClaimDto
{
    [JsonPropertyName("alliance")]
    public EsiSovAllianceClaimDto? Alliance { get; init; }

    [JsonPropertyName("faction")]
    public EsiSovFactionClaimDto? Faction { get; init; }

    [JsonPropertyName("unclaimed")]
    public object? Unclaimed { get; init; }
}

internal sealed class EsiSovAllianceClaimDto
{
    [JsonPropertyName("alliance_id")]
    public long AllianceId { get; init; }

    [JsonPropertyName("corporation_id")]
    public long? CorporationId { get; init; }

    [JsonPropertyName("claimed_since")]
    public DateTimeOffset? ClaimedSince { get; init; }

    [JsonPropertyName("is_capital_system")]
    public bool IsCapitalSystem { get; init; }

    [JsonPropertyName("sovereignty_hub")]
    public EsiSovHubDto? SovereigntyHub { get; init; }

    [JsonPropertyName("development")]
    public EsiSovDevelopmentDto? Development { get; init; }
}

internal sealed class EsiSovFactionClaimDto
{
    [JsonPropertyName("faction_id")]
    public long FactionId { get; init; }
}

internal sealed class EsiSovHubDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("vulnerability_window")]
    public EsiSovVulnerabilityWindowDto? VulnerabilityWindow { get; init; }
}

internal sealed class EsiSovVulnerabilityWindowDto
{
    [JsonPropertyName("start")]
    public DateTimeOffset? Start { get; init; }

    [JsonPropertyName("end")]
    public DateTimeOffset? End { get; init; }
}

internal sealed class EsiSovDevelopmentDto
{
    [JsonPropertyName("activity_defense_multiplier")]
    public double? ActivityDefenseMultiplier { get; init; }

    [JsonPropertyName("military_level")]
    public int? MilitaryLevel { get; init; }

    [JsonPropertyName("industrial_level")]
    public int? IndustrialLevel { get; init; }

    [JsonPropertyName("strategic_level")]
    public int? StrategicLevel { get; init; }
}
