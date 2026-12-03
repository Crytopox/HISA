using System.Text.Json.Serialization;

namespace Hisa.Esi.Models;

internal sealed class EsiUniverseNameDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; init; } = string.Empty;
}
