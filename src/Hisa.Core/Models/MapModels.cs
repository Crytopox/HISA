using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Hisa.Core.Models;

public enum MapViewMode
{
    Universe = 0,
    UniverseRegions = 1,
    Region = 2
}

public enum MapCoordinateMode
{
    ThreeDProjectedXZ = 0,
    SdePlanarXY = 1
}

public enum MapNodeColorMode
{
    None = 0,
    Hostiles = 11,
    Security = 1,
    Region = 2,
    Star = 3,
    NullsecTrueSec = 4,
    JoveObservatory = 5,
    IceBelts = 6,
    Storms = 7,
    Wormholes = 8,
    SovUpgrades = 9,
    Incursions = 10,
    SystemJumps = 12,
    ShipKills = 13,
    PodKills = 14,
    NpcKills = 15,
    AnsiblexZone = 16,
    PharoluxCynoBeacon = 17,
    SovCampaigns = 18,
    /// <summary>Sov holders grouped by coalition (an alliance in none shows on its own).</summary>
    Sovereignty = 19,
    /// <summary>Sov holders by alliance, each with its own colour, no coalition grouping.</summary>
    SovereigntyAlliances = 20
}

public sealed class HostileColorSettings
{
    public bool FollowTheme { get; init; }
    public int LowMaxHostiles { get; init; } = 5;
    public int MediumMaxHostiles { get; init; } = 15;
    public int HighMaxHostiles { get; init; } = 25;
    public string LowColorHex { get; init; } = "#E6D86C";
    public string MediumColorHex { get; init; } = "#EE8639";
    public string HighColorHex { get; init; } = "#D90F13";
    public string AboveHighColorHex { get; init; } = "#DD008C";
}

public static class RegionIds
{
    public const int UuaF4 = 10000004;
    public const int J7HzF = 10000017;
    public const int A821A = 10000019;
}

public sealed class MapGraph
{
    public required IReadOnlyList<MapNode> Nodes { get; init; }
    public required IReadOnlyList<MapLink> Links { get; init; }

    /// <summary>
    /// Identity of the node/link layout. Two graphs with the same non-null key have identical node ids,
    /// order, positions, static metadata and links, and differ only in live overlay data (storms, sov,
    /// incursions, activity...). Renderers use it to keep layout-derived caches across overlay refreshes.
    /// </summary>
    public object? LayoutKey { get; init; }
}

public sealed class MapNode
{
    public required long Id { get; init; }
    public required string Name { get; init; }
    public required double X { get; init; }
    public required double Y { get; init; }
    public double? PositionX { get; init; }
    public double? PositionY { get; init; }
    public double? PositionZ { get; init; }
    public double? Security { get; init; }
    public int? SunTypeId { get; init; }
    public string? StarTypeName { get; init; }
    public string? SpectralClass { get; init; }
    public bool HasJoveObservatory { get; init; }
    public bool HasNpcStation { get; init; }
    public int IceFieldCount { get; init; }
    public IReadOnlyList<int> PlanetTypeIds { get; init; } = [];
    public int? RegionId { get; init; }
    public string? RegionName { get; init; }
    public int? ConstellationId { get; init; }
    public string? ConstellationName { get; init; }
    public IReadOnlyList<StormEffect> StormEffects { get; init; } = [];
    public IReadOnlyList<HubWormholeConnection> HubWormholeConnections { get; init; } = [];
    public IReadOnlyList<SovUpgradeEntry> SovUpgrades { get; init; } = [];
    public bool HasActiveIncursion { get; init; }
    public bool HasActiveSovCampaign { get; init; }
    /// <summary>Defender-positive bias in [-1, 1] when a SOV campaign is active in this system.</summary>
    public double SovCampaignScoreBias { get; init; }
    public long? SovCampaignDefenderAllianceId { get; init; }
    public DateTimeOffset? SovCampaignStartTimeUtc { get; init; }
    /// <summary>Who holds sovereignty here (colour + territory group), from ESI sovereignty and the coalition data.</summary>
    public SovereigntyHolder? SovHolder { get; init; }
    public bool HasPharoluxCynoBeacon { get; init; }
    public int SystemJumps { get; init; }
    public int ShipKills { get; init; }
    public int PodKills { get; init; }
    public int NpcKills { get; init; }
}

public sealed class PlanetTypeInfo
{
    public required int TypeId { get; init; }
    public required string Name { get; init; }
}

public sealed class SovUpgradeEntry
{
    public required string UpgradeName { get; init; }
    public int Tier { get; init; }
    // Mineral prospecting arrays use this to dim their map icon while the site is unavailable.
    public MiningSiteStatus MiningSiteStatus { get; init; } = MiningSiteStatus.Available;
    public DateTime? MiningSiteAvailableAtUtc { get; init; }
}

public sealed class MapSovUpgradeHit
{
    public required long SolarSystemId { get; init; }
    public required string UpgradeName { get; init; }
    public required int Tier { get; init; }
}

public enum MiningSiteStatus
{
    Available = 0,
    Cleared = 1,
    Missing = 2
}

public sealed class MiningSiteReport
{
    public required int SolarSystemId { get; init; }
    public required string UpgradeName { get; init; }
    public required int Tier { get; init; }
    public MiningSiteStatus Status { get; init; }
    public required DateTime ReportedAtUtc { get; init; }
    public DateTime? AvailableAtUtc { get; init; }
    public DateTime? AlertEmittedAtUtc { get; init; }
}

public sealed class MiningSiteReportRecord
{
    public required int SolarSystemId { get; init; }
    public required string SolarSystemName { get; init; }
    public required string UpgradeName { get; init; }
    public required int Tier { get; init; }
    public MiningSiteStatus Status { get; init; }
    public required DateTime ReportedAtUtc { get; init; }
    public DateTime? AvailableAtUtc { get; init; }
}

public enum SovImportMode
{
    Replace = 0,
    UpdateOnChange = 1,
    Append = 2
}

public sealed class SovImportResult
{
    public required int ParsedSystems { get; init; }
    public required int ParsedUpgrades { get; init; }
    public required int TotalSystemsAfterImport { get; init; }
}

public sealed class PharoluxCynoImportResult
{
    public required int ParsedSystems { get; init; }
    public required int UnrecognizedNames { get; init; }
    public required int TotalSystemsAfterImport { get; init; }
}

public sealed class PharoluxCynoSystemRecord
{
    public required int SolarSystemId { get; init; }
    public required string SolarSystemName { get; init; }
}

public sealed class SovSystemUpgradeRecord
{
    public required int SolarSystemId { get; init; }
    public required string SolarSystemName { get; init; }
    public required IReadOnlyList<SovUpgradeEntry> Upgrades { get; init; }
}

public sealed class AnsiblexLinkEntry
{
    public required int FromSolarSystemId { get; init; }
    public required int ToSolarSystemId { get; init; }
}

public sealed class AnsiblexImportResult
{
    public required int ParsedLinks { get; init; }
    public required int TotalLinksAfterImport { get; init; }
    public required int DuplicateOrInvalidLinksSkipped { get; init; }
    public required int UnresolvedSystemNamesCount { get; init; }
    public required IReadOnlyList<string> UnresolvedSystemNames { get; init; }
}

public sealed class AnsiblexLinkRecord
{
    public required int FromSolarSystemId { get; init; }
    public required string FromSolarSystemName { get; init; }
    public required int ToSolarSystemId { get; init; }
    public required string ToSolarSystemName { get; init; }
}

public sealed class AnsiblexCapitalState
{
    public required int SolarSystemId { get; init; }
    public required string SolarSystemName { get; init; }
    public double? PositionX { get; init; }
    public double? PositionY { get; init; }
    public double? PositionZ { get; init; }
}

public sealed class AnsiblexSystemZone
{
    public required int Zone { get; init; }
    public required double DistanceLy { get; init; }
}

public sealed class AnsiblexPlanningSnapshot
{
    public string? CapitalSystemName { get; init; }
    public required string ShipClassName { get; init; }
    public required string Summary { get; init; }
    public required IReadOnlyList<AnsiblexPlanningLink> Links { get; init; }
}

public sealed class AnsiblexPlanningLink
{
    public required string FromSystemName { get; init; }
    public required string ToSystemName { get; init; }
    public required string FromZoneText { get; init; }
    public required string ToZoneText { get; init; }
    public required string TowardToText { get; init; }
    public required string TowardFromText { get; init; }
}

public enum MapSearchKind
{
    Region = 0,
    Constellation = 1,
    SolarSystem = 2
}

public sealed class MapSearchCandidate
{
    public required MapSearchKind Kind { get; init; }
    public required string Name { get; init; }
    public int? RegionId { get; init; }
    public string? RegionName { get; init; }
    public int? ConstellationId { get; init; }
    public long? SolarSystemId { get; init; }

    public override string ToString()
    {
        var prefix = Kind switch
        {
            MapSearchKind.Region => "Region",
            MapSearchKind.Constellation => "Constellation",
            MapSearchKind.SolarSystem => "System",
            _ => "Result"
        };

        return Kind switch
        {
            MapSearchKind.SolarSystem when !string.IsNullOrWhiteSpace(RegionName) => $"{prefix}: {Name} | {RegionName}",
            MapSearchKind.Constellation when !string.IsNullOrWhiteSpace(RegionName) => $"{prefix}: {Name} | {RegionName}",
            _ => $"{prefix}: {Name}"
        };
    }
}

public sealed class MapSearchFocus
{
    public MapSearchKind Kind { get; init; }
    public int? RegionId { get; init; }
    public int? ConstellationId { get; init; }
    public long? SolarSystemId { get; init; }
    public bool PreferPreserveZoom { get; init; }
}

public sealed class MapViewportState
{
    public required double Zoom { get; init; }
    public required double PanOffsetX { get; init; }
    public required double PanOffsetY { get; init; }
}

public sealed class MapLink
{
    public required long FromId { get; init; }
    public required long ToId { get; init; }
}

public sealed class MapSystemMetadata
{
    public required long SolarSystemId { get; init; }
    public required string SolarSystemName { get; init; }
    public int? ConstellationId { get; init; }
    public string? ConstellationName { get; init; }
    public int? RegionId { get; init; }
    public string? RegionName { get; init; }
}

public sealed class MapSystemPosition
{
    public required long SolarSystemId { get; init; }
    public required string SolarSystemName { get; init; }
    public string? ConstellationName { get; init; }
    public string? RegionName { get; init; }
    public required double PositionX { get; init; }
    public required double PositionY { get; init; }
    public required double PositionZ { get; init; }
}

public sealed class JumpRangeOriginDisplay
{
    public required long NodeId { get; init; }
    public required string SystemName { get; init; }
    public required double RangeLy { get; init; }
    public required uint ColorArgb { get; init; }
    public required string ColorHex { get; init; }
}

public sealed class JumpRangeOriginSettings
{
    public required long SolarSystemId { get; init; }
    public required string SolarSystemName { get; init; }
    public required double PositionX { get; init; }
    public required double PositionY { get; init; }
    public required double PositionZ { get; init; }
    public required double RangeLy { get; init; }
}

public sealed class JumpRangeDistanceDisplay
{
    public required long OriginNodeId { get; init; }
    public required string OriginSystemName { get; init; }
    public required double DistanceLy { get; init; }
    public required double MaxLy { get; init; }
    public required bool IsInRange { get; init; }
}

public enum SystemMarkIconKind
{
    Pin = 0,
    Home = 1,
    Clone = 2,
    Industry = 3,
    Market = 4,
    Staging = 5,
    Mining = 6,
    Capital = 7,
    Station = 8,
    Star = 9,
    Flag = 10,
    Shield = 11,
    Crosshair = 12,
    Warning = 13
}

public static class SystemMarkIcons
{
    public static IReadOnlyList<SystemMarkIconKind> All { get; } = Enum.GetValues<SystemMarkIconKind>();

    public static string GetDisplayName(SystemMarkIconKind kind) => kind switch
    {
        SystemMarkIconKind.Pin => "Pin",
        SystemMarkIconKind.Home => "Home",
        SystemMarkIconKind.Clone => "Clone",
        SystemMarkIconKind.Industry => "Industry",
        SystemMarkIconKind.Market => "Market",
        SystemMarkIconKind.Staging => "Staging",
        SystemMarkIconKind.Mining => "Mining",
        SystemMarkIconKind.Capital => "Capital",
        SystemMarkIconKind.Station => "Station",
        SystemMarkIconKind.Star => "Star",
        SystemMarkIconKind.Flag => "Flag",
        SystemMarkIconKind.Shield => "Shield",
        SystemMarkIconKind.Crosshair => "Crosshair",
        SystemMarkIconKind.Warning => "Warning",
        _ => kind.ToString()
    };
}

public sealed class UserSystemMark
{
    public required long SolarSystemId { get; init; }
    public required string SolarSystemName { get; init; }
    public string? RegionName { get; init; }
    public SystemMarkIconKind? IconKind { get; init; }
    public string? Label { get; init; }
    public required string ColorHex { get; init; }
    public bool ShowIcon { get; init; } = true;
    public bool ShowLabel { get; init; }
}

public sealed class UserSystemMarkDisplay
{
    public required long NodeId { get; init; }
    public required string SystemName { get; init; }
    public string? RegionName { get; init; }
    public SystemMarkIconKind? IconKind { get; init; }
    public string? Label { get; init; }
    public required uint ColorArgb { get; init; }
    public required string ColorHex { get; init; }
    public required bool ShowIcon { get; init; }
    public required bool ShowLabel { get; init; }
}

public sealed class RegionOption : INotifyPropertyChanged
{
    private bool _isFavorite;

    public event PropertyChangedEventHandler? PropertyChanged;

    public required int RegionId { get; init; }
    public required string RegionName { get; init; }
    public RegionOptionKind Kind { get; init; } = RegionOptionKind.Regular;
    public bool IsHeader { get; init; }
    public bool CanToggleFavorite => !IsHeader;
    public string FavoriteGlyph => IsFavorite ? "★" : "☆";
    public string FavoriteButtonToolTip => IsFavorite ? "Remove from favorites" : "Add to favorites";
    public string FavoriteGlyphColor => IsFavorite ? "#E7C85A" : "#8FA5C4";
    public int FavoriteGlyphFontSize => IsFavorite ? 14 : 12;

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value)
            {
                return;
            }

            _isFavorite = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteGlyph)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteButtonToolTip)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteGlyphColor)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteGlyphFontSize)));
        }
    }

    public override string ToString() => RegionName;
}

public enum RegionOptionKind
{
    Regular = 0,
    Combined = 1,
    Custom = 2
}
