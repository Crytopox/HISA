using System.Text.Json;
using System.Text.Json.Serialization;
using Hisa.Esi.Auth;
using Hisa.Esi.Clients;
using Hisa.Esi.Models;

namespace Hisa.Esi;

/// <summary>Compiler-generated JSON for this project; see <see cref="Hisa.Core.Json.CoreJson"/>.</summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Dictionary<string, EveCharacterResolver.CachedIdentity>))]
[JsonSerializable(typeof(EsiServerStatusDto))]
[JsonSerializable(typeof(EsiSovSystemsRootDto))]
[JsonSerializable(typeof(EsiStoredToken))]
[JsonSerializable(typeof(EsiTokenResponse))]
[JsonSerializable(typeof(List<EsiIncursionDto>))]
[JsonSerializable(typeof(List<EsiSovCampaignDto>))]
[JsonSerializable(typeof(List<EsiSystemJumpDto>))]
[JsonSerializable(typeof(List<EsiSystemKillDto>))]
[JsonSerializable(typeof(List<EsiUniverseNameDto>))]
[JsonSerializable(typeof(JsonElement))] // What an untyped (object) property is read as.
internal sealed partial class EsiJson : JsonSerializerContext
{
    /// <summary>The same types read with the web defaults (case-insensitive names), as the HTTP JSON helpers do.</summary>
    internal static EsiJson Web { get; } = new(new JsonSerializerOptions(JsonSerializerDefaults.Web));
}
