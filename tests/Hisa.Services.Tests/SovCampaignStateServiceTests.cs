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

    [Fact]
    public async Task RefreshCampaigns_PublishesOnlyWhenDataChanges()
    {
        var esi = new FakeEsiPublicClient { Campaigns = [Campaign(1, 30000001, DateTimeOffset.UtcNow.AddHours(-1), 0.5)] };
        var service = new SovCampaignStateService(esi, NullLogger<SovCampaignStateService>.Instance);
        var published = 0;
        service.SovCampaignSnapshotUpdated += (_, _) => published++;

        await service.RefreshCampaignsAsync();
        await service.RefreshCampaignsAsync();
        Assert.Equal(1, published);

        esi.Campaigns = [Campaign(1, 30000001, esi.Campaigns[0].StartTimeUtc, 0.6)];
        await service.RefreshCampaignsAsync();
        Assert.Equal(2, published);
        Assert.Equal(3, esi.CampaignFetchCount);
    }

    [Fact]
    public void SetInterest_RaisesOnlyOnChange()
    {
        var service = new SovCampaignStateService(new FakeEsiPublicClient(), NullLogger<SovCampaignStateService>.Instance);
        var raised = 0;
        service.InterestChanged += (_, _) => raised++;

        service.SetInterest(new HashSet<int> { 1, 2 }, null);
        service.SetInterest(new HashSet<int> { 2, 1 }, null);
        service.SetInterest(new HashSet<int> { 2, 1 }, 5);
        service.SetInterest(new HashSet<int> { 2, 1 }, 5, watchAllCampaigns: true);

        Assert.Equal(3, raised);
    }

    [Theory]
    [InlineData(-60, true, null, false, 5)]    // in progress and on the current map
    [InlineData(-60, false, 7L, false, 5)]     // in progress and focused
    [InlineData(-60, false, null, true, 5)]    // in progress and campaign list open
    [InlineData(-60, false, null, false, 60)]  // in progress but nobody is looking
    [InlineData(60, true, null, false, 5)]     // starts within the lead time
    [InlineData(3600, true, 7L, true, 60)]     // starts much later
    public void CampaignDelay_IsFastOnlyForWatchedInProgressCampaigns(
        int startOffsetSeconds, bool onMap, long? focusedId, bool watchAll, int expectedSeconds)
    {
        var now = DateTimeOffset.Parse("2026-12-02T12:00:00Z");
        var snapshot = new SovCampaignSnapshot
        {
            FetchedAtUtc = now,
            Source = "test",
            Campaigns = [Campaign(7, 30000001, now.AddSeconds(startOffsetSeconds), 0)],
            ClaimsBySystemId = new Dictionary<int, SovSystemClaimInfo>(),
            ActiveSystemIds = new HashSet<int>(),
            ActiveConstellationIds = new HashSet<int>(),
            ScoreBiasBySystemId = new Dictionary<int, double>(),
            DefenderAllianceIdBySystemId = new Dictionary<int, long>(),
            CampaignNextFetchAtUtc = now.AddSeconds(2)
        };
        var interest = onMap ? new HashSet<int> { 30000001 } : new HashSet<int> { 30000002 };

        var delay = Hisa.Services.Background.SovCampaignRefreshHostedService.ComputeCampaignDelay(
            snapshot, interest, focusedId, watchAll, now, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), delay);
    }

    private static SovCampaignInfo Campaign(long id, int systemId, DateTimeOffset start, double defenderScore) => new()
    {
        CampaignId = id,
        StructureId = id + 100,
        SolarSystemId = systemId,
        ConstellationId = 20000001,
        EventType = "tcu_defense",
        StartTimeUtc = start,
        DefenderScore = defenderScore,
        AttackersScore = 1 - defenderScore
    };

    private sealed class FakeEsiPublicClient : IEsiPublicClient
    {
        public IReadOnlyList<SovCampaignInfo> Campaigns { get; set; } = [];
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
