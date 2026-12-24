using System.Text.Json.Serialization.Metadata;
using Hisa.Data.Database;
using Hisa.Core.Abstractions;
using Hisa.Esi;
using Hisa.Services.Incursions;
using Hisa.Services.Alerts;
using Hisa.Services.Routing;
using Hisa.Services.Storm;
using Hisa.Services.ThreatIntel;
using Hisa.Services.SystemActivity;
using Hisa.Services.Wormholes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisa.Services.Background;

public sealed class DatabaseInitializationHostedService : IHostedService
{
    private readonly IDatabaseInitializer _databaseInitializer;
    private readonly ILogger<DatabaseInitializationHostedService> _logger;

    public DatabaseInitializationHostedService(
        IDatabaseInitializer databaseInitializer,
        ILogger<DatabaseInitializationHostedService> logger)
    {
        _databaseInitializer = databaseInitializer;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Initializing SQLite database...");
        await _databaseInitializer.InitializeAsync(cancellationToken);
        _logger.LogInformation("SQLite database initialized.");
        try
        {
            if (await _databaseInitializer.MaintainAsync(cancellationToken) is { } note)
            {
                _logger.LogInformation("SQLite maintenance: {Note}.", note);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Busy or locked: the next start tries again. Nothing depends on it having run.
            _logger.LogWarning(ex, "SQLite maintenance skipped.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddHisaServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHostedService<DatabaseInitializationHostedService>();
        services.AddHisaEsi();
        services.AddSingleton<IJsonTypeInfoResolver>(ServicesJson.Default);
        services.Configure<StormRefreshOptions>(configuration.GetSection("Hisa:Storms"));
        services.Configure<IncursionRefreshOptions>(options =>
        {
            options.RefreshIntervalMinutes = 5;
        });
        services.Configure<SovCampaignRefreshOptions>(options =>
        {
            options.CampaignRefreshSeconds = 5;
            options.SystemsRefreshMinutes = 5;
        });
        services.Configure<SystemActivityRefreshOptions>(options =>
        {
            options.RefreshIntervalMinutes = 60;
        });
        services.AddHttpClient<IStormCenterSource, EveScoutStormCenterSource>(client =>
        {
            client.BaseAddress = new Uri("https://api.eve-scout.com/");
            client.Timeout = TimeSpan.FromSeconds(20);
        });
        services.AddSingleton<IStormStateService, StormStateService>();
        services.AddHostedService<StormRefreshHostedService>();
        services.AddHttpClient<IHubWormholeSource, EveScoutHubWormholeSource>(client =>
        {
            client.BaseAddress = new Uri("https://api.eve-scout.com/");
            client.Timeout = TimeSpan.FromSeconds(20);
        });
        services.AddSingleton<IHubWormholeStateService, HubWormholeStateService>();
        services.AddHostedService<HubWormholeRefreshHostedService>();
        services.AddSingleton<IIncursionStateService, IncursionStateService>();
        services.AddHostedService<IncursionRefreshHostedService>();
        services.AddSingleton<IStandingsService, Hisa.Services.Standings.StandingsService>();
        services.AddSingleton<ISovCampaignStateService, Hisa.Services.SovCampaigns.SovCampaignStateService>();
        services.AddHostedService<SovCampaignRefreshHostedService>();
        services.AddSingleton<ISystemActivityStateService, SystemActivityStateService>();
        services.AddHostedService<SystemActivityRefreshHostedService>();
        services.AddSingleton<LocalCharacterLocationLogFeedHostedService>();
        services.AddSingleton<ILocalCharacterLocationFeed>(sp => sp.GetRequiredService<LocalCharacterLocationLogFeedHostedService>());
        services.AddHostedService(sp => sp.GetRequiredService<LocalCharacterLocationLogFeedHostedService>());
        services.AddSingleton<IntelChatLogFeedHostedService>();
        services.AddSingleton<IIntelFeed>(sp => sp.GetRequiredService<IntelChatLogFeedHostedService>());
        services.AddHostedService(sp => sp.GetRequiredService<IntelChatLogFeedHostedService>());
        AddThreatIntel(services);
        services.AddSingleton<FleetBoostTrackerService>();
        services.AddSingleton<IFleetBoostTracker>(sp => sp.GetRequiredService<FleetBoostTrackerService>());
        services.AddHostedService(sp => sp.GetRequiredService<FleetBoostTrackerService>());
        services.AddSingleton<MiningSessionLogFeedHostedService>();
        services.AddSingleton<IMiningSessionFeed>(sp => sp.GetRequiredService<MiningSessionLogFeedHostedService>());
        services.AddHostedService(sp => sp.GetRequiredService<MiningSessionLogFeedHostedService>());
        services.AddSingleton<ISovUpgradeStateService, SovUpgradeStateService>();
        services.AddSingleton<IMiningSiteTrackerService, MiningSiteTrackerService>();
        services.AddSingleton<IAnsiblexNetworkStateService, AnsiblexNetworkStateService>();
        services.AddSingleton<IPharoluxCynoBeaconStateService, PharoluxCynoBeaconStateService>();
        services.AddSingleton<IRouteDistanceService, DijkstraRouteDistanceService>();
        services.AddSingleton<IAlertRuleEngine, AlertRuleEngine>();
        return services;
    }

    private static void AddThreatIntel(IServiceCollection services)
    {
        services.AddHttpClient(ZkillboardApiClient.ClientName, (sp, client) =>
        {
            var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Hisa.Esi.Options.EsiOptions>>().CurrentValue;
            client.BaseAddress = new Uri("https://zkillboard.com/");
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        });
        services.AddHttpClient(ThreatIntelEsiClient.ClientName, (sp, client) =>
        {
            var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Hisa.Esi.Options.EsiOptions>>().CurrentValue;
            client.BaseAddress = new Uri(options.BaseUrl);
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
            if (!string.IsNullOrWhiteSpace(options.CompatibilityDate))
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("X-Compatibility-Date", options.CompatibilityDate);
            }
        });
        services.AddSingleton<ZkillboardApiClient>();
        services.AddSingleton<ThreatIntelEsiClient>();
        services.AddSingleton<ShipTypeCatalog>();
        services.AddSingleton<IThreatWatchlist, ThreatWatchlistService>();
        services.AddSingleton<PilotProfileService>();
        services.AddSingleton<IPilotProfileService>(sp => sp.GetRequiredService<PilotProfileService>());
        services.AddHostedService(sp => sp.GetRequiredService<PilotProfileService>());
        services.AddSingleton<HostileTrackerService>();
        services.AddSingleton<IHostileTracker>(sp => sp.GetRequiredService<HostileTrackerService>());
        services.AddHostedService(sp => sp.GetRequiredService<HostileTrackerService>());
    }
}
