using System.Text.Json.Serialization;

namespace Hisa.Esi.Models;

internal sealed class EsiUniverseNameDto
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; set; } = string.Empty;
}
