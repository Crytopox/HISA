using Hisa.Core.Abstractions;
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
        var campaignSeconds = Math.Clamp(_options.CampaignRefreshSeconds, 5, 15);
        var systemsMinutes = Math.Clamp(_options.SystemsRefreshMinutes, 1, 30);
        _logger.LogInformation(
            "Starting SOV campaign refresh. Campaigns every {CampaignSeconds}s, systems every {SystemsMinutes}m.",
            campaignSeconds,
            systemsMinutes);

        var systemsTask = RunSystemsLoopAsync(TimeSpan.FromMinutes(systemsMinutes), stoppingToken);
        var campaignsTask = RunCampaignsLoopAsync(TimeSpan.FromSeconds(campaignSeconds), stoppingToken);
        await Task.WhenAll(campaignsTask, systemsTask);
    }

    private async Task RunCampaignsLoopAsync(TimeSpan interval, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _stateService.RefreshCampaignsAsync(stoppingToken);
                var delay = ComputeDelayUntil(
                    _stateService.Current.CampaignNextFetchAtUtc,
                    interval,
                    TimeSpan.FromSeconds(5),
                    TimeSpan.FromSeconds(15));
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SOV campaigns refresh failed.");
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
    public int CampaignRefreshSeconds { get; set; } = 5;
    public int SystemsRefreshMinutes { get; set; } = 5;
}
