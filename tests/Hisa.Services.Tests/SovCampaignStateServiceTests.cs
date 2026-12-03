using Hisa.Core.Models;
using Hisa.Esi.Clients;
using Hisa.Services.SovCampaigns;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hisa.Services.Tests;

public sealed class SovCampaignStateServiceTests
{
    [Fact]
    public async Task RefreshCampaigns_JoinsSystemClaimAndResolvesNames()
    {
        var esi = new FakeEsiPublicClient
        {
            Campaigns =
            [
                new SovCampaignInfo
                {
                    CampaignId = 42,
                    StructureId = 99,
                    SolarSystemId = 30000208,
                    ConstellationId = 20000020,
                    EventType = "ihub_defense",
                    StartTimeUtc = DateTimeOffset.UtcNow.AddHours(-1),
                    DefenderId = 99003581,
                    DefenderScore = 0.6,
                    AttackersScore = 0.4
                }
            ],
            Claims = new Dictionary<int, SovSystemClaimInfo>
            {
                [30000208] = new()
                {
                    SolarSystemId = 30000208,
                    AllianceId = 99003581,
                    ActivityDefenseMultiplier = 6,
                    MilitaryLevel = 5,
                    IndustrialLevel = 5,
                    StrategicLevel = 5,
                    VulnerabilityStartUtc = DateTimeOffset.Parse("2026-12-02T09:30:00Z"),
                    VulnerabilityEndUtc = DateTimeOffset.Parse("2026-12-02T12:30:00Z")
                }
            },
            Names = new Dictionary<long, string>
            {
                [99003581] = "Test Alliance"
            }
        };

        var service = new SovCampaignStateService(esi, NullLogger<SovCampaignStateService>.Instance);
        await service.RefreshSystemsAsync();
        await service.RefreshCampaignsAsync();

        var campaign = Assert.Single(service.Current.Campaigns);
        Assert.Equal("Test Alliance", campaign.DefenderName);
        Assert.NotNull(campaign.SystemClaim);
        Assert.Equal(6, campaign.SystemClaim!.ActivityDefenseMultiplier);
        Assert.Contains(30000208, service.Current.ActiveSystemIds);
        Assert.Equal(0.2, service.Current.ScoreBiasBySystemId[30000208], 9);
        Assert.Equal(campaign.StartTimeUtc, service.Current.StartTimeBySystemId[30000208]);
        Assert.Equal(99003581, service.Current.DefenderAllianceIdBySystemId[30000208]);
        Assert.Equal(1, esi.CampaignFetchCount);
        Assert.Equal(1, esi.SystemsFetchCount);
        Assert.Equal(1, esi.NamesFetchCount);
    }

    [Fact]
    public async Task RefreshCampaigns_DoesNotReResolveKnownNames()
    {
        var esi = new FakeEsiPublicClient
        {
            Campaigns =
            [
                new SovCampaignInfo
                {
                    CampaignId = 7,
                    StructureId = 8,
                    SolarSystemId = 30000001,
                    ConstellationId = 20000001,
                    EventType = "tcu_defense",
                    StartTimeUtc = DateTimeOffset.UtcNow,
                    DefenderId = 111,
                    DefenderScore = 0.5,
                    AttackersScore = 0.5
                }
            ],
            Names = new Dictionary<long, string> { [111] = "Known" }
        };

        var service = new SovCampaignStateService(esi, NullLogger<SovCampaignStateService>.Instance);
        await service.RefreshCampaignsAsync();
        await service.RefreshCampaignsAsync();

        Assert.Equal(1, esi.NamesFetchCount);
        Assert.Equal("Known", Assert.Single(service.Current.Campaigns).DefenderName);
    }

    private sealed class FakeEsiPublicClient : IEsiPublicClient
    {
        public IReadOnlyList<SovCampaignInfo> Campaigns { get; init; } = [];
        public IReadOnlyDictionary<int, SovSystemClaimInfo> Claims { get; init; } =
            new Dictionary<int, SovSystemClaimInfo>();
        public IReadOnlyDictionary<long, string> Names { get; init; } = new Dictionary<long, string>();
        public int CampaignFetchCount { get; private set; }
        public int SystemsFetchCount { get; private set; }
        public int NamesFetchCount { get; private set; }
        public DateTimeOffset SovereigntyCampaignsNextFetchAtUtc { get; private set; } =
            DateTimeOffset.UtcNow.AddSeconds(5);
        public DateTimeOffset SovereigntySystemsNextFetchAtUtc { get; private set; } =
            DateTimeOffset.UtcNow.AddMinutes(5);

        public Task<IReadOnlyList<IncursionInfo>> GetIncursionsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<IncursionInfo>>([]);

        public Task<IReadOnlyDictionary<int, SystemKillInfo>> GetSystemKillsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<int, SystemKillInfo>>(new Dictionary<int, SystemKillInfo>());

        public Task<IReadOnlyDictionary<int, SystemJumpInfo>> GetSystemJumpsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<int, SystemJumpInfo>>(new Dictionary<int, SystemJumpInfo>());

        public Task<IReadOnlyList<SovCampaignInfo>> GetSovereigntyCampaignsAsync(CancellationToken cancellationToken = default)
        {
            CampaignFetchCount++;
            SovereigntyCampaignsNextFetchAtUtc = DateTimeOffset.UtcNow.AddSeconds(5);
            return Task.FromResult(Campaigns);
        }

        public Task<IReadOnlyDictionary<int, SovSystemClaimInfo>> GetSovereigntySystemsAsync(CancellationToken cancellationToken = default)
        {
            SystemsFetchCount++;
            SovereigntySystemsNextFetchAtUtc = DateTimeOffset.UtcNow.AddMinutes(5);
            return Task.FromResult(Claims);
        }

        public Task<IReadOnlyDictionary<long, string>> ResolveUniverseNamesAsync(
            IReadOnlyCollection<long> ids,
            CancellationToken cancellationToken = default)
        {
            NamesFetchCount++;
            var result = ids
                .Where(Names.ContainsKey)
                .ToDictionary(id => id, id => Names[id]);
            return Task.FromResult<IReadOnlyDictionary<long, string>>(result);
        }
    }
}
