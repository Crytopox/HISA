using System.Text.Json.Serialization;

namespace Hisa.Esi.Models;

internal sealed class EsiSovCampaignDto
{
    [JsonPropertyName("attackers_score")]
    public double? AttackersScore { get; init; }

    [JsonPropertyName("campaign_id")]
    public long CampaignId { get; init; }

    [JsonPropertyName("constellation_id")]
    public long ConstellationId { get; init; }

    [JsonPropertyName("defender_id")]
    public long? DefenderId { get; init; }

    [JsonPropertyName("defender_score")]
    public double? DefenderScore { get; init; }

    [JsonPropertyName("event_type")]
    public string EventType { get; init; } = string.Empty;

    [JsonPropertyName("participants")]
    public List<EsiSovCampaignParticipantDto>? Participants { get; init; }

    [JsonPropertyName("solar_system_id")]
    public long SolarSystemId { get; init; }

    [JsonPropertyName("start_time")]
    public DateTimeOffset StartTime { get; init; }

    [JsonPropertyName("structure_id")]
    public long StructureId { get; init; }
}

internal sealed class EsiSovCampaignParticipantDto
{
    [JsonPropertyName("alliance_id")]
    public long AllianceId { get; init; }

    [JsonPropertyName("score")]
    public double Score { get; init; }
}
