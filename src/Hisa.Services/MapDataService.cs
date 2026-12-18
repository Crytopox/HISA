using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.Standings;
using Hisa.Data.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Hisa.Services;

public sealed class MapDataService : IMapDataService
{
    private const int LayoutRegionSyntheticBase = 2_000_000_000;
    // These regions are available to map navigation even without inter-region gates.
    private static readonly string AdditionalRegionIds = FormattableString.Invariant($"{RegionIds.UuaF4}, {RegionIds.J7HzF}, {RegionIds.A821A}");
    private static readonly Lazy<IReadOnlyDictionary<int, StaticSolarSystemData>> StaticSolarSystemDataById = new(LoadStaticSolarSystemDataById);
    private readonly Lazy<IReadOnlyDictionary<int, IReadOnlyList<int>>> _planetTypeIdsBySolarSystemId;
    private readonly ISdeDatabase _sdeDatabase;
    private readonly IMapLayoutDataService _mapLayoutDataService;
    private readonly IStormStateService _stormStateService;
    private readonly IHubWormholeStateService _hubWormholeStateService;
    private readonly ISovUpgradeStateService _sovUpgradeStateService;
    private readonly IMiningSiteTrackerService _miningSiteTrackerService;
    private readonly IIncursionStateService _incursionStateService;
    private readonly ISovCampaignStateService _sovCampaignStateService;
    private readonly IPharoluxCynoBeaconStateService _pharoluxCynoBeaconStateService;
    private readonly ISystemActivityStateService _systemActivityStateService;
    private readonly IStandingsService? _standings;

    private readonly object _systemJumpGraphGate = new();
    private Task<MapGraph>? _systemJumpGraphTask;

    private sealed record StaticSolarSystemData(bool HasJoveObservatory, int IceFieldCount);

    private IReadOnlyList<SovUpgradeEntry> DecorateMiningSites(int solarSystemId, IReadOnlyList<SovUpgradeEntry> upgrades)
    {
        return upgrades.Select(upgrade =>
        {
            if (!upgrade.UpgradeName.EndsWith(" Prospecting Array", StringComparison.OrdinalIgnoreCase)) return upgrade;
            var report = _miningSiteTrackerService.CurrentReports.GetValueOrDefault(MiningSiteTrackerService.Key(solarSystemId, upgrade.UpgradeName, upgrade.Tier));
            var waiting = report is not null && report.AvailableAtUtc > DateTime.UtcNow;
            return new SovUpgradeEntry { UpgradeName = upgrade.UpgradeName, Tier = upgrade.Tier, MiningSiteStatus = waiting ? report!.Status : MiningSiteStatus.Available, MiningSiteAvailableAtUtc = waiting ? report!.AvailableAtUtc : null };
        }).ToList();
    }

    public MapDataService(
        ISdeDatabase sdeDatabase,
        IMapLayoutDataService mapLayoutDataService,
        IStormStateService stormStateService,
        IHubWormholeStateService hubWormholeStateService,
        ISovUpgradeStateService sovUpgradeStateService,
        IMiningSiteTrackerService miningSiteTrackerService,
        IIncursionStateService incursionStateService,
        ISovCampaignStateService sovCampaignStateService,
        ISystemActivityStateService systemActivityStateService,
        IPharoluxCynoBeaconStateService pharoluxCynoBeaconStateService,
        IStandingsService? standings = null)
    {
        _sdeDatabase = sdeDatabase;
        _mapLayoutDataService = mapLayoutDataService;
        _stormStateService = stormStateService;
        _hubWormholeStateService = hubWormholeStateService;
        _sovUpgradeStateService = sovUpgradeStateService;
        _miningSiteTrackerService = miningSiteTrackerService;
        _incursionStateService = incursionStateService;
        _sovCampaignStateService = sovCampaignStateService;
        _systemActivityStateService = systemActivityStateService;
        _pharoluxCynoBeaconStateService = pharoluxCynoBeaconStateService;
        _standings = standings;
        _planetTypeIdsBySolarSystemId = new(LoadPlanetTypeIdsBySolarSystemId);
    }

    /// <summary>The system's sov holder with its map colour and territory group; null when unclaimed or NPC-held.</summary>
    private SovereigntyHolder? SovHolderFor(SovCampaignSnapshot sovereignty, int solarSystemId, StandingsIndex? standings,
        SovColors? colors = null)
    {
        if (standings is null || !sovereignty.ClaimsBySystemId.TryGetValue(solarSystemId, out var claim) || claim.AllianceId is not > 0)
        {
            return null;
        }

        var allianceId = claim.AllianceId.Value;
        return standings.HolderFor(allianceId, _standings?.FindAlliance(allianceId),
            colors?.ByAlliance.GetValueOrDefault(allianceId), colors?.Loose.GetValueOrDefault(allianceId));
    }

    /// <summary>Map-aware alliance colours: per alliance (alliance view) and for alliances in no coalition (coalition view).</summary>
    internal sealed record SovColors(IReadOnlyDictionary<long, string> ByAlliance, IReadOnlyDictionary<long, string> Loose);

    private readonly object _sovColorsGate = new();
    private (SovCampaignSnapshot Snapshot, StandingsIndex Index, SovColors Colors)? _sovColorsCache;

    /// <summary>For the universe graph, whose links already are every stargate.</summary>
    private SovColors? GetSovColors(SovCampaignSnapshot sovereignty, StandingsIndex? standings, IReadOnlyList<MapLink> universeLinks)
    {
        if (standings is null || sovereignty.ClaimsBySystemId.Count == 0) return null;
        if (TryGetCachedSovColors(sovereignty, standings) is { } cached) return cached;
        return CacheSovColors(sovereignty, standings, BuildSovColors(sovereignty, standings, universeLinks));
    }

    private SovColors? TryGetCachedSovColors(SovCampaignSnapshot sovereignty, StandingsIndex standings)
    {
        lock (_sovColorsGate)
        {
            return _sovColorsCache is { } cached && ReferenceEquals(cached.Snapshot, sovereignty) && ReferenceEquals(cached.Index, standings)
                ? cached.Colors
                : null;
        }
    }

    private SovColors CacheSovColors(SovCampaignSnapshot sovereignty, StandingsIndex standings, SovColors colors)
    {
        lock (_sovColorsGate)
        {
            _sovColorsCache = (sovereignty, standings, colors);
        }

        return colors;
    }

    private async Task<SovColors?> GetSovColorsAsync(SovCampaignSnapshot sovereignty, StandingsIndex? standings)
    {
        if (standings is null || sovereignty.ClaimsBySystemId.Count == 0) return null;
        if (TryGetCachedSovColors(sovereignty, standings) is { } cached) return cached;

        IReadOnlyList<MapLink> links;
        try
        {
            links = (await GetSystemJumpGraphAsync()).Links;
        }
        catch
        {
            links = []; // Without gates the colours are still distinct, just not neighbour-aware.
        }

        return CacheSovColors(sovereignty, standings, BuildSovColors(sovereignty, standings, links));
    }

    internal static SovColors BuildSovColors(SovCampaignSnapshot sovereignty, StandingsIndex standings, IReadOnlyList<MapLink> links)
    {
        var allianceBySystem = new Dictionary<long, long>();
        foreach (var (systemId, claim) in sovereignty.ClaimsBySystemId)
        {
            if (claim.AllianceId is > 0) allianceBySystem[systemId] = claim.AllianceId.Value;
        }

        var edges = links.Select(l => (l.FromId, l.ToId)).ToList();
        var pinned = new Dictionary<long, string>();
        foreach (var allianceId in allianceBySystem.Values.Distinct())
        {
            if (standings.PinnedColor(allianceId) is { } color) pinned[allianceId] = color;
        }

        var byAlliance = TerritoryColorAssigner.Assign(allianceBySystem, edges, pinned);

        // Coalition view: each coalition is one group with its fixed colour; loose alliances pick around them.
        var coalitionGroup = new Dictionary<string, long>(StringComparer.Ordinal);
        var fixedColors = new Dictionary<long, string>(pinned);
        var groupBySystem = new Dictionary<long, long>();
        foreach (var (systemId, allianceId) in allianceBySystem)
        {
            if (standings.CoalitionOf(allianceId) is { } coalition)
            {
                if (!coalitionGroup.TryGetValue(coalition.Id, out var group))
                {
                    group = -(coalitionGroup.Count + 1);
                    coalitionGroup[coalition.Id] = group;
                    fixedColors[group] = coalition.Color;
                }

                groupBySystem[systemId] = group;
            }
            else
            {
                groupBySystem[systemId] = allianceId;
            }
        }

        var loose = TerritoryColorAssigner.Assign(groupBySystem, edges, fixedColors);
        return new SovColors(byAlliance, loose.Where(x => x.Key > 0).ToDictionary(x => x.Key, x => x.Value));
    }

    private IReadOnlyList<int> PlanetTypeIdsFor(int solarSystemId) =>
        _planetTypeIdsBySolarSystemId.Value.TryGetValue(solarSystemId, out var planetTypeIds)
            ? planetTypeIds
            : [];

    public async Task<IReadOnlyList<RegionOption>> GetRegionsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT regionID, regionName
            FROM mapRegions
            WHERE regionID IN (
                SELECT fromRegionID FROM mapRegionJumps
                UNION
                SELECT toRegionID FROM mapRegionJumps
            ) OR regionID IN ({AdditionalRegionIds})
            ORDER BY regionName;
            """;

        var result = new List<RegionOption>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new RegionOption
            {
                RegionId = reader.GetInt32(0),
                RegionName = reader.GetString(1),
                Kind = RegionOptionKind.Regular
            });
        }

        var layoutRegions = await _mapLayoutDataService.GetLayoutRegionsAsync(cancellationToken);
        foreach (var layoutRegion in layoutRegions.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (layoutRegion.IsGameRegion && layoutRegion.SourceRegionId is int sourceRegionId &&
                result.Any(x => x.RegionId == sourceRegionId))
            {
                continue;
            }

            if (layoutRegion.Id >= LayoutRegionSyntheticBase)
            {
                continue;
            }

            result.Add(new RegionOption
            {
                RegionId = -LayoutRegionSyntheticBase + (int)layoutRegion.Id,
                RegionName = layoutRegion.Name,
                Kind = layoutRegion.IsReadOnly ? RegionOptionKind.Combined : RegionOptionKind.Custom
            });
        }

        return result.OrderBy(x => x.RegionName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<MapGraph> GetUniverseGraphAsync(MapCoordinateMode coordinateMode, CancellationToken cancellationToken = default, bool includeUuaF4 = false)
    {
        // The universe layout (SDE query + normalisation + de-overlap) never changes at runtime, so it is
        // built once per mode and only the live overlay fields are re-applied on each refresh.
        var key = (coordinateMode, includeUuaF4);
        Task<MapGraph> baseTask;
        lock (_universeBaseGraphGate)
        {
            if (!_universeBaseGraphs.TryGetValue(key, out baseTask!) || baseTask.IsFaulted || baseTask.IsCanceled)
            {
                baseTask = BuildUniverseBaseGraphAsync(coordinateMode, includeUuaF4);
                _universeBaseGraphs[key] = baseTask;
            }
        }

        var baseGraph = await baseTask.WaitAsync(cancellationToken);
        return ApplyDynamicOverlays(baseGraph);
    }

    private readonly object _universeBaseGraphGate = new();
    private readonly Dictionary<(MapCoordinateMode, bool), Task<MapGraph>> _universeBaseGraphs = new();

    private async Task<MapGraph> BuildUniverseBaseGraphAsync(MapCoordinateMode coordinateMode, bool includeUuaF4)
    {
        var graph = await BuildUniverseGraphFromSdeAsync(coordinateMode, CancellationToken.None, includeUuaF4);
        return new MapGraph { Nodes = graph.Nodes, Links = graph.Links, LayoutKey = new object() };
    }

    /// <summary>Copies the graph with every system node's live overlay fields refreshed from the state services.</summary>
    internal MapGraph ApplyDynamicOverlays(MapGraph baseGraph)
    {
        var sovereignty = _sovCampaignStateService.Current;
        var standings = _standings?.Current;
        var sovColors = GetSovColors(sovereignty, standings, baseGraph.Links);
        var storms = _stormStateService.Current.EffectsBySystemId;
        var wormholeConnections = _hubWormholeStateService.Current.ConnectionsBySystemId;
        var sovUpgrades = _sovUpgradeStateService.CurrentBySystemId;
        var incursions = _incursionStateService.Current.ActiveSystemIds;
        var beacons = _pharoluxCynoBeaconStateService.CurrentSystemIds;
        var activity = _systemActivityStateService.Current;

        var nodes = new List<MapNode>(baseGraph.Nodes.Count);
        foreach (var n in baseGraph.Nodes)
        {
            if (n.Id <= 0 || n.Id > int.MaxValue)
            {
                nodes.Add(n);
                continue;
            }

            var id = (int)n.Id;
            activity.KillsBySystemId.TryGetValue(id, out var kills);
            nodes.Add(new MapNode
            {
                Id = n.Id,
                Name = n.Name,
                X = n.X,
                Y = n.Y,
                PositionX = n.PositionX,
                PositionY = n.PositionY,
                PositionZ = n.PositionZ,
                Security = n.Security,
                SunTypeId = n.SunTypeId,
                StarTypeName = n.StarTypeName,
                SpectralClass = n.SpectralClass,
                HasJoveObservatory = n.HasJoveObservatory,
                HasNpcStation = n.HasNpcStation,
                IceFieldCount = n.IceFieldCount,
                PlanetTypeIds = n.PlanetTypeIds,
                RegionId = n.RegionId,
                RegionName = n.RegionName,
                ConstellationId = n.ConstellationId,
                ConstellationName = n.ConstellationName,
                StormEffects = storms.TryGetValue(id, out var effects) ? effects : [],
                HubWormholeConnections = wormholeConnections.TryGetValue(id, out var wormholes) ? wormholes : [],
                SovUpgrades = sovUpgrades.TryGetValue(id, out var upgrades) ? DecorateMiningSites(id, upgrades) : [],
                HasActiveIncursion = incursions.Contains(id),
                HasActiveSovCampaign = sovereignty.ActiveSystemIds.Contains(id),
                SovCampaignScoreBias = sovereignty.ScoreBiasBySystemId.GetValueOrDefault(id),
                SovCampaignDefenderAllianceId = sovereignty.DefenderAllianceIdBySystemId.TryGetValue(id, out var defender) ? defender : null,
                SovCampaignStartTimeUtc = sovereignty.StartTimeBySystemId.TryGetValue(id, out var sovStart) ? sovStart : null,
                SovHolder = SovHolderFor(sovereignty, id, standings, sovColors),
                HasPharoluxCynoBeacon = beacons.Contains(id),
                SystemJumps = activity.JumpsBySystemId.TryGetValue(id, out var jumps) ? jumps.ShipJumps : 0,
                ShipKills = kills?.ShipKills ?? 0,
                PodKills = kills?.PodKills ?? 0,
                NpcKills = kills?.NpcKills ?? 0
            });
        }

        return new MapGraph { Nodes = nodes, Links = baseGraph.Links, LayoutKey = baseGraph.LayoutKey };
    }

    private async Task<MapGraph> BuildUniverseGraphFromSdeAsync(MapCoordinateMode coordinateMode, CancellationToken cancellationToken, bool includeUuaF4)
    {
        var systems = await QuerySystemsAsync(null, coordinateMode, cancellationToken);
        if (!includeUuaF4)
        {
            systems.RemoveAll(system => system.RegionId == RegionIds.UuaF4);
        }
        var links = await QuerySystemLinksAsync(null, cancellationToken);
        return BuildNormalizedGraph(systems, links, preserveAspect: true,
            applyFlattenedUniverseDeoverlap: coordinateMode == MapCoordinateMode.ThreeDProjectedXZ);
    }

    public Task<MapGraph> GetSystemJumpGraphAsync(CancellationToken cancellationToken = default)
    {
        lock (_systemJumpGraphGate)
        {
            _systemJumpGraphTask ??= LoadSystemJumpGraphAsync();
            return _systemJumpGraphTask;
        }
    }

    private async Task<MapGraph> LoadSystemJumpGraphAsync()
    {
        var links = await QuerySystemLinksAsync(null, CancellationToken.None);
        var nodeIds = new HashSet<long>();
        foreach (var link in links)
        {
            nodeIds.Add(link.FromId);
            nodeIds.Add(link.ToId);
        }

        var nodes = nodeIds
            .OrderBy(id => id)
            .Select(id => new MapNode
            {
                Id = id,
                Name = string.Empty,
                X = 0,
                Y = 0,
                PlanetTypeIds = PlanetTypeIdsFor((int)id)
            })
            .ToList();
        return new MapGraph { Nodes = nodes, Links = links };
    }

    public async Task<MapGraph> GetUniverseRegionsGraphAsync(MapCoordinateMode coordinateMode, CancellationToken cancellationToken = default)
    {
        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var xColumn = coordinateMode == MapCoordinateMode.SdePlanarXY ? "s.x2D" : "s.x";
        var yColumn = coordinateMode == MapCoordinateMode.SdePlanarXY ? "s.y2D" : "s.z";
        var nodeCommand = connection.CreateCommand();
        nodeCommand.CommandText = $"""
            SELECT
                r.regionID,
                r.regionName,
                AVG({xColumn}) AS avgX,
                AVG({yColumn}) AS avgY
            FROM mapRegions r
            INNER JOIN mapSolarSystems s ON s.regionID = r.regionID
            WHERE {xColumn} IS NOT NULL AND {yColumn} IS NOT NULL
              AND r.regionID <> {RegionIds.UuaF4}
              AND (r.regionID IN (
                    SELECT fromRegionID FROM mapRegionJumps
                    UNION
                    SELECT toRegionID FROM mapRegionJumps
              ) OR r.regionID IN ({AdditionalRegionIds}))
            GROUP BY r.regionID, r.regionName;
            """;

        var nodes = new List<MapNode>();
        await using (var reader = await nodeCommand.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                nodes.Add(new MapNode
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    X = reader.GetDouble(2),
                    Y = reader.GetDouble(3),
                    RegionId = reader.GetInt32(0),
                    RegionName = reader.GetString(1)
                });
            }
        }

        var linkCommand = connection.CreateCommand();
        linkCommand.CommandText = """
            SELECT fromRegionID, toRegionID
            FROM mapRegionJumps;
            """;

        var links = new List<MapLink>();
        await using (var reader = await linkCommand.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                links.Add(new MapLink
                {
                    FromId = reader.GetInt32(0),
                    ToId = reader.GetInt32(1)
                });
            }
        }

        return BuildNormalizedGraph(nodes, links);
    }

    public async Task<MapGraph> GetRegionGraphAsync(int regionId, MapCoordinateMode coordinateMode, CancellationToken cancellationToken = default)
    {
        if (TryGetLayoutRegionId(regionId, out var layoutRegionId))
        {
            var layoutGraph = await _mapLayoutDataService.TryGetLayoutRegionGraphAsync(layoutRegionId, cancellationToken);
            if (layoutGraph is not null)
            {
                var layoutRegions = await _mapLayoutDataService.GetLayoutRegionsAsync(cancellationToken);
                var isReadOnlyCombined = layoutRegions.FirstOrDefault(r => r.Id == layoutRegionId)?.IsReadOnly == true;
                var orientationAligned = isReadOnlyCombined ? FlipGraphYAxis(layoutGraph) : layoutGraph;
                return await EnrichLayoutGraphFromSdeAsync(orientationAligned, cancellationToken);
            }
        }

        if (coordinateMode == MapCoordinateMode.SdePlanarXY)
        {
            var customLayoutGraph = await _mapLayoutDataService.TryGetRegionLayoutGraphAsync(regionId, cancellationToken);
            if (customLayoutGraph is not null)
            {
                var orientationAligned = FlipGraphYAxis(customLayoutGraph);
                return await EnrichLayoutGraphFromSdeAsync(orientationAligned, cancellationToken);
            }
        }

        var systems = await QuerySystemsAsync(regionId, coordinateMode, cancellationToken);
        var links = await QuerySystemLinksAsync(regionId, cancellationToken);
        return BuildNormalizedGraph(systems, links, applyLightDeoverlap: coordinateMode == MapCoordinateMode.ThreeDProjectedXZ);
    }

    private async Task<MapGraph> EnrichLayoutGraphFromSdeAsync(MapGraph layoutGraph, CancellationToken cancellationToken)
    {
        var systemIds = layoutGraph.Nodes
            .Where(n => n.Id > 0)
            .Select(n => (int)n.Id)
            .Distinct()
            .ToList();
        if (systemIds.Count == 0)
        {
            return layoutGraph;
        }

        var sdeBySystemId = await LoadSdeNodeMetadataBySystemIdAsync(systemIds, cancellationToken);
        var sovereignty = _sovCampaignStateService.Current;
        var standings = _standings?.Current;
        var sovColors = await GetSovColorsAsync(sovereignty, standings);
        var nodes = layoutGraph.Nodes.Select(n =>
        {
            if (n.Id <= 0 || !sdeBySystemId.TryGetValue((int)n.Id, out var m))
            {
                return n;
            }

            var staticData = StaticSolarSystemDataById.Value.TryGetValue((int)n.Id, out var loadedStaticData)
                ? loadedStaticData
                : null;

            return new MapNode
            {
                Id = n.Id,
                Name = n.Name,
                X = n.X,
                Y = n.Y,
                PositionX = m.PositionX,
                PositionY = m.PositionY,
                PositionZ = m.PositionZ,
                Security = m.Security,
                SunTypeId = m.SunTypeId,
                StarTypeName = m.StarTypeName,
                SpectralClass = m.SpectralClass,
                HasJoveObservatory = staticData?.HasJoveObservatory ?? false,
                HasNpcStation = m.HasNpcStation,
                IceFieldCount = staticData?.IceFieldCount ?? 0,
                PlanetTypeIds = PlanetTypeIdsFor((int)n.Id),
                RegionId = m.RegionId,
                RegionName = m.RegionName,
                ConstellationId = m.ConstellationId,
                ConstellationName = m.ConstellationName,
                StormEffects = _stormStateService.Current.EffectsBySystemId.TryGetValue((int)n.Id, out var effects)
                    ? effects
                    : [],
                HubWormholeConnections = _hubWormholeStateService.Current.ConnectionsBySystemId.TryGetValue((int)n.Id, out var wormholes)
                    ? wormholes
                    : [],
                SovUpgrades = _sovUpgradeStateService.CurrentBySystemId.TryGetValue((int)n.Id, out var upgrades)
                    ? DecorateMiningSites((int)n.Id, upgrades)
                    : [],
                HasActiveIncursion = _incursionStateService.Current.ActiveSystemIds.Contains((int)n.Id),
                HasActiveSovCampaign = sovereignty.ActiveSystemIds.Contains((int)n.Id),
                SovCampaignScoreBias = sovereignty.ScoreBiasBySystemId.GetValueOrDefault((int)n.Id),
                SovCampaignDefenderAllianceId = sovereignty.DefenderAllianceIdBySystemId.TryGetValue((int)n.Id, out var layoutDefender) ? layoutDefender : null,
                SovCampaignStartTimeUtc = sovereignty.StartTimeBySystemId.TryGetValue((int)n.Id, out var layoutSovStart) ? layoutSovStart : null,
                SovHolder = SovHolderFor(sovereignty, (int)n.Id, standings, sovColors),
                HasPharoluxCynoBeacon = _pharoluxCynoBeaconStateService.CurrentSystemIds.Contains((int)n.Id),
                SystemJumps = _systemActivityStateService.Current.JumpsBySystemId.TryGetValue((int)n.Id, out var layoutJumps) ? layoutJumps.ShipJumps : 0,
                ShipKills = _systemActivityStateService.Current.KillsBySystemId.TryGetValue((int)n.Id, out var layoutKills) ? layoutKills.ShipKills : 0,
                PodKills = _systemActivityStateService.Current.KillsBySystemId.TryGetValue((int)n.Id, out var layoutPodKills) ? layoutPodKills.PodKills : 0,
                NpcKills = _systemActivityStateService.Current.KillsBySystemId.TryGetValue((int)n.Id, out var layoutNpcKills) ? layoutNpcKills.NpcKills : 0
            };
        }).ToList();

        return new MapGraph { Nodes = nodes, Links = layoutGraph.Links };
    }

    private async Task<Dictionary<int, (double? PositionX, double? PositionY, double? PositionZ, double? Security, int? SunTypeId, string? StarTypeName, string? SpectralClass, int? RegionId, string? RegionName, int? ConstellationId, string? ConstellationName, bool HasNpcStation)>> LoadSdeNodeMetadataBySystemIdAsync(
        IReadOnlyList<int> systemIds,
        CancellationToken cancellationToken)
    {
        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var result = new Dictionary<int, (double? PositionX, double? PositionY, double? PositionZ, double? Security, int? SunTypeId, string? StarTypeName, string? SpectralClass, int? RegionId, string? RegionName, int? ConstellationId, string? ConstellationName, bool HasNpcStation)>(systemIds.Count);
        const int chunkSize = 500;
        for (var i = 0; i < systemIds.Count; i += chunkSize)
        {
            var chunk = systemIds.Skip(i).Take(chunkSize).ToList();
            if (chunk.Count == 0)
            {
                continue;
            }

            var parameters = new List<string>(chunk.Count);
            var command = connection.CreateCommand();
            for (var p = 0; p < chunk.Count; p++)
            {
                var param = $"$id{p}";
                parameters.Add(param);
                command.Parameters.AddWithValue(param, chunk[p]);
            }

            command.CommandText = $"""
                SELECT s.solarSystemID, s.x, s.y, s.z, s.security, star.typeID, st.typeName, cs.spectralClass, s.regionID, r.regionName, s.constellationID, c.constellationName, s.hasNpcStation
                FROM mapSolarSystems s
                LEFT JOIN mapDenormalize star ON star.solarSystemID = s.solarSystemID AND star.groupID = 6
                LEFT JOIN mapCelestialStatistics cs ON cs.celestialID = star.itemID
                LEFT JOIN invTypes st ON st.typeID = star.typeID
                LEFT JOIN mapRegions r ON r.regionID = s.regionID
                LEFT JOIN mapConstellations c ON c.constellationID = s.constellationID
                WHERE s.solarSystemID IN ({string.Join(", ", parameters)});
                """;

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var systemId = reader.GetInt32(0);
                result[systemId] = (
                    reader.IsDBNull(1) ? null : reader.GetDouble(1),
                    reader.IsDBNull(2) ? null : reader.GetDouble(2),
                    reader.IsDBNull(3) ? null : reader.GetDouble(3),
                    reader.IsDBNull(4) ? null : reader.GetDouble(4),
                    reader.IsDBNull(5) ? null : reader.GetInt32(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetInt32(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetInt32(10),
                    reader.IsDBNull(11) ? null : reader.GetString(11),
                    !reader.IsDBNull(12) && reader.GetInt64(12) != 0);
            }
        }

        return result;
    }

    private static MapGraph FlipGraphYAxis(MapGraph graph)
    {
        if (graph.Nodes.Count == 0)
        {
            return graph;
        }

        var nodes = graph.Nodes
            .Select(n => new MapNode
            {
                Id = n.Id,
                Name = n.Name,
                X = n.X,
                Y = 1.0 - n.Y,
                PositionX = n.PositionX,
                PositionY = n.PositionY,
                PositionZ = n.PositionZ,
                Security = n.Security,
                SunTypeId = n.SunTypeId,
                StarTypeName = n.StarTypeName,
                SpectralClass = n.SpectralClass,
                HasJoveObservatory = n.HasJoveObservatory,
                HasNpcStation = n.HasNpcStation,
                IceFieldCount = n.IceFieldCount,
                PlanetTypeIds = n.PlanetTypeIds,
                RegionId = n.RegionId,
                RegionName = n.RegionName,
                ConstellationId = n.ConstellationId,
                ConstellationName = n.ConstellationName,
                StormEffects = n.StormEffects,
                HubWormholeConnections = n.HubWormholeConnections,
                SovUpgrades = n.SovUpgrades,
                HasActiveIncursion = n.HasActiveIncursion,
                HasActiveSovCampaign = n.HasActiveSovCampaign,
                SovCampaignScoreBias = n.SovCampaignScoreBias,
                SovCampaignDefenderAllianceId = n.SovCampaignDefenderAllianceId,
                SovCampaignStartTimeUtc = n.SovCampaignStartTimeUtc,
                SovHolder = n.SovHolder,
                HasPharoluxCynoBeacon = n.HasPharoluxCynoBeacon,
                SystemJumps = n.SystemJumps,
                ShipKills = n.ShipKills,
                PodKills = n.PodKills,
                NpcKills = n.NpcKills
            })
            .ToList();

        return new MapGraph
        {
            Nodes = nodes,
            Links = graph.Links
        };
    }

    private static bool TryGetLayoutRegionId(int regionId, out long layoutRegionId)
    {
        layoutRegionId = 0;
        if (regionId <= -LayoutRegionSyntheticBase)
        {
            return false;
        }

        if (regionId >= 0)
        {
            return false;
        }

        layoutRegionId = regionId + LayoutRegionSyntheticBase;
        return layoutRegionId > 0;
    }

    public async Task<IReadOnlyList<MapSearchCandidate>> SearchAsync(string term, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return [];
        }

        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var like = $"%{term.Trim()}%";
        var results = new List<MapSearchCandidate>();

        async Task RunAsync(string sql, MapSearchKind kind)
        {
            var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$term", like);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                results.Add(new MapSearchCandidate
                {
                    Kind = kind,
                    Name = reader.GetString(1),
                    RegionId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    RegionName = reader.IsDBNull(3) ? null : reader.GetString(3),
                    ConstellationId = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    SolarSystemId = reader.IsDBNull(5) ? null : reader.GetInt32(5)
                });
            }
        }

        await RunAsync($"""
            SELECT r.regionID AS id, r.regionName, r.regionID, r.regionName, NULL AS constellationID, NULL AS solarSystemID
            FROM mapRegions r
            WHERE r.regionName LIKE $term
              AND (r.regionID IN (
                    SELECT fromRegionID FROM mapRegionJumps
                    UNION
                    SELECT toRegionID FROM mapRegionJumps
              ) OR r.regionID IN ({AdditionalRegionIds}))
            ORDER BY r.regionName
            LIMIT 20;
            """, MapSearchKind.Region);

        await RunAsync("""
            SELECT c.constellationID AS id, c.constellationName, c.regionID, r.regionName, c.constellationID, NULL AS solarSystemID
            FROM mapConstellations c
            LEFT JOIN mapRegions r ON r.regionID = c.regionID
            WHERE c.constellationName LIKE $term
            ORDER BY c.constellationName
            LIMIT 30;
            """, MapSearchKind.Constellation);

        await RunAsync("""
            SELECT s.solarSystemID AS id, s.solarSystemName, s.regionID, r.regionName, s.constellationID, s.solarSystemID
            FROM mapSolarSystems s
            LEFT JOIN mapRegions r ON r.regionID = s.regionID
            WHERE s.solarSystemName LIKE $term
            ORDER BY s.solarSystemName
            LIMIT 60;
            """, MapSearchKind.SolarSystem);

        return results;
    }

    public async Task<IReadOnlyDictionary<long, int>> GetSystemNeighborCountsAsync(IReadOnlyCollection<long> systemIds, CancellationToken cancellationToken = default)
    {
        var result = systemIds.ToDictionary(id => id, _ => 0);
        var filtered = systemIds.Where(id => id > 0).Distinct().ToList();
        if (filtered.Count == 0)
        {
            return result;
        }

        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        const int chunkSize = 500;
        for (var offset = 0; offset < filtered.Count; offset += chunkSize)
        {
            var chunk = filtered.Skip(offset).Take(chunkSize).ToList();
            var command = connection.CreateCommand();
            var names = new List<string>(chunk.Count);
            for (var i = 0; i < chunk.Count; i++)
            {
                var name = $"$id{i}";
                names.Add(name);
                command.Parameters.AddWithValue(name, chunk[i]);
            }

            command.CommandText = $"""
                SELECT solarSystemId, COUNT(DISTINCT neighborSystemId) AS cnt
                FROM (
                    SELECT fromSolarSystemID AS solarSystemId, toSolarSystemID AS neighborSystemId
                    FROM mapSolarSystemJumps
                    WHERE fromSolarSystemID IN ({string.Join(", ", names)})
                    UNION ALL
                    SELECT toSolarSystemID AS solarSystemId, fromSolarSystemID AS neighborSystemId
                    FROM mapSolarSystemJumps
                    WHERE toSolarSystemID IN ({string.Join(", ", names)})
                )
                GROUP BY solarSystemId;
                """;

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var id = reader.GetInt64(0);
                var count = reader.GetInt32(1);
                result[id] = count;
            }
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<long, MapSystemMetadata>> GetSystemMetadataByIdsAsync(IReadOnlyCollection<long> systemIds, CancellationToken cancellationToken = default)
    {
        var filtered = systemIds.Where(id => id > 0).Distinct().ToList();
        if (filtered.Count == 0)
        {
            return new Dictionary<long, MapSystemMetadata>();
        }

        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var result = new Dictionary<long, MapSystemMetadata>(filtered.Count);
        const int chunkSize = 500;
        for (var offset = 0; offset < filtered.Count; offset += chunkSize)
        {
            var chunk = filtered.Skip(offset).Take(chunkSize).ToList();
            var command = connection.CreateCommand();
            var names = new List<string>(chunk.Count);
            for (var i = 0; i < chunk.Count; i++)
            {
                var name = $"$id{i}";
                names.Add(name);
                command.Parameters.AddWithValue(name, chunk[i]);
            }

            command.CommandText = $"""
                SELECT s.solarSystemID, s.solarSystemName, s.constellationID, c.constellationName, s.regionID, r.regionName
                FROM mapSolarSystems s
                LEFT JOIN mapConstellations c ON c.constellationID = s.constellationID
                LEFT JOIN mapRegions r ON r.regionID = s.regionID
                WHERE s.solarSystemID IN ({string.Join(", ", names)});
                """;

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var id = reader.GetInt64(0);
                result[id] = new MapSystemMetadata
                {
                    SolarSystemId = id,
                    SolarSystemName = reader.GetString(1),
                    ConstellationId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    ConstellationName = reader.IsDBNull(3) ? null : reader.GetString(3),
                    RegionId = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    RegionName = reader.IsDBNull(5) ? null : reader.GetString(5)
                };
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<MapSystemPosition>> GetSystemsWithSdeCoordinatesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.solarSystemID, s.solarSystemName, c.constellationName, r.regionName, s.x, s.y, s.z
            FROM mapSolarSystems s
            LEFT JOIN mapConstellations c ON c.constellationID = s.constellationID
            LEFT JOIN mapRegions r ON r.regionID = s.regionID
            WHERE s.x IS NOT NULL AND s.y IS NOT NULL AND s.z IS NOT NULL;
            """;

        var result = new List<MapSystemPosition>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new MapSystemPosition
            {
                SolarSystemId = reader.GetInt64(0),
                SolarSystemName = reader.GetString(1),
                ConstellationName = reader.IsDBNull(2) ? null : reader.GetString(2),
                RegionName = reader.IsDBNull(3) ? null : reader.GetString(3),
                PositionX = reader.GetDouble(4),
                PositionY = reader.GetDouble(5),
                PositionZ = reader.GetDouble(6)
            });
        }

        return result;
    }

    private async Task<List<MapNode>> QuerySystemsAsync(int? regionId, MapCoordinateMode coordinateMode, CancellationToken cancellationToken)
    {
        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var xColumn = coordinateMode == MapCoordinateMode.SdePlanarXY ? "s.x2D" : "s.x";
        var yColumn = coordinateMode == MapCoordinateMode.SdePlanarXY ? "s.y2D" : "s.z";
        var command = connection.CreateCommand();
        command.CommandText = regionId is null
            ? $"""
              SELECT s.solarSystemID, s.solarSystemName, {xColumn}, {yColumn}, s.security, star.typeID, st.typeName, cs.spectralClass, s.regionID, r.regionName
                     , s.constellationID
                     , c.constellationName
                     , s.x, s.y, s.z
                     , s.hasNpcStation
              FROM mapSolarSystems s
              LEFT JOIN mapDenormalize star ON star.solarSystemID = s.solarSystemID AND star.groupID = 6
              LEFT JOIN mapCelestialStatistics cs ON cs.celestialID = star.itemID
              LEFT JOIN invTypes st ON st.typeID = star.typeID
              LEFT JOIN mapRegions r ON r.regionID = s.regionID
              LEFT JOIN mapConstellations c ON c.constellationID = s.constellationID;
              """
            : $"""
              SELECT s.solarSystemID, s.solarSystemName, {xColumn}, {yColumn}, s.security, star.typeID, st.typeName, cs.spectralClass, s.regionID, r.regionName
                     , s.constellationID
                     , c.constellationName
                     , s.x, s.y, s.z
                     , s.hasNpcStation
              FROM mapSolarSystems s
              LEFT JOIN mapDenormalize star ON star.solarSystemID = s.solarSystemID AND star.groupID = 6
              LEFT JOIN mapCelestialStatistics cs ON cs.celestialID = star.itemID
              LEFT JOIN invTypes st ON st.typeID = star.typeID
              LEFT JOIN mapRegions r ON r.regionID = s.regionID
              LEFT JOIN mapConstellations c ON c.constellationID = s.constellationID
              WHERE s.regionID = $regionId;
              """;

        if (regionId is not null)
        {
            command.Parameters.AddWithValue("$regionId", regionId.Value);
        }

        var nodes = new List<MapNode>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var connectedSystemIds = regionId is null
            ? await LoadConnectedSystemIdsAsync(cancellationToken)
            : null;
        var sovereignty = _sovCampaignStateService.Current;
        var standings = _standings?.Current;
        var sovColors = await GetSovColorsAsync(sovereignty, standings);

        while (await reader.ReadAsync(cancellationToken))
        {
            if (reader.IsDBNull(2) || reader.IsDBNull(3))
            {
                continue;
            }

            if (connectedSystemIds is not null && !connectedSystemIds.Contains(reader.GetInt32(0)))
            {
                continue;
            }

            var solarSystemId = reader.GetInt32(0);
            var staticData = StaticSolarSystemDataById.Value.TryGetValue(solarSystemId, out var loadedStaticData)
                ? loadedStaticData
                : null;

            nodes.Add(new MapNode
            {
                Id = solarSystemId,
                Name = reader.GetString(1),
                X = reader.GetDouble(2),
                Y = reader.GetDouble(3),
                PositionX = reader.IsDBNull(12) ? null : reader.GetDouble(12),
                PositionY = reader.IsDBNull(13) ? null : reader.GetDouble(13),
                PositionZ = reader.IsDBNull(14) ? null : reader.GetDouble(14),
                Security = reader.IsDBNull(4) ? null : reader.GetDouble(4),
                SunTypeId = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                StarTypeName = reader.IsDBNull(6) ? null : reader.GetString(6),
                SpectralClass = reader.IsDBNull(7) ? null : reader.GetString(7),
                HasJoveObservatory = staticData?.HasJoveObservatory ?? false,
                HasNpcStation = !reader.IsDBNull(15) && reader.GetInt64(15) != 0,
                IceFieldCount = staticData?.IceFieldCount ?? 0,
                PlanetTypeIds = PlanetTypeIdsFor(solarSystemId),
                RegionId = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                RegionName = reader.IsDBNull(9) ? null : reader.GetString(9),
                ConstellationId = reader.IsDBNull(10) ? null : reader.GetInt32(10),
                ConstellationName = reader.IsDBNull(11) ? null : reader.GetString(11),
                StormEffects = _stormStateService.Current.EffectsBySystemId.TryGetValue(solarSystemId, out var effects)
                    ? effects
                    : [],
                HubWormholeConnections = _hubWormholeStateService.Current.ConnectionsBySystemId.TryGetValue(solarSystemId, out var wormholes)
                    ? wormholes
                    : [],
                SovUpgrades = _sovUpgradeStateService.CurrentBySystemId.TryGetValue(solarSystemId, out var upgrades)
                    ? DecorateMiningSites(solarSystemId, upgrades)
                    : [],
                HasActiveIncursion = _incursionStateService.Current.ActiveSystemIds.Contains(solarSystemId),
                HasActiveSovCampaign = sovereignty.ActiveSystemIds.Contains(solarSystemId),
                SovCampaignScoreBias = sovereignty.ScoreBiasBySystemId.GetValueOrDefault(solarSystemId),
                SovCampaignDefenderAllianceId = sovereignty.DefenderAllianceIdBySystemId.TryGetValue(solarSystemId, out var sovDefender) ? sovDefender : null,
                SovCampaignStartTimeUtc = sovereignty.StartTimeBySystemId.TryGetValue(solarSystemId, out var sovStart) ? sovStart : null,
                SovHolder = SovHolderFor(sovereignty, solarSystemId, standings, sovColors),
                HasPharoluxCynoBeacon = _pharoluxCynoBeaconStateService.CurrentSystemIds.Contains(solarSystemId),
                SystemJumps = _systemActivityStateService.Current.JumpsBySystemId.TryGetValue(solarSystemId, out var jumps) ? jumps.ShipJumps : 0,
                ShipKills = _systemActivityStateService.Current.KillsBySystemId.TryGetValue(solarSystemId, out var kills) ? kills.ShipKills : 0,
                PodKills = _systemActivityStateService.Current.KillsBySystemId.TryGetValue(solarSystemId, out var podKills) ? podKills.PodKills : 0,
                NpcKills = _systemActivityStateService.Current.KillsBySystemId.TryGetValue(solarSystemId, out var npcKills) ? npcKills.NpcKills : 0
            });
        }

        return nodes;
    }

    private async Task<HashSet<int>> LoadConnectedSystemIdsAsync(CancellationToken cancellationToken)
    {
        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT fromSolarSystemID AS solarSystemID FROM mapSolarSystemJumps
            UNION
            SELECT toSolarSystemID AS solarSystemID FROM mapSolarSystemJumps;
            """;

        var ids = new HashSet<int>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(reader.GetInt32(0));
        }

        return ids;
    }

    private async Task<List<MapLink>> QuerySystemLinksAsync(int? regionId, CancellationToken cancellationToken)
    {
        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = connection.CreateCommand();
        command.CommandText = regionId is null
            ? """
              SELECT fromSolarSystemID, toSolarSystemID
              FROM mapSolarSystemJumps;
              """
            : """
              SELECT j.fromSolarSystemID, j.toSolarSystemID
              FROM mapSolarSystemJumps j
              INNER JOIN mapSolarSystems s1 ON s1.solarSystemID = j.fromSolarSystemID
              INNER JOIN mapSolarSystems s2 ON s2.solarSystemID = j.toSolarSystemID
              WHERE s1.regionID = $regionId AND s2.regionID = $regionId;
              """;

        if (regionId is not null)
        {
            command.Parameters.AddWithValue("$regionId", regionId.Value);
        }

        var links = new List<MapLink>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            links.Add(new MapLink
            {
                FromId = reader.GetInt32(0),
                ToId = reader.GetInt32(1)
            });
        }

        return links;
    }

    internal static MapGraph BuildNormalizedGraph(
        IReadOnlyList<MapNode> rawNodes,
        IReadOnlyList<MapLink> rawLinks,
        bool applyLightDeoverlap = false,
        bool preserveAspect = false,
        bool applyFlattenedUniverseDeoverlap = false)
    {
        if (rawNodes.Count == 0)
        {
            return new MapGraph { Nodes = [], Links = [] };
        }

        var minX = rawNodes.Min(n => n.X);
        var maxX = rawNodes.Max(n => n.X);
        var minY = rawNodes.Min(n => n.Y);
        var maxY = rawNodes.Max(n => n.Y);

        var width = Math.Max(1e-9, maxX - minX);
        var height = Math.Max(1e-9, maxY - minY);
        var scaleX = preserveAspect ? Math.Max(width, height) : width;
        var scaleY = preserveAspect ? Math.Max(width, height) : height;
        var insetX = preserveAspect ? (scaleX - width) * 0.5 : 0.0;
        var insetY = preserveAspect ? (scaleY - height) * 0.5 : 0.0;

        var normalizedX = new double[rawNodes.Count];
        var normalizedY = new double[rawNodes.Count];
        for (var i = 0; i < rawNodes.Count; i++)
        {
            normalizedX[i] = (rawNodes[i].X - minX + insetX) / scaleX;
            normalizedY[i] = 1.0 - ((rawNodes[i].Y - minY + insetY) / scaleY);
        }

        if (applyLightDeoverlap)
        {
            ApplyLightDeoverlap(rawNodes, normalizedX, normalizedY);
        }

        if (applyFlattenedUniverseDeoverlap)
        {
            ApplyFlattenedUniverseDeoverlap(rawNodes, normalizedX, normalizedY);
        }

        var nodes = new List<MapNode>(rawNodes.Count);
        for (var i = 0; i < rawNodes.Count; i++)
        {
            var n = rawNodes[i];
            nodes.Add(new MapNode
            {
                Id = n.Id,
                Name = n.Name,
                X = normalizedX[i],
                Y = normalizedY[i],
                PositionX = n.PositionX,
                PositionY = n.PositionY,
                PositionZ = n.PositionZ,
                Security = n.Security,
                SunTypeId = n.SunTypeId,
                StarTypeName = n.StarTypeName,
                SpectralClass = n.SpectralClass,
                HasJoveObservatory = n.HasJoveObservatory,
                HasNpcStation = n.HasNpcStation,
                IceFieldCount = n.IceFieldCount,
                PlanetTypeIds = n.PlanetTypeIds,
                RegionId = n.RegionId,
                RegionName = n.RegionName,
                ConstellationId = n.ConstellationId,
                ConstellationName = n.ConstellationName,
                StormEffects = n.StormEffects,
                HubWormholeConnections = n.HubWormholeConnections,
                SovUpgrades = n.SovUpgrades,
                HasActiveIncursion = n.HasActiveIncursion,
                HasActiveSovCampaign = n.HasActiveSovCampaign,
                SovCampaignScoreBias = n.SovCampaignScoreBias,
                SovCampaignDefenderAllianceId = n.SovCampaignDefenderAllianceId,
                SovCampaignStartTimeUtc = n.SovCampaignStartTimeUtc,
                SovHolder = n.SovHolder,
                HasPharoluxCynoBeacon = n.HasPharoluxCynoBeacon,
                SystemJumps = n.SystemJumps,
                ShipKills = n.ShipKills,
                PodKills = n.PodKills,
                NpcKills = n.NpcKills
            });
        }

        var idSet = nodes.Select(n => n.Id).ToHashSet();
        var links = rawLinks
            .Where(l => idSet.Contains(l.FromId) && idSet.Contains(l.ToId))
            .ToList();

        return new MapGraph
        {
            Nodes = nodes,
            Links = links
        };
    }

    private static void ApplyFlattenedUniverseDeoverlap(IReadOnlyList<MapNode> rawNodes, double[] x, double[] y)
    {
        if (rawNodes.Count < 2)
        {
            return;
        }

        const double targetSeparation = 0.0028;
        const double maxStep = 0.0005;
        const double maxDisplacement = 0.0015;
        const double anchorStrength = 0.08;
        const int maxIterations = 24;
        var originalX = x.ToArray();
        var originalY = y.ToArray();
        var sortedIndexes = Enumerable.Range(0, rawNodes.Count)
            .OrderBy(index => rawNodes[index].Id)
            .ToArray();
        var rank = new int[rawNodes.Count];
        for (var position = 0; position < sortedIndexes.Length; position++)
        {
            rank[sortedIndexes[position]] = position;
        }

        for (var iteration = 0; iteration < maxIterations; iteration++)
        {
            var buckets = new Dictionary<(int X, int Y), List<int>>();
            foreach (var index in sortedIndexes)
            {
                var key = ((int)Math.Floor(x[index] / targetSeparation),
                    (int)Math.Floor(y[index] / targetSeparation));
                if (!buckets.TryGetValue(key, out var indices))
                {
                    indices = [];
                    buckets[key] = indices;
                }
                indices.Add(index);
            }

            var deltaX = new double[rawNodes.Count];
            var deltaY = new double[rawNodes.Count];
            var overlapCount = 0;
            foreach (var index in sortedIndexes)
            {
                var cellX = (int)Math.Floor(x[index] / targetSeparation);
                var cellY = (int)Math.Floor(y[index] / targetSeparation);
                for (var offsetX = -1; offsetX <= 1; offsetX++)
                for (var offsetY = -1; offsetY <= 1; offsetY++)
                {
                    if (!buckets.TryGetValue((cellX + offsetX, cellY + offsetY), out var neighbors))
                    {
                        continue;
                    }

                    foreach (var neighbor in neighbors)
                    {
                        if (rank[neighbor] <= rank[index])
                        {
                            continue;
                        }

                        var dx = x[neighbor] - x[index];
                        var dy = y[neighbor] - y[index];
                        var distance = Math.Sqrt((dx * dx) + (dy * dy));
                        if (distance >= targetSeparation)
                        {
                            continue;
                        }

                        overlapCount++;
                        if (distance <= 1e-12)
                        {
                            (dx, dy) = StablePairDirection(rawNodes[index].Id, rawNodes[neighbor].Id);
                            distance = 0;
                        }
                        else
                        {
                            dx /= distance;
                            dy /= distance;
                        }

                        var push = (targetSeparation - distance) * 0.5;
                        deltaX[index] -= dx * push;
                        deltaY[index] -= dy * push;
                        deltaX[neighbor] += dx * push;
                        deltaY[neighbor] += dy * push;
                    }
                }
            }

            if (overlapCount == 0)
            {
                break;
            }

            foreach (var index in sortedIndexes)
            {
                var stepLength = Math.Sqrt((deltaX[index] * deltaX[index]) + (deltaY[index] * deltaY[index]));
                var stepScale = stepLength > maxStep ? maxStep / stepLength : 1.0;
                x[index] += deltaX[index] * stepScale;
                y[index] += deltaY[index] * stepScale;

                x[index] += (originalX[index] - x[index]) * anchorStrength;
                y[index] += (originalY[index] - y[index]) * anchorStrength;

                var displacementX = x[index] - originalX[index];
                var displacementY = y[index] - originalY[index];
                var displacement = Math.Sqrt((displacementX * displacementX) + (displacementY * displacementY));
                if (displacement > maxDisplacement)
                {
                    var scale = maxDisplacement / displacement;
                    x[index] = originalX[index] + (displacementX * scale);
                    y[index] = originalY[index] + (displacementY * scale);
                }
            }
        }
    }

    private static (double X, double Y) StablePairDirection(long firstId, long secondId)
    {
        var hash = unchecked(((ulong)firstId * 11400714819323198485UL) ^
                             ((ulong)secondId * 14029467366897019727UL));
        var angle = (hash & 0xffffUL) * (2.0 * Math.PI / 65536.0);
        return (Math.Cos(angle), Math.Sin(angle));
    }

    private static void ApplyLightDeoverlap(IReadOnlyList<MapNode> rawNodes, double[] x, double[] y)
    {
        if (rawNodes.Count < 2)
        {
            return;
        }

        var originalX = x.ToArray();
        var originalY = y.ToArray();
        var nodeCount = rawNodes.Count;
        var minSeparation = nodeCount > 2500 ? 0.0046 : nodeCount > 1200 ? 0.0055 : 0.0072;
        var cellSize = minSeparation;
        var maxStepPerIteration = minSeparation * 0.34;

        for (var iteration = 0; iteration < 3; iteration++)
        {
            var deltaX = new double[nodeCount];
            var deltaY = new double[nodeCount];
            var buckets = new Dictionary<(int X, int Y), List<int>>();

            for (var i = 0; i < nodeCount; i++)
            {
                var bx = (int)Math.Floor(x[i] / cellSize);
                var by = (int)Math.Floor(y[i] / cellSize);
                var key = (bx, by);
                if (!buckets.TryGetValue(key, out var list))
                {
                    list = [];
                    buckets[key] = list;
                }

                list.Add(i);
            }

            foreach (var (key, indices) in buckets)
            {
                for (var ox = -1; ox <= 1; ox++)
                {
                    for (var oy = -1; oy <= 1; oy++)
                    {
                        var neighborKey = (key.X + ox, key.Y + oy);
                        if (!buckets.TryGetValue(neighborKey, out var neighborIndices))
                        {
                            continue;
                        }

                        foreach (var i in indices)
                        {
                            foreach (var j in neighborIndices)
                            {
                                if (j <= i)
                                {
                                    continue;
                                }

                                var dx = x[j] - x[i];
                                var dy = y[j] - y[i];
                                var distSq = (dx * dx) + (dy * dy);
                                if (distSq <= 0)
                                {
                                    var sign = (((rawNodes[i].Id ^ rawNodes[j].Id) & 1) == 0) ? 1.0 : -1.0;
                                    dx = minSeparation * 0.35 * sign;
                                    dy = minSeparation * 0.35 * -sign;
                                    distSq = (dx * dx) + (dy * dy);
                                }

                                var distance = Math.Sqrt(distSq);
                                if (distance >= minSeparation)
                                {
                                    continue;
                                }

                                var push = (minSeparation - distance) * 0.5;
                                var nx = dx / Math.Max(1e-9, distance);
                                var ny = dy / Math.Max(1e-9, distance);
                                deltaX[i] -= nx * push;
                                deltaY[i] -= ny * push;
                                deltaX[j] += nx * push;
                                deltaY[j] += ny * push;
                            }
                        }
                    }
                }
            }

            for (var i = 0; i < nodeCount; i++)
            {
                var mag = Math.Sqrt((deltaX[i] * deltaX[i]) + (deltaY[i] * deltaY[i]));
                if (mag > maxStepPerIteration)
                {
                    var scale = maxStepPerIteration / mag;
                    deltaX[i] *= scale;
                    deltaY[i] *= scale;
                }

                x[i] = Math.Clamp(x[i] + deltaX[i], 0.0, 1.0);
                y[i] = Math.Clamp(y[i] + deltaY[i], 0.0, 1.0);

                // Keep nodes close to original projected coordinates.
                x[i] = (x[i] * 0.88) + (originalX[i] * 0.12);
                y[i] = (y[i] * 0.88) + (originalY[i] * 0.12);
            }
        }
    }

    private static IReadOnlyDictionary<int, StaticSolarSystemData> LoadStaticSolarSystemDataById()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Data", "solarsystemsstaticdata.db"),
            Path.Combine(Directory.GetCurrentDirectory(), "src", "Hisa.App", "Data", "solarsystemsstaticdata.db"),
            Path.Combine(Directory.GetCurrentDirectory(), "Data", "solarsystemsstaticdata.db")
        };

        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null)
        {
            return new Dictionary<int, StaticSolarSystemData>();
        }

        var result = new Dictionary<int, StaticSolarSystemData>();
        var connectionStringBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly
        };

        using var connection = new SqliteConnection(connectionStringBuilder.ToString());
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT solarSystemID, hasJoveObservatory, iceFieldCount
            FROM SolarSystems;
            """;

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt32(0);
            var hasJoveObservatory = !reader.IsDBNull(1) && reader.GetBoolean(1);
            var iceFieldCount = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
            result[id] = new StaticSolarSystemData(hasJoveObservatory, iceFieldCount);
        }

        return result;
    }

    public async Task<IReadOnlyList<PlanetTypeInfo>> GetPlanetTypesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT d.typeID, t.typeName
            FROM mapDenormalize d
            LEFT JOIN invTypes t ON t.typeID = d.typeID
            WHERE d.groupID = 7 AND d.typeID IS NOT NULL
            ORDER BY t.typeName;
            """;

        var result = new List<PlanetTypeInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var typeId = reader.GetInt32(0);
            var name = reader.IsDBNull(1) ? $"Type {typeId}" : reader.GetString(1);
            result.Add(new PlanetTypeInfo { TypeId = typeId, Name = name });
        }

        return result;
    }

    private IReadOnlyDictionary<int, IReadOnlyList<int>> LoadPlanetTypeIdsBySolarSystemId()
    {
        using var connection = _sdeDatabase.CreateConnection();
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT solarSystemID, typeID
            FROM mapDenormalize
            WHERE groupID = 7
            ORDER BY solarSystemID, celestialIndex, itemID;
            """;

        var grouped = new Dictionary<int, List<int>>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1))
            {
                continue;
            }

            var solarSystemId = reader.GetInt32(0);
            var typeId = reader.GetInt32(1);
            if (!grouped.TryGetValue(solarSystemId, out var typeIds))
            {
                typeIds = [];
                grouped[solarSystemId] = typeIds;
            }

            typeIds.Add(typeId);
        }

        return grouped.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<int>)pair.Value.ToArray());
    }
}

public static class MapServiceCollectionExtensions
{
    public static IServiceCollection AddHisaMapServices(this IServiceCollection services)
    {
        services.AddSingleton<IMapDataService, MapDataService>();
        return services;
    }
}
