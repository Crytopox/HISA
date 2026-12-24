using System.Text.Json;
using System.Text.Json.Serialization;
using Hisa.Core.Models;

namespace Hisa.Core.Json;

/// <summary>
/// Compiler-generated JSON for the types in this project, and the plain values stored as settings. Native AOT has no
/// reflection-based JSON, so every type that is saved or downloaded has to be listed in one of these contexts
/// (JsonContextTests fails when one is missing). Metadata only: the output then follows the options of the caller.
/// Give listed types <c>set</c> rather than <c>init</c> on properties with a default value: generated code resets
/// an <c>init</c> property that is absent from the JSON to zero or null.
/// </summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(bool?))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(double?))]
[JsonSerializable(typeof(decimal))]
[JsonSerializable(typeof(decimal?))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(long[]))]
[JsonSerializable(typeof(List<int>))]
[JsonSerializable(typeof(List<long>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(HubWormholeMarkerMode))]
[JsonSerializable(typeof(HubWormholeMarkerMode?))]
[JsonSerializable(typeof(MapCoordinateMode))]
[JsonSerializable(typeof(MapCoordinateMode?))]
[JsonSerializable(typeof(MapNodeColorMode))]
[JsonSerializable(typeof(MapNodeColorMode?))]
[JsonSerializable(typeof(MapViewMode))]
[JsonSerializable(typeof(MapViewMode?))]
[JsonSerializable(typeof(MiningOverlayRangeMode))]
[JsonSerializable(typeof(MiningOverlayRangeMode?))]
[JsonSerializable(typeof(MiningStatsRangeMode))]
[JsonSerializable(typeof(MiningStatsRangeMode?))]
[JsonSerializable(typeof(AlertPopupSettings))]
[JsonSerializable(typeof(AppliedTheme))]
[JsonSerializable(typeof(CoalitionDataSet))]
[JsonSerializable(typeof(Dictionary<int, List<SovUpgradeEntry>>))]
[JsonSerializable(typeof(Dictionary<string, MiningSiteReport>))]
[JsonSerializable(typeof(EveDiscoveryPreferences))]
[JsonSerializable(typeof(EveLocalCharacterLink[]))]
[JsonSerializable(typeof(EveSettingsBackup))]
[JsonSerializable(typeof(FormationLibrary))]
[JsonSerializable(typeof(HostileColorSettings))]
[JsonSerializable(typeof(List<AlertRule>))]
[JsonSerializable(typeof(List<AnsiblexLinkEntry>))]
[JsonSerializable(typeof(List<JumpRangeOriginSettings>))]
[JsonSerializable(typeof(List<ThreatWatchEntry>))]
[JsonSerializable(typeof(List<UserSystemMark>))]
[JsonSerializable(typeof(List<XmppMessageFilter>))]
[JsonSerializable(typeof(MapViewportState))]
[JsonSerializable(typeof(PilotThreatProfile))]
[JsonSerializable(typeof(ProbeFormation[]))]
[JsonSerializable(typeof(StandingsSettings))]
[JsonSerializable(typeof(ThemeDefinition))]
[JsonSerializable(typeof(XmppAlertSoundPreferences))]
[JsonSerializable(typeof(XmppDisplayPreferences))]
[JsonSerializable(typeof(XmppMessage))]
[JsonSerializable(typeof(XmppMessageFilter[]))]
[JsonSerializable(typeof(XmppOwnPresencePreferences))]
[JsonSerializable(typeof(XmppWorkspace))]
public sealed partial class CoreJson : JsonSerializerContext
{
}
