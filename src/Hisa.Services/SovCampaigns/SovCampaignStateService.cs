using System.Collections.Concurrent;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Esi.Clients;
using Microsoft.Extensions.Logging;

namespace Hisa.Services.SovCampaigns;

public sealed class SovCampaignStateService : ISovCampaignStateService
{
    private readonly IEsiPublicClient _esiPublicClient;
    private readonly ILogger<SovCampaignStateService> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly ConcurrentDictionary<long, string> _allianceNamesById = new();
    private IReadOnlyList<SovCampaignInfo> _campaigns = [];
    private IReadOnlyDictionary<int, SovSystemClaimInfo> _claimsBySystemId =
        new Dictionary<int, SovSystemClaimInfo>();

    public SovCampaignStateService(IEsiPublicClient esiPublicClient, ILogger<SovCampaignStateService> logger)
    {
        _esiPublicClient = esiPublicClient;
        _logger = logger;
    }

    public SovCampaignSnapshot Current { get; private set; } = SovCampaignSnapshot.Empty;
    public event EventHandler<SovCampaignSnapshot>? SovCampaignSnapshotUpdated;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await RefreshCampaignsAsync(cancellationToken);
        await RefreshSystemsAsync(cancellationToken);
    }

    public IReadOnlySet<int> InterestSystemIds { get; private set; } = new HashSet<int>();
    public long? FocusedCampaignId { get; private set; }
    public event EventHandler? InterestChanged;

    public bool WatchAllCampaigns { get; private set; }

    public void SetInterest(IReadOnlySet<int> systemIds, long? focusedCampaignId, bool watchAllCampaigns = false)
    {
        if (focusedCampaignId == FocusedCampaignId && watchAllCampaigns == WatchAllCampaigns &&
            InterestSystemIds.SetEquals(systemIds))
        {
            return;
        }

        InterestSystemIds = systemIds;
        FocusedCampaignId = focusedCampaignId;
        WatchAllCampaigns = watchAllCampaigns;
        InterestChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RefreshCampaignsAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            var campaigns = await _esiPublicClient.GetSovereigntyCampaignsAsync(cancellationToken);
            await EnsureAllianceNamesAsync(campaigns, cancellationToken);
            _campaigns = AttachNamesAndClaims(campaigns, _claimsBySystemId);
            PublishSnapshot("esi-sovereignty-campaigns");
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task RefreshSystemsAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            _claimsBySystemId = await _esiPublicClient.GetSovereigntySystemsAsync(cancellationToken);
            _campaigns = AttachNamesAndClaims(_campaigns, _claimsBySystemId);
            PublishSnapshot("esi-sovereignty-systems");
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    internal sealed record Fingerprint(IReadOnlyList<SovCampaignInfo> Campaigns, IReadOnlyDictionary<int, SovSystemClaimInfo> Claims);

    private byte[]? _lastPublishedFingerprint;

    private void PublishSnapshot(string source)
    {
        var activeSystemIds = _campaigns.Select(c => c.SolarSystemId).ToHashSet();
        var activeConstellationIds = _campaigns.Select(c => c.ConstellationId).ToHashSet();
        var mapCampaignsBySystemId = _campaigns
            .GroupBy(c => c.SolarSystemId)
            .ToDictionary(g => g.Key, g => g.First());

        Current = new SovCampaignSnapshot
        {
            FetchedAtUtc = DateTimeOffset.UtcNow,
            Source = source,
            Campaigns = _campaigns,
            ClaimsBySystemId = _claimsBySystemId,
            ActiveSystemIds = activeSystemIds,
            ActiveConstellationIds = activeConstellationIds,
            ScoreBiasBySystemId = mapCampaignsBySystemId.ToDictionary(p => p.Key, p => p.Value.ScoreBias),
            StartTimeBySystemId = mapCampaignsBySystemId.ToDictionary(p => p.Key, p => p.Value.StartTimeUtc),
            DefenderAllianceIdBySystemId = mapCampaignsBySystemId
                .Where(p => p.Value.DefenderId is > 0)
                .ToDictionary(p => p.Key, p => p.Value.DefenderId!.Value),
            CampaignNextFetchAtUtc = _esiPublicClient.SovereigntyCampaignsNextFetchAtUtc,
            SystemsNextFetchAtUtc = _esiPublicClient.SovereigntySystemsNextFetchAtUtc
        };

        if (!SnapshotFingerprint.Update(ref _lastPublishedFingerprint, new Fingerprint(_campaigns, _claimsBySystemId), ServicesJson.Default.SovCampaignFingerprint))
        {
            return;
        }

        SovCampaignSnapshotUpdated?.Invoke(this, Current);
        _logger.LogDebug(
            "SOV campaign snapshot updated ({Source}). Campaigns: {CampaignCount}, claims: {ClaimCount}.",
            source,
            _campaigns.Count,
            _claimsBySystemId.Count);
    }

    private async Task EnsureAllianceNamesAsync(
        IReadOnlyList<SovCampaignInfo> campaigns,
        CancellationToken cancellationToken)
    {
        var missing = new HashSet<long>();
        foreach (var campaign in campaigns)
        {
            if (campaign.DefenderId is { } defenderId && defenderId > 0 && !_allianceNamesById.ContainsKey(defenderId))
            {
                missing.Add(defenderId);
            }

            foreach (var participant in campaign.Participants)
            {
                if (participant.AllianceId > 0 && !_allianceNamesById.ContainsKey(participant.AllianceId))
                {
                    missing.Add(participant.AllianceId);
                }
            }
        }

        if (missing.Count == 0)
        {
            return;
        }

        try
        {
            var names = await _esiPublicClient.ResolveUniverseNamesAsync(missing, cancellationToken);
            foreach (var (id, name) in names)
            {
                _allianceNamesById[id] = name;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to resolve alliance names for SOV campaigns.");
        }
    }

    private IReadOnlyList<SovCampaignInfo> AttachNamesAndClaims(
        IReadOnlyList<SovCampaignInfo> campaigns,
        IReadOnlyDictionary<int, SovSystemClaimInfo> claimsBySystemId)
    {
        return campaigns.Select(campaign =>
        {
            claimsBySystemId.TryGetValue(campaign.SolarSystemId, out var claim);
            string? defenderName = null;
            if (campaign.DefenderId is { } defenderId &&
                _allianceNamesById.TryGetValue(defenderId, out var resolvedDefender))
            {
                defenderName = resolvedDefender;
            }

            var participants = campaign.Participants
                .Select(p => new SovCampaignParticipant
                {
                    AllianceId = p.AllianceId,
                    Score = p.Score,
                    AllianceName = _allianceNamesById.TryGetValue(p.AllianceId, out var name) ? name : p.AllianceName
                })
                .ToList();

            return new SovCampaignInfo
            {
                CampaignId = campaign.CampaignId,
                StructureId = campaign.StructureId,
                SolarSystemId = campaign.SolarSystemId,
                ConstellationId = campaign.ConstellationId,
                EventType = campaign.EventType,
                StartTimeUtc = campaign.StartTimeUtc,
                DefenderId = campaign.DefenderId,
                DefenderName = defenderName ?? campaign.DefenderName,
                DefenderScore = campaign.DefenderScore,
                AttackersScore = campaign.AttackersScore,
                Participants = participants,
                SystemClaim = claim
            };
        }).ToList();
    }
}
