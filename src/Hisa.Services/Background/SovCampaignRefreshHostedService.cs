using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hisa.Services.Background;

public sealed class SovCampaignRefreshHostedService : BackgroundService
{
    private readonly ISovCampaignStateService _stateService;
    private readonly ILogger<SovCampaignRefreshHostedService> _logger;
    private readonly SovCampaignRefreshOptions _options;

    public SovCampaignRefreshHostedService(
        ISovCampaignStateService stateService,
        IOptions<SovCampaignRefreshOptions> options,
        ILogger<SovCampaignRefreshHostedService> logger)
    {
        _stateService = stateService;
        _logger = logger;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var activeInterval = TimeSpan.FromSeconds(Math.Clamp(_options.CampaignRefreshSeconds, 5, 15));
        var idleInterval = TimeSpan.FromSeconds(Math.Clamp(_options.IdleCampaignRefreshSeconds, 15, 300));
        var systemsMinutes = Math.Clamp(_options.SystemsRefreshMinutes, 1, 30);
        _logger.LogInformation(
            "Starting SOV campaign refresh. Campaigns every {ActiveSeconds}s while a watched campaign is in progress, otherwise every {IdleSeconds}s; systems every {SystemsMinutes}m.",
            activeInterval.TotalSeconds,
            idleInterval.TotalSeconds,
            systemsMinutes);

        var systemsTask = RunSystemsLoopAsync(TimeSpan.FromMinutes(systemsMinutes), stoppingToken);
        var campaignsTask = RunCampaignsLoopAsync(activeInterval, idleInterval, stoppingToken);
        await Task.WhenAll(campaignsTask, systemsTask);
    }

    private async Task RunCampaignsLoopAsync(TimeSpan activeInterval, TimeSpan idleInterval, CancellationToken stoppingToken)
    {
        using var wake = new SemaphoreSlim(0);
        void OnInterestChanged(object? sender, EventArgs e)
        {
            if (wake.CurrentCount == 0)
            {
                wake.Release();
            }
        }

        _stateService.InterestChanged += OnInterestChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var refreshedAt = DateTimeOffset.UtcNow;
                var failed = false;
                try
                {
                    await _stateService.RefreshCampaignsAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    failed = true;
                    _logger.LogWarning(ex, "SOV campaigns refresh failed.");
                }

                try
                {
                    // Sleep until the next fetch is due; re-evaluate early when the user focuses a
                    // campaign or the map view changes, so watched fights speed up immediately.
                    while (true)
                    {
                        var delay = failed
                            ? activeInterval
                            : ComputeCampaignDelay(
                                _stateService.Current,
                                _stateService.InterestSystemIds,
                                _stateService.FocusedCampaignId,
                                _stateService.WatchAllCampaigns,
                                DateTimeOffset.UtcNow,
                                activeInterval,
                                idleInterval);
                        var remaining = refreshedAt + delay - DateTimeOffset.UtcNow;
                        if (remaining <= TimeSpan.Zero)
                        {
                            break;
                        }

                        if (!await wake.WaitAsync(remaining, stoppingToken))
                        {
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        finally
        {
            _stateService.InterestChanged -= OnInterestChanged;
        }
    }

    /// <summary>
    /// Fast polling only while a campaign the user can see (on the current map, focused, or in the open campaign list) is in
    /// progress or about to start; otherwise poll slowly. Fast polling still honours the ESI cache time.
    /// </summary>
    internal static TimeSpan ComputeCampaignDelay(
        SovCampaignSnapshot snapshot,
        IReadOnlySet<int> interestSystemIds,
        long? focusedCampaignId,
        bool watchAllCampaigns,
        DateTimeOffset nowUtc,
        TimeSpan activeInterval,
        TimeSpan idleInterval)
    {
        if (!HasWatchedCampaignInProgress(snapshot.Campaigns, interestSystemIds, focusedCampaignId, watchAllCampaigns, nowUtc))
        {
            return idleInterval;
        }

        var remaining = snapshot.CampaignNextFetchAtUtc - nowUtc;
        if (remaining <= TimeSpan.Zero)
        {
            remaining = activeInterval;
        }

        return remaining < activeInterval ? activeInterval :
            remaining > ActiveIntervalMax ? ActiveIntervalMax : remaining;
    }

    internal static bool HasWatchedCampaignInProgress(
        IReadOnlyList<SovCampaignInfo> campaigns,
        IReadOnlySet<int> interestSystemIds,
        long? focusedCampaignId,
        bool watchAllCampaigns,
        DateTimeOffset nowUtc)
    {
        var startsBy = nowUtc + StartLeadTime;
        foreach (var campaign in campaigns)
        {
            if (campaign.StartTimeUtc > startsBy)
            {
                continue;
            }

            if (watchAllCampaigns || campaign.CampaignId == focusedCampaignId || interestSystemIds.Contains(campaign.SolarSystemId))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly TimeSpan StartLeadTime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ActiveIntervalMax = TimeSpan.FromSeconds(15);

    private async Task RunSystemsLoopAsync(TimeSpan interval, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _stateService.RefreshSystemsAsync(stoppingToken);
                var delay = ComputeDelayUntil(
                    _stateService.Current.SystemsNextFetchAtUtc,
                    interval,
                    TimeSpan.FromMinutes(1),
                    TimeSpan.FromMinutes(10));
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SOV systems refresh failed.");
                try
                {
                    await Task.Delay(interval, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private static TimeSpan ComputeDelayUntil(
        DateTimeOffset nextFetchAtUtc,
        TimeSpan fallback,
        TimeSpan min,
        TimeSpan max)
    {
        var remaining = nextFetchAtUtc - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            remaining = fallback;
        }

        if (remaining < min)
        {
            remaining = min;
        }

        if (remaining > max)
        {
            remaining = max;
        }

        return remaining;
    }
}

public sealed class SovCampaignRefreshOptions
{
    /// <summary>Poll interval while a campaign on the current map (or focused) is in progress.</summary>
    public int CampaignRefreshSeconds { get; set; } = 5;

    /// <summary>Poll interval when no watched campaign is in progress.</summary>
    public int IdleCampaignRefreshSeconds { get; set; } = 60;
    public int SystemsRefreshMinutes { get; set; } = 5;
}
