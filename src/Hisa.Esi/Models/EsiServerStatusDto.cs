using System.Text.Json.Serialization;

namespace Hisa.Esi.Models;

internal sealed class EsiServerStatusDto
{
    [JsonPropertyName("players")]
    public int Players { get; init; }

    [JsonPropertyName("server_version")]
    public string? ServerVersion { get; init; }

    [JsonPropertyName("start_time")]
    public DateTimeOffset? StartTime { get; init; }

    [JsonPropertyName("vip")]
    public bool? Vip { get; init; }
}
