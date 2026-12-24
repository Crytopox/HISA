using System.Text.Json;
using System.Text.Json.Serialization;
using Hisa.App.Services;
using Hisa.Rendering.Controls;

namespace Hisa.App;

/// <summary>Compiler-generated JSON for this project; see <see cref="Hisa.Core.Json.CoreJson"/>.</summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(FleetBoostWindowPreferences))]
[JsonSerializable(typeof(IntelHistoryPreferences))]
[JsonSerializable(typeof(KillmailAppService.BattleReportRequest))]
[JsonSerializable(typeof(List<MainWindowViewModel.CharacterTrackingPreference>))]
[JsonSerializable(typeof(List<MainWindowViewModel.SavedRegionToken>))]
[JsonSerializable(typeof(MainWindowViewModel.EsiCharacterDetailsResponse))]
[JsonSerializable(typeof(MainWindowViewModel.EsiOrganizationDetailsResponse))]
[JsonSerializable(typeof(MainWindowViewModel.EsiUniverseIdsResponse))]
[JsonSerializable(typeof(MainWindowViewModel.MiningOverlayAppearance))]
[JsonSerializable(typeof(MainWindowViewModel.SavedRegionToken))]
[JsonSerializable(typeof(MapEditorViewModel.RegionExchangePayload))]
[JsonSerializable(typeof(SavedStroke[]))]
[JsonSerializable(typeof(ThreatTrackerMode))]
[JsonSerializable(typeof(ThreatTrackerMode?))]
[JsonSerializable(typeof(ThreatTrackerPreferences))]
[JsonSerializable(typeof(WindowPlacementState))]
internal sealed partial class AppJson : JsonSerializerContext
{
    /// <summary>The same types read with the web defaults (case-insensitive names), as the HTTP JSON helpers do.</summary>
    internal static AppJson Web { get; } = new(new JsonSerializerOptions(JsonSerializerDefaults.Web));
    internal static AppJson Indented { get; } = new(new JsonSerializerOptions { WriteIndented = true });
}
