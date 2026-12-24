using System.Text.Json;
using System.Text.Json.Serialization;
using Hisa.Core.Models;
using Hisa.Services.Background;
using Hisa.Services.SovCampaigns;
using Hisa.Services.SovCampaigns;
using Hisa.Services.Standings;
using Hisa.Services.Storm;
using Hisa.Services.SystemActivity;
using Hisa.Services.Storm;
using Hisa.Services.SystemActivity;
using Hisa.Services.Xmpp;

namespace Hisa.Services;

/// <summary>Compiler-generated JSON for this project; see <see cref="Hisa.Core.Json.CoreJson"/>.</summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(long[]))]
[JsonSerializable(typeof(IntelChatLogFeedHostedService.EsiUniverseIdsResponse))]
[JsonSerializable(typeof(IntelChatLogFeedHostedService.ZkillSequenceDto))]
[JsonSerializable(typeof(MiningSessionLogFeedHostedService.GasPriceCachePayload))]
[JsonSerializable(typeof(MiningSessionLogFeedHostedService.OreReferenceCachePayload))]
[JsonSerializable(typeof(MiningSessionLogFeedHostedService.OreEnvelope<List<MiningSessionLogFeedHostedService.GasPriceDto>>))]
[JsonSerializable(typeof(MiningSessionLogFeedHostedService.OreEnvelope<List<MiningSessionLogFeedHostedService.IceOreDto>>))]
[JsonSerializable(typeof(MiningSessionLogFeedHostedService.OreEnvelope<List<MiningSessionLogFeedHostedService.MoonOreDto>>))]
[JsonSerializable(typeof(MiningSessionLogFeedHostedService.OreEnvelope<List<MiningSessionLogFeedHostedService.StandardOreDto>>))]
[JsonSerializable(typeof(MiningSessionLogFeedHostedService.OreEnvelope<MiningSessionLogFeedHostedService.PrismaticiteDto>))]
[JsonSerializable(typeof(StandingsService.AllianceDto))]
[JsonSerializable(typeof(StandingsService.NameDto[]))]
[JsonSerializable(typeof(StandingsService.StoredDirectory))]
[JsonSerializable(typeof(XmppClientService.SavedSettings))]
[JsonSerializable(typeof(IReadOnlyList<IncursionInfo>))]
[JsonSerializable(typeof(StormStateService.Fingerprint), TypeInfoPropertyName = "StormFingerprint")]
[JsonSerializable(typeof(SystemActivityStateService.Fingerprint), TypeInfoPropertyName = "ActivityFingerprint")]
[JsonSerializable(typeof(SovCampaignStateService.Fingerprint), TypeInfoPropertyName = "SovCampaignFingerprint")]
[JsonSerializable(typeof(Dictionary<long, IReadOnlyList<HubWormholeConnection>>), TypeInfoPropertyName = "HubWormholeFingerprint")]
internal sealed partial class ServicesJson : JsonSerializerContext
{
    /// <summary>The same types read with the web defaults (case-insensitive names), as the HTTP JSON helpers do.</summary>
    internal static ServicesJson Web { get; } = new(new JsonSerializerOptions(JsonSerializerDefaults.Web));
}
