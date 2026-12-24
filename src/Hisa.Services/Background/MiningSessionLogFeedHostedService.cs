using System.Net.Http.Json;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Data.Database;
using Hisa.Logs.GameLogs;
using Hisa.Logs.LocalChatLogs;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisa.Services.Background;

public sealed class MiningSessionLogFeedHostedService : BackgroundService, IMiningSessionFeed
{
    private const string LogsRootSettingsKey = "Tracking.LogsRootPath";
    private const string MiningEnabledSettingsKey = "Mining.Enabled";
    private const string RecentSessionLookbackHoursSettingsKey = "Mining.RecentSessionLookbackHours";
    private const string MiningRefineYieldPercentSettingsKey = "Mining.RefineYieldPercent";
    private const string MiningOreReferenceCacheSettingsKey = "Mining.OreReferenceCache";
    private const string MiningGasPriceCacheSettingsKey = "Mining.GasPriceCache";
    private static readonly TimeSpan OreReferenceRefreshInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan PriceRetryInterval = TimeSpan.FromMinutes(5);
    private int _liveRefreshPending;

    private readonly ISettingsService _settingsService;
    private readonly ISdeDatabase _sdeDatabase;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MiningSessionLogFeedHostedService> _logger;
    private readonly GameLogMiningTracker _tracker = new();
    private readonly HistoricalSnapshotCache _historicalSnapshotCache = new();
    private readonly SemaphoreSlim _oreRefreshSync = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<int, MiningCharacterStatsSnapshot> _snapshotByCharacterId = [];
    private volatile Dictionary<string, double>? _oreVolumesByName;
    private Dictionary<string, RawOreReferenceValue> _rawOreValuesByName = new(StringComparer.OrdinalIgnoreCase);
    private volatile Dictionary<string, OreReferenceValue> _oreValuesByName = new(StringComparer.OrdinalIgnoreCase);
    private volatile GasPriceState? _gasPrices;
    private DateTime _oreValuesRefreshDueUtc = DateTime.MinValue;
    private bool _enabled;
    private string? _gameLogsDirectory;
    private decimal _refineYieldFactor = 0.9063m;

    public MiningSessionLogFeedHostedService(
        ISettingsService settingsService,
        ISdeDatabase sdeDatabase,
        IHttpClientFactory httpClientFactory,
        ILogger<MiningSessionLogFeedHostedService> logger)
    {
        _settingsService = settingsService;
        _sdeDatabase = sdeDatabase;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _tracker.SnapshotUpdated += OnTrackerSnapshotUpdated;
        _tracker.ReadFailed += (_, failure) =>
            _logger.LogWarning(failure.Exception, "Could not read {Path} for mining sessions. Retrying.", failure.Path);
    }

    public event EventHandler<IReadOnlyDictionary<int, MiningCharacterStatsSnapshot>>? SnapshotUpdated;

    public IReadOnlyDictionary<int, MiningCharacterStatsSnapshot> Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<int, MiningCharacterStatsSnapshot>(_snapshotByCharacterId);
            }
        }
    }

    public async Task<IReadOnlyDictionary<int, MiningCharacterStatsSnapshot>> GetSnapshotAsync(
        MiningStatsRangeMode rangeMode,
        CancellationToken cancellationToken = default)
    {
        await EnsureOreValuesFreshAsync(cancellationToken);

        if (rangeMode == MiningStatsRangeMode.CurrentSession)
        {
            return _tracker.Snapshot.ToDictionary(
                kvp => kvp.Key,
                kvp => BuildCharacterSnapshot(kvp.Value, kvp.Value.SessionStartedUtc));
        }

        var gameLogsDirectory = _gameLogsDirectory ?? await ResolveGameLogsDirectoryAsync(cancellationToken);
        if (gameLogsDirectory is null)
        {
            return new Dictionary<int, MiningCharacterStatsSnapshot>();
        }

        return await GetAdaptiveWindowSnapshotAsync(gameLogsDirectory, GetRangeWindow(rangeMode), cancellationToken);
    }

    public async Task<IReadOnlyDictionary<int, MiningCharacterStatsSnapshot>> GetRollingSnapshotAsync(
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        await EnsureOreValuesFreshAsync(cancellationToken);

        var gameLogsDirectory = _gameLogsDirectory ?? await ResolveGameLogsDirectoryAsync(cancellationToken);
        if (gameLogsDirectory is null)
        {
            return new Dictionary<int, MiningCharacterStatsSnapshot>();
        }

        return await GetAdaptiveWindowSnapshotAsync(gameLogsDirectory, window, cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _enabled = await _settingsService.GetAsync<bool?>(MiningEnabledSettingsKey, stoppingToken) ?? false;
        if (!_enabled)
        {
            _logger.LogInformation("Mining session tracking is disabled by settings.");
            return;
        }

        _gameLogsDirectory = await ResolveGameLogsDirectoryAsync(stoppingToken);
        if (_gameLogsDirectory is null)
        {
            _logger.LogWarning("Mining session tracking disabled: GameLogs directory was not found.");
            return;
        }

        await EnsureOreValuesFreshAsync(stoppingToken);
        var lookback = await ResolveInitialScanLookbackAsync(stoppingToken);
        _logger.LogInformation("Starting mining session tracking from: {Path}", _gameLogsDirectory);
        _logger.LogInformation("Mining session startup scan lookback: {Hours} hour(s).", lookback.TotalHours);
        await _tracker.StartAsync(_gameLogsDirectory, lookback, stoppingToken);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            await _tracker.StopAsync();
        }
    }

    public override void Dispose()
    {
        _oreRefreshSync.Dispose();
        _tracker.Dispose();
        base.Dispose();
    }

    private void OnTrackerSnapshotUpdated(object? sender, IReadOnlyDictionary<int, MiningSessionSnapshot> snapshot)
    {
        // The tracker's watcher sees new session files first; let the history pick them up now.
        _historicalSnapshotCache.InvalidateListing();
        PublishCurrentSession();
        if ((!OreRefreshCanWait() || GasPriceRefreshIsDue()) &&
            Interlocked.Exchange(ref _liveRefreshPending, 1) == 0)
        {
            _ = RefreshLivePricesAsync();
        }
    }

    private async Task RefreshLivePricesAsync()
    {
        try
        {
            await EnsureOreValuesFreshAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update live mining prices.");
        }
        finally
        {
            Volatile.Write(ref _liveRefreshPending, 0);
        }
    }

    private void PublishCurrentSession()
    {
        try
        {
            lock (_gate)
            {
                // A price refresh may finish after newer log events. Always value the latest session.
                var current = _tracker.Snapshot;
                _snapshotByCharacterId.Clear();
                foreach (var (id, session) in current)
                    _snapshotByCharacterId[id] = BuildCharacterSnapshot(session, session.SessionStartedUtc);
            }
            SnapshotUpdated?.Invoke(this, Snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to rebuild mining session snapshot.");
        }
    }

    private MiningCharacterStatsSnapshot BuildCharacterSnapshot(
        MiningSessionSnapshot session,
        DateTime baselineUtc,
        DateTime? rateWindowEndUtc = null)
    {
        var activityStartUtc = session.FirstActivityUtc > session.SessionStartedUtc
            ? session.FirstActivityUtc
            : session.SessionStartedUtc;
        var startUtc = activityStartUtc > baselineUtc ? activityStartUtc : baselineUtc;
        var rateWindowEnd = rateWindowEndUtc ?? session.LastActivityUtc;
        var elapsed = rateWindowEnd > startUtc
            ? rateWindowEnd - startUtc
            : TimeSpan.FromSeconds(1);
        var elapsedHours = Math.Max(elapsed.TotalHours, 1d / 3600d);

        var volumesByName = _oreVolumesByName;
        var oreValuesByName = _oreValuesByName;
        var gasValuesByName = _gasPrices?.ValuesByName;
        var oreStats = session.Ores
            .Select(ore =>
            {
                var oreValue = gasValuesByName is not null && gasValuesByName.TryGetValue(ore.OreName, out var gasValue)
                    ? gasValue
                    : GetOreReferenceValue(oreValuesByName, ore.OreName);
                var minedUnits = ore.MinedUnits + ore.BonusUnits;
                var volumePerUnit = volumesByName is not null && volumesByName.TryGetValue(ore.OreName, out var localVolume)
                    ? localVolume
                    : oreValue?.VolumeM3 ?? 0d;
                var iskPerUnit = oreValue?.EstimatedIskPerUnit ?? 0m;
                var regularYieldVolume = ore.MinedUnits * volumePerUnit;
                var critYieldVolume = ore.BonusUnits * volumePerUnit;
                return new MiningOreStatsSnapshot
                {
                    OreName = ore.OreName,
                    MinedUnits = ore.MinedUnits,
                    BonusUnits = ore.BonusUnits,
                    WasteUnits = ore.WasteUnits,
                    VolumePerUnitM3 = volumePerUnit,
                    EstimatedIskPerUnit = iskPerUnit,
                    TotalRegularYieldVolumeM3 = regularYieldVolume,
                    TotalCritVolumeM3 = critYieldVolume,
                    TotalMinedVolumeM3 = minedUnits * volumePerUnit,
                    TotalWasteVolumeM3 = ore.WasteUnits * volumePerUnit,
                    TotalEstimatedIsk = minedUnits * iskPerUnit,
                    LastKnownEfficiencyPercent = ore.LastKnownEfficiencyPercent
                };
            })
            .OrderByDescending(x => x.TotalMinedVolumeM3)
            .ToList();

        var totalRegularYieldVolume = oreStats.Sum(x => x.TotalRegularYieldVolumeM3);
        var totalCritVolume = oreStats.Sum(x => x.TotalCritVolumeM3);
        var totalMinedVolume = oreStats.Sum(x => x.TotalMinedVolumeM3);
        var totalWasteVolume = oreStats.Sum(x => x.TotalWasteVolumeM3);
        var totalEstimatedIsk = oreStats.Sum(x => x.TotalEstimatedIsk);
        var totalWasteEstimatedIsk = oreStats.Sum(x => x.WasteUnits * x.EstimatedIskPerUnit);
        var totalDepletionVolume = totalRegularYieldVolume + totalWasteVolume;
        var totalMiningVolume = totalMinedVolume + totalWasteVolume;
        var efficiencyRatio = totalMiningVolume <= 0
            ? 1d
            : totalMinedVolume / totalMiningVolume;
        var yieldPercent = totalDepletionVolume <= 0 ? 0d : (totalRegularYieldVolume / totalDepletionVolume) * 100d;
        var critPercent = totalDepletionVolume <= 0 ? 0d : (totalCritVolume / totalDepletionVolume) * 100d;
        var wastePercent = totalDepletionVolume <= 0 ? 0d : (totalWasteVolume / totalDepletionVolume) * 100d;
        var efficiencyPercent = totalDepletionVolume <= 0 ? 100d : (totalMinedVolume / totalDepletionVolume) * 100d;

        return new MiningCharacterStatsSnapshot
        {
            CharacterId = session.CharacterId,
            CharacterName = session.CharacterName,
            SessionStartedUtc = startUtc,
            FirstActivityUtc = session.FirstActivityUtc,
            LastActivityUtc = session.LastActivityUtc,
            SourceFilePath = session.SourceFilePath,
            PrimaryOreName = oreStats.FirstOrDefault()?.OreName ?? string.Empty,
            CurrentEfficiencyPercent = session.CurrentEfficiencyPercent,
            TotalRegularYieldVolumeM3 = totalRegularYieldVolume,
            TotalCritVolumeM3 = totalCritVolume,
            TotalMinedVolumeM3 = totalMinedVolume,
            TotalWasteVolumeM3 = totalWasteVolume,
            TotalMiningVolumeM3 = totalMiningVolume,
            YieldPercent = yieldPercent,
            CritPercent = critPercent,
            WastePercent = wastePercent,
            EfficiencyPercent = efficiencyPercent,
            MiningRateM3PerHour = totalMinedVolume / elapsedHours,
            WasteRateM3PerHour = totalWasteVolume / elapsedHours,
            DepletionRateM3PerHour = totalDepletionVolume / elapsedHours,
            TotalMiningRateM3PerHour = totalMiningVolume / elapsedHours,
            TotalEstimatedIsk = totalEstimatedIsk,
            TotalWasteEstimatedIsk = totalWasteEstimatedIsk,
            EstimatedIskPerHour = totalEstimatedIsk / (decimal)elapsedHours,
            WasteEstimatedIskPerHour = totalWasteEstimatedIsk / (decimal)elapsedHours,
            EfficiencyRatio = efficiencyRatio,
            Ores = oreStats
        };
    }

    private async Task<IReadOnlyDictionary<int, MiningCharacterStatsSnapshot>> GetAdaptiveWindowSnapshotAsync(
        string gameLogsDirectory,
        TimeSpan window,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var cutoffUtc = now - window;
        var raw = await _historicalSnapshotCache.ReadAsync(gameLogsDirectory, cutoffUtc, cancellationToken);

        if (raw.Count == 0)
        {
            return new Dictionary<int, MiningCharacterStatsSnapshot>();
        }

        return raw.ToDictionary(
            kvp => kvp.Key,
            kvp => BuildCharacterSnapshot(kvp.Value, cutoffUtc, now));
    }

    private static TimeSpan GetRangeWindow(MiningStatsRangeMode rangeMode)
    {
        return rangeMode switch
        {
            MiningStatsRangeMode.Last1Hour => TimeSpan.FromHours(1),
            MiningStatsRangeMode.Last2Hours => TimeSpan.FromHours(2),
            MiningStatsRangeMode.Last4Hours => TimeSpan.FromHours(4),
            MiningStatsRangeMode.Last6Hours => TimeSpan.FromHours(6),
            MiningStatsRangeMode.Last8Hours => TimeSpan.FromHours(8),
            MiningStatsRangeMode.Last12Hours => TimeSpan.FromHours(12),
            MiningStatsRangeMode.Last24Hours => TimeSpan.FromHours(24),
            MiningStatsRangeMode.Last3Days => TimeSpan.FromDays(3),
            MiningStatsRangeMode.Last7Days => TimeSpan.FromDays(7),
            _ => TimeSpan.Zero
        };
    }

    private async Task EnsureOreValuesFreshAsync(CancellationToken cancellationToken)
    {
        var ore = _oreValuesByName;
        var gas = _gasPrices?.ValuesByName;
        await RefreshPricesIfDueAsync(cancellationToken);
        if ((!ReferenceEquals(ore, _oreValuesByName) || !ReferenceEquals(gas, _gasPrices?.ValuesByName))
            && _tracker.Snapshot.Count > 0)
            PublishCurrentSession();
    }

    private async Task RefreshPricesIfDueAsync(CancellationToken cancellationToken)
    {
        var nextRefineYieldFactor = await ResolveRefineYieldFactorAsync(cancellationToken);
        lock (_gate)
        {
            if (nextRefineYieldFactor != _refineYieldFactor)
            {
                _refineYieldFactor = nextRefineYieldFactor;
                RebuildDerivedOreValues();
            }
        }

        if (_oreVolumesByName is not null && OreRefreshCanWait() && !GasPriceRefreshIsDue())
        {
            return;
        }

        await _oreRefreshSync.WaitAsync(cancellationToken);
        try
        {
            if (_oreVolumesByName is null)
            {
                try
                {
                    _oreVolumesByName = await LoadOreVolumesByNameAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Failed to load mining resource volumes from the local SDE.");
                }
            }

            if (_oreValuesByName.Count == 0 && !OreRefreshCanWait())
            {
                await TryLoadCachedOreValuesAsync(cancellationToken);
            }

            var oreRefresh = OreRefreshCanWait() ? Task.CompletedTask : RefreshOreValuesAsync(cancellationToken);
            var gasRefresh = GasPriceRefreshIsDue() ? EnsureGasPricesFreshAsync(cancellationToken) : Task.CompletedTask;
            await Task.WhenAll(oreRefresh, gasRefresh);
        }
        finally
        {
            _oreRefreshSync.Release();
        }
    }

    private bool GasPriceRefreshIsDue() =>
        _gasPrices is not { } state || DateTime.UtcNow >= state.RefreshDueUtc;

    private async Task EnsureGasPricesFreshAsync(CancellationToken cancellationToken)
    {
        if (_gasPrices is null)
        {
            try
            {
                var cached = await _settingsService.GetAsync<GasPriceCachePayload>(MiningGasPriceCacheSettingsKey, cancellationToken);
                if (cached is not null)
                {
                    ApplyGasPrices(cached);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Failed to load cached mining gas prices.");
            }
        }

        if (!GasPriceRefreshIsDue())
        {
            return;
        }

        GasPriceCachePayload refreshed;
        try
        {
            using var client = _httpClientFactory.CreateClient(nameof(MiningSessionLogFeedHostedService));
            client.BaseAddress ??= new Uri("https://haakario.com/");
            client.Timeout = TimeSpan.FromSeconds(20);

            var response = await client.GetFromJsonAsync("api/public/v1/ores/gas", ServicesJson.Web.OreEnvelopeListGasPriceDto, cancellationToken);
            if (response?.Data is not { Count: > 0 })
            {
                throw new InvalidDataException("The mining gas price feed returned no entries.");
            }

            refreshed = new GasPriceCachePayload(response.GeneratedAt, DateTime.UtcNow, response.Data);
            ApplyGasPrices(refreshed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _gasPrices = new GasPriceState(
                _gasPrices?.ValuesByName ?? new Dictionary<string, OreReferenceValue>(StringComparer.OrdinalIgnoreCase),
                DateTime.UtcNow + PriceRetryInterval);
            _logger.LogWarning(ex, "Failed to refresh mining gas prices from Haakario. Existing estimates will be used when available.");
            return;
        }

        try
        {
            await _settingsService.SetAsync(MiningGasPriceCacheSettingsKey, refreshed, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Failed to save mining gas prices to the cache.");
        }
    }

    private void ApplyGasPrices(GasPriceCachePayload payload)
    {
        var values = new Dictionary<string, OreReferenceValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var gas in payload.Items)
        {
            if (!string.IsNullOrWhiteSpace(gas.Name))
            {
                values[gas.Name.Trim()] = new OreReferenceValue(
                    gas.Volume > 0d ? gas.Volume : 0d,
                    Math.Max(0m, gas.UnitPriceToday));
            }
        }

        if (values.Count == 0)
        {
            throw new InvalidDataException("The mining gas price feed contained no named entries.");
        }

        _gasPrices = new GasPriceState(values, payload.RefreshedAtUtc + OreReferenceRefreshInterval);
    }

    private async Task RefreshOreValuesAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var client = _httpClientFactory.CreateClient(nameof(MiningSessionLogFeedHostedService));
            client.BaseAddress ??= new Uri("https://haakario.com/");
            client.Timeout = TimeSpan.FromSeconds(20);

            var standardTask = client.GetFromJsonAsync("api/public/v1/ores/standard", ServicesJson.Web.OreEnvelopeListStandardOreDto, cancellationToken);
            var moonTask = client.GetFromJsonAsync("api/public/v1/ores/moon", ServicesJson.Web.OreEnvelopeListMoonOreDto, cancellationToken);
            var iceTask = client.GetFromJsonAsync("api/public/v1/ores/ice", ServicesJson.Web.OreEnvelopeListIceOreDto, cancellationToken);
            var prismaticiteTask = client.GetFromJsonAsync("api/public/v1/ores/prismaticite", ServicesJson.Web.OreEnvelopePrismaticiteDto, cancellationToken);
            await Task.WhenAll(standardTask, moonTask, iceTask, prismaticiteTask);

            var nextRaw = new Dictionary<string, RawOreReferenceValue>(StringComparer.OrdinalIgnoreCase);
            var sourceGeneratedAtUtc = new[]
            {
                standardTask.Result?.GeneratedAt,
                moonTask.Result?.GeneratedAt,
                iceTask.Result?.GeneratedAt,
                prismaticiteTask.Result?.GeneratedAt
            }
            .Where(x => x.HasValue)
            .Select(x => DateTime.SpecifyKind(x!.Value, DateTimeKind.Utc))
            .DefaultIfEmpty(DateTime.UtcNow)
            .Max();

            foreach (var ore in standardTask.Result?.Data ?? [])
            {
                nextRaw[ore.Name] = new RawOreReferenceValue(ore.Volume, ore.UnitsToReprocess, (decimal)ore.RefinedValueToday, IsDirectPerOreValue: false);
            }

            foreach (var ore in moonTask.Result?.Data ?? [])
            {
                var rawValue = new RawOreReferenceValue(ore.Volume ?? 0d, ore.UnitsToReprocess, (decimal)ore.RefinedValueToday, IsDirectPerOreValue: false);
                nextRaw[ore.Name] = rawValue;
                AddOreLookupAliases(nextRaw, ore.Name, rawValue);
            }

            foreach (var ore in iceTask.Result?.Data ?? [])
            {
                nextRaw[ore.Name] = new RawOreReferenceValue(ore.Volume, ore.UnitsToReprocess, (decimal)ore.RefinedValueToday, IsDirectPerOreValue: false);
            }

            var prismaticite = prismaticiteTask.Result?.Data;
            if (prismaticite?.OreName is { Length: > 0 } prismaticiteName)
            {
                nextRaw[prismaticiteName] = new RawOreReferenceValue(prismaticite.OreVolume, 1, (decimal)prismaticite.ExpectedRandomValuePerOre, IsDirectPerOreValue: true);
            }

            if (nextRaw.Count == 0)
                throw new InvalidDataException("The ore price feed returned no entries.");

            var refreshedAtUtc = DateTime.UtcNow;
            var refreshDueUtc = refreshedAtUtc + OreReferenceRefreshInterval;
            var cachePayload = new OreReferenceCachePayload
            {
                SourceGeneratedAtUtc = sourceGeneratedAtUtc,
                RefreshedAtUtc = refreshedAtUtc,
                RefreshDueUtc = refreshDueUtc,
                Items = nextRaw
                    .Select(kvp => new OreReferenceCacheItem
                    {
                        OreName = kvp.Key,
                        VolumeM3 = kvp.Value.VolumeM3,
                        UnitsToReprocess = kvp.Value.UnitsToReprocess,
                        ReferenceValue = kvp.Value.ReferenceValue,
                        IsDirectPerOreValue = kvp.Value.IsDirectPerOreValue
                    })
                    .ToList()
            };

            lock (_gate)
            {
                _rawOreValuesByName = nextRaw;
                _oreValuesRefreshDueUtc = refreshDueUtc;
                RebuildDerivedOreValues();
            }

            await _settingsService.SetAsync(MiningOreReferenceCacheSettingsKey, cachePayload, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            lock (_gate)
            {
                // Keep a successful refresh fresh even if saving the disk cache failed.
                if (_oreValuesRefreshDueUtc <= DateTime.UtcNow)
                    _oreValuesRefreshDueUtc = DateTime.UtcNow + PriceRetryInterval;
            }
            _logger.LogWarning(ex, "Failed to refresh or save mining ore values from Haakario. Existing estimates will be used when available.");
        }
    }

    private async Task<Dictionary<string, double>> LoadOreVolumesByNameAsync(CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.typeName, t.volume
            FROM invTypes t
            INNER JOIN invGroups g ON g.groupID = t.groupID
            WHERE t.volume > 0
              AND (g.categoryID = 25 OR g.groupID = 711 OR t.typeName = 'Prismaticite');
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetString(0)] = reader.GetDouble(1);
        }

        return result;
    }

    private async Task<string?> ResolveGameLogsDirectoryAsync(CancellationToken cancellationToken)
    {
        var configuredRoot = await _settingsService.GetAsync<string>(LogsRootSettingsKey, cancellationToken);
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            var configuredValidation = LocalChatLogsPathValidator.Validate(configuredRoot);
            if (configuredValidation.IsValid && configuredValidation.NormalizedLogsRootPath is not null)
            {
                var configuredGameLogs = Path.Combine(configuredValidation.NormalizedLogsRootPath, "Gamelogs");
                if (Directory.Exists(configuredGameLogs))
                {
                    return configuredGameLogs;
                }
            }
        }

        var defaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "EVE", "logs");
        var defaultValidation = LocalChatLogsPathValidator.Validate(defaultRoot);
        if (defaultValidation.IsValid && defaultValidation.NormalizedLogsRootPath is not null)
        {
            var defaultGameLogs = Path.Combine(defaultValidation.NormalizedLogsRootPath, "Gamelogs");
            if (Directory.Exists(defaultGameLogs))
            {
                return defaultGameLogs;
            }
        }

        return null;
    }

    private async Task<TimeSpan> ResolveInitialScanLookbackAsync(CancellationToken cancellationToken)
    {
        var configured = await _settingsService.GetAsync<int?>(RecentSessionLookbackHoursSettingsKey, cancellationToken);
        return TimeSpan.FromHours(Math.Clamp(configured ?? 24, 1, 168));
    }

    private async Task<decimal> ResolveRefineYieldFactorAsync(CancellationToken cancellationToken)
    {
        var configuredPercent = await _settingsService.GetAsync<decimal?>(MiningRefineYieldPercentSettingsKey, cancellationToken);
        var clampedPercent = Math.Clamp(configuredPercent ?? 90.63m, 1m, 100m);
        return clampedPercent / 100m;
    }

    private void RebuildDerivedOreValues()
    {
        var next = new Dictionary<string, OreReferenceValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in _rawOreValuesByName)
        {
            var raw = kvp.Value;
            var units = raw.IsDirectPerOreValue ? 1 : Math.Max(1, raw.UnitsToReprocess);
            var iskPerUnit = raw.ReferenceValue * _refineYieldFactor / units;
            next[kvp.Key] = new OreReferenceValue(raw.VolumeM3 > 0d ? raw.VolumeM3 : 0d, iskPerUnit);
        }

        _oreValuesByName = next;
    }

    private static OreReferenceValue? GetOreReferenceValue(
        IReadOnlyDictionary<string, OreReferenceValue> valuesByName,
        string oreName)
    {
        OreReferenceValue? value;
        while (!valuesByName.TryGetValue(oreName, out value))
        {
            var separatorIndex = oreName.IndexOf(' ');
            if (separatorIndex < 0 || separatorIndex >= oreName.Length - 1)
            {
                return null;
            }

            oreName = oreName[(separatorIndex + 1)..].TrimStart();
        }

        return value;
    }

    private static void AddOreLookupAliases(
        IDictionary<string, RawOreReferenceValue> target,
        string oreName,
        RawOreReferenceValue value)
    {
        var remaining = oreName.Trim();
        while (true)
        {
            var separatorIndex = remaining.IndexOf(' ');
            if (separatorIndex < 0 || separatorIndex >= remaining.Length - 1)
            {
                return;
            }

            remaining = remaining[(separatorIndex + 1)..].TrimStart();
            target.TryAdd(remaining, value);
        }
    }

    private async Task<bool> TryLoadCachedOreValuesAsync(CancellationToken cancellationToken)
    {
        OreReferenceCachePayload? payload;
        try
        {
            payload = await _settingsService.GetAsync<OreReferenceCachePayload>(MiningOreReferenceCacheSettingsKey, cancellationToken);
        }
        catch
        {
            return false;
        }

        if (payload?.Items is not { Count: > 0 })
        {
            return false;
        }

        var nextRaw = payload.Items
            .Where(x => !string.IsNullOrWhiteSpace(x.OreName))
            .ToDictionary(
                x => x.OreName,
                x => new RawOreReferenceValue(x.VolumeM3, x.UnitsToReprocess, x.ReferenceValue, x.IsDirectPerOreValue),
                StringComparer.OrdinalIgnoreCase);

        if (nextRaw.Count == 0)
        {
            return false;
        }

        var refreshedAtUtc = payload.RefreshedAtUtc;
        var refreshDueUtc = payload.RefreshDueUtc;
        if (refreshDueUtc == default)
        {
            refreshDueUtc = refreshedAtUtc != default
                ? refreshedAtUtc + OreReferenceRefreshInterval
                : DateTime.UtcNow + OreReferenceRefreshInterval;
        }

        lock (_gate)
        {
            _rawOreValuesByName = nextRaw;
            _oreValuesRefreshDueUtc = refreshDueUtc;
            RebuildDerivedOreValues();
        }

        return true;
    }

    private bool OreRefreshCanWait()
    {
        lock (_gate)
        {
            return DateTime.UtcNow < _oreValuesRefreshDueUtc;
        }
    }

    private sealed record RawOreReferenceValue(double VolumeM3, int UnitsToReprocess, decimal ReferenceValue, bool IsDirectPerOreValue);
    private sealed record OreReferenceValue(double VolumeM3, decimal EstimatedIskPerUnit);
    private sealed record GasPriceState(IReadOnlyDictionary<string, OreReferenceValue> ValuesByName, DateTime RefreshDueUtc);
    internal sealed record GasPriceCachePayload(DateTime SourceGeneratedAtUtc, DateTime RefreshedAtUtc, List<GasPriceDto> Items);

    internal sealed class GasPriceDto
    {
        public string Name { get; set; } = string.Empty;
        public double Volume { get; init; }
        public decimal UnitPriceToday { get; init; }
    }

    internal sealed class OreReferenceCachePayload
    {
        public DateTime SourceGeneratedAtUtc { get; init; }
        public DateTime RefreshedAtUtc { get; init; }
        public DateTime RefreshDueUtc { get; init; }
        public List<OreReferenceCacheItem> Items { get; set; } = [];
    }

    internal sealed class OreReferenceCacheItem
    {
        public string OreName { get; set; } = string.Empty;
        public double VolumeM3 { get; init; }
        public int UnitsToReprocess { get; init; }
        public decimal ReferenceValue { get; init; }
        public bool IsDirectPerOreValue { get; init; }
    }

    internal sealed class OreEnvelope<T>
    {
        public DateTime GeneratedAt { get; init; }
        public T? Data { get; init; }
    }

    internal sealed class StandardOreDto
    {
        public string Name { get; set; } = string.Empty;
        public double Volume { get; init; }
        public int UnitsToReprocess { get; init; }
        public double RefinedValueToday { get; init; }
    }

    internal sealed class MoonOreDto
    {
        public string Name { get; set; } = string.Empty;
        public double? Volume { get; init; }
        public int UnitsToReprocess { get; init; }
        public double RefinedValueToday { get; init; }
    }

    internal sealed class IceOreDto
    {
        public string Name { get; set; } = string.Empty;
        public double Volume { get; init; }
        public int UnitsToReprocess { get; init; }
        public double RefinedValueToday { get; init; }
    }

    internal sealed class PrismaticiteDto
    {
        public string OreName { get; set; } = string.Empty;
        public double OreVolume { get; init; }
        public double ExpectedRandomValuePerOre { get; init; }
    }

    private sealed class HistoricalSnapshotCache
    {
        private static readonly TimeSpan ListingLifetime = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan MaxRangeWindow = TimeSpan.FromDays(7);
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Dictionary<string, CachedFileState> _fileStateByPath = new(StringComparer.OrdinalIgnoreCase);
        private List<ListedFile>? _listing;
        private string? _listingDirectory;
        private DateTime _listingExpiresUtc;
        private volatile bool _listingInvalidated;

        public void InvalidateListing() => _listingInvalidated = true;

        private List<ListedFile> GetListing(string directory)
        {
            var now = DateTime.UtcNow;
            if (_listing is not null && !_listingInvalidated && now < _listingExpiresUtc &&
                string.Equals(_listingDirectory, directory, StringComparison.OrdinalIgnoreCase))
            {
                return _listing;
            }

            _listingInvalidated = false;
            var listing = new List<ListedFile>();
            foreach (var info in new DirectoryInfo(directory).EnumerateFiles("*.txt", SearchOption.TopDirectoryOnly))
            {
                if (TryParseFileName(info.Name, out var characterId, out var sessionStartedUtc))
                {
                    listing.Add(new ListedFile(info.FullName, characterId, sessionStartedUtc, info.LastWriteTimeUtc));
                }
            }

            _listing = listing;
            _listingDirectory = directory;
            _listingExpiresUtc = now + ListingLifetime;
            return listing;
        }

        public async Task<IReadOnlyDictionary<int, MiningSessionSnapshot>> ReadAsync(
            string gameLogsDirectory,
            DateTime cutoffUtc,
            CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(gameLogsDirectory);

            var fullPath = Path.GetFullPath(gameLogsDirectory);
            if (!Directory.Exists(fullPath))
            {
                throw new DirectoryNotFoundException($"GameLogs directory was not found: {fullPath}");
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var listing = GetListing(fullPath);
                // The file name and listing rule out old sessions without a stat; files already cached
                // are always re-checked because the listing can lag behind an open writer.
                var relevantFiles = listing
                    .Where(x => x.SessionStartedUtc >= cutoffUtc || x.ListedWriteUtc >= cutoffUtc || _fileStateByPath.ContainsKey(x.Path))
                    .Select(BuildDescriptor)
                    .Where(x => x is not null)
                    .Select(x => x!)
                    .Where(x => x.SessionStartedUtc >= cutoffUtc || x.LastWriteUtc >= cutoffUtc)
                    .OrderBy(x => x.SessionStartedUtc)
                    .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                // Drop parsed files that were deleted or fell outside the longest range (7 days).
                var listed = listing.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var evictBeforeUtc = DateTime.UtcNow - MaxRangeWindow;
                foreach (var cached in _fileStateByPath.Values.ToList())
                {
                    if (!listed.Contains(cached.Path) ||
                        (cached.SessionStartedUtc < evictBeforeUtc && cached.LastWriteUtc < evictBeforeUtc))
                    {
                        _fileStateByPath.Remove(cached.Path);
                    }
                }

                var aggregateByCharacterId = new Dictionary<int, AggregateCharacterState>();
                foreach (var file in relevantFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var state = GetOrParseFile(file, cancellationToken);
                    ApplyFile(state, cutoffUtc, aggregateByCharacterId);
                }

                return aggregateByCharacterId
                    .Select(kvp => new { kvp.Key, Snapshot = BuildSnapshot(kvp.Value) })
                    .Where(x => x.Snapshot is not null)
                    .ToDictionary(x => x.Key, x => x.Snapshot!);
            }
            finally
            {
                _gate.Release();
            }
        }

        private CachedFileState GetOrParseFile(FileDescriptor descriptor, CancellationToken cancellationToken)
        {
            if (_fileStateByPath.TryGetValue(descriptor.Path, out var cached))
            {
                if (cached.LastWriteUtc == descriptor.LastWriteUtc && cached.Length == descriptor.Length)
                {
                    return cached;
                }

                if (descriptor.Length >= cached.ReadOffset)
                {
                    AppendFile(cached, descriptor, cancellationToken);
                    return cached;
                }
            }

            var parsed = ParseFile(descriptor, cancellationToken);
            _fileStateByPath[descriptor.Path] = parsed;
            return parsed;
        }

        private static bool TryParseFileName(string fileName, out int characterId, out DateTime sessionStartedUtc)
        {
            characterId = 0;
            sessionStartedUtc = default;
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var parts = stem.Split('_');
            if (parts.Length != 3 ||
                !DateTime.TryParseExact(
                    $"{parts[0]} {parts[1]}",
                    "yyyyMMdd HHmmss",
                    null,
                    System.Globalization.DateTimeStyles.None,
                    out var parsed) ||
                !int.TryParse(parts[2], out characterId))
            {
                return false;
            }

            sessionStartedUtc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
            return true;
        }

        private static FileDescriptor? BuildDescriptor(ListedFile listed)
        {
            var info = new FileInfo(listed.Path);
            if (!info.Exists)
            {
                return null;
            }

            return new FileDescriptor(
                listed.Path,
                listed.CharacterId,
                listed.SessionStartedUtc,
                info.LastWriteTimeUtc,
                info.Length);
        }

        private static CachedFileState ParseFile(FileDescriptor descriptor, CancellationToken cancellationToken)
        {
            using var stream = new FileStream(descriptor.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);

            string? listener = null;
            string? line;
            var inHeader = false;
            while ((line = reader.ReadLine()) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var normalized = line.TrimStart('\uFEFF').Trim();
                if (normalized.Length == 0)
                {
                    continue;
                }

                if (normalized.StartsWith("------------------------------------------------------------", StringComparison.Ordinal))
                {
                    inHeader = !inHeader;
                    if (!inHeader)
                    {
                        break;
                    }

                    continue;
                }

                if (!inHeader)
                {
                    continue;
                }

                var parsedListener = GameLogMiningParser.TryParseListener(normalized);
                if (!string.IsNullOrWhiteSpace(parsedListener))
                {
                    listener = parsedListener;
                }
            }

            var events = new List<MiningLogEvent>();
            while ((line = reader.ReadLine()) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (GameLogMiningParser.TryParseMiningEvent(line, out var miningEvent))
                {
                    events.Add(miningEvent);
                }
            }

            return new CachedFileState
            {
                Path = descriptor.Path,
                CharacterId = descriptor.CharacterId,
                SessionStartedUtc = descriptor.SessionStartedUtc,
                LastWriteUtc = descriptor.LastWriteUtc,
                Length = descriptor.Length,
                ReadOffset = stream.Position,
                ListenerName = listener,
                Events = events
            };
        }

        private static void AppendFile(CachedFileState cached, FileDescriptor descriptor, CancellationToken cancellationToken)
        {
            using var stream = new FileStream(descriptor.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (cached.ReadOffset > stream.Length)
            {
                throw new IOException("Cached read offset exceeded file length.");
            }

            stream.Position = cached.ReadOffset;
            using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true, leaveOpen: true);

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (GameLogMiningParser.TryParseMiningEvent(line, out var miningEvent))
                {
                    cached.Events.Add(miningEvent);
                }
            }

            cached.LastWriteUtc = descriptor.LastWriteUtc;
            cached.Length = descriptor.Length;
            cached.ReadOffset = stream.Position;
        }

        private static void ApplyFile(
            CachedFileState state,
            DateTime cutoffUtc,
            Dictionary<int, AggregateCharacterState> aggregateByCharacterId)
        {
            if (!aggregateByCharacterId.TryGetValue(state.CharacterId, out var aggregate))
            {
                aggregate = new AggregateCharacterState
                {
                    CharacterId = state.CharacterId,
                    CharacterName = string.IsNullOrWhiteSpace(state.ListenerName) ? $"Character {state.CharacterId}" : state.ListenerName,
                    SessionStartedUtc = state.SessionStartedUtc,
                    FirstActivityUtc = default,
                    LastActivityUtc = state.SessionStartedUtc,
                    SourceFilePath = state.Path
                };
                aggregateByCharacterId[state.CharacterId] = aggregate;
            }
            else if (state.SessionStartedUtc < aggregate.SessionStartedUtc)
            {
                aggregate.SessionStartedUtc = state.SessionStartedUtc;
            }

            if (!string.IsNullOrWhiteSpace(state.ListenerName))
            {
                aggregate.CharacterName = state.ListenerName;
            }

            var currentEfficiencyPercent = aggregate.CurrentEfficiencyPercent;
            string? lastRegularOreName = null;
            foreach (var miningEvent in state.Events)
            {
                if (miningEvent.Kind == MiningLogEventKind.SiteEfficiencyChanged)
                {
                    currentEfficiencyPercent = miningEvent.EfficiencyPercent;
                }

                if (miningEvent.Kind == MiningLogEventKind.Yield && !miningEvent.IsCriticalBonus)
                {
                    lastRegularOreName = miningEvent.OreName;
                }

                var oreName = miningEvent.OreName.Length > 0 ? miningEvent.OreName : lastRegularOreName;
                if (miningEvent.TimestampUtc < cutoffUtc ||
                    (miningEvent.Kind == MiningLogEventKind.Residue && oreName is null))
                {
                    continue;
                }

                aggregate.LastActivityUtc = miningEvent.TimestampUtc > aggregate.LastActivityUtc
                    ? miningEvent.TimestampUtc
                    : aggregate.LastActivityUtc;
                if (aggregate.FirstActivityUtc == default || miningEvent.TimestampUtc < aggregate.FirstActivityUtc)
                {
                    aggregate.FirstActivityUtc = miningEvent.TimestampUtc;
                }

                switch (miningEvent.Kind)
                {
                    case MiningLogEventKind.Yield:
                        var yieldOre = GetOrCreateOre(aggregate, miningEvent.OreName);
                        if (miningEvent.IsCriticalBonus)
                        {
                            yieldOre.BonusUnits += miningEvent.Units;
                        }
                        else
                        {
                            yieldOre.MinedUnits += miningEvent.Units;
                        }

                        yieldOre.LastMinedUtc = miningEvent.TimestampUtc;
                        if (currentEfficiencyPercent is { } yieldEfficiency)
                        {
                            yieldOre.LastKnownEfficiencyPercent = yieldEfficiency;
                        }
                        break;
                    case MiningLogEventKind.Residue:
                        var residueOre = GetOrCreateOre(aggregate, oreName!);
                        residueOre.WasteUnits += miningEvent.Units;
                        break;
                    case MiningLogEventKind.SiteEfficiencyChanged:
                        aggregate.CurrentEfficiencyPercent = currentEfficiencyPercent;
                        break;
                }
            }
        }

        private static AggregateOreState GetOrCreateOre(AggregateCharacterState aggregate, string oreName)
        {
            if (!aggregate.OresByName.TryGetValue(oreName, out var ore))
            {
                ore = new AggregateOreState { OreName = oreName };
                aggregate.OresByName[oreName] = ore;
            }

            return ore;
        }

        private static MiningSessionSnapshot? BuildSnapshot(AggregateCharacterState aggregate)
        {
            var ores = aggregate.OresByName.Values
                .Where(x => x.MinedUnits > 0 || x.BonusUnits > 0 || x.WasteUnits > 0)
                .OrderByDescending(x => x.MinedUnits + x.BonusUnits)
                .Select(x => new MiningOreTotals
                {
                    OreName = x.OreName,
                    MinedUnits = x.MinedUnits,
                    BonusUnits = x.BonusUnits,
                    WasteUnits = x.WasteUnits,
                    LastMinedUtc = x.LastMinedUtc,
                    LastKnownEfficiencyPercent = x.LastKnownEfficiencyPercent
                })
                .ToList();

            if (ores.Count == 0)
            {
                return null;
            }

            return new MiningSessionSnapshot
            {
                CharacterId = aggregate.CharacterId,
                CharacterName = aggregate.CharacterName,
                SessionStartedUtc = aggregate.SessionStartedUtc,
                FirstActivityUtc = aggregate.FirstActivityUtc == default ? aggregate.SessionStartedUtc : aggregate.FirstActivityUtc,
                LastActivityUtc = aggregate.LastActivityUtc,
                SourceFilePath = aggregate.SourceFilePath,
                CurrentEfficiencyPercent = aggregate.CurrentEfficiencyPercent,
                Ores = ores
            };
        }

        private sealed record ListedFile(string Path, int CharacterId, DateTime SessionStartedUtc, DateTime ListedWriteUtc);

        private sealed record FileDescriptor(string Path, int CharacterId, DateTime SessionStartedUtc, DateTime LastWriteUtc, long Length);

        private sealed class CachedFileState
        {
            public required string Path { get; init; }
            public required int CharacterId { get; init; }
            public required DateTime SessionStartedUtc { get; init; }
            public required DateTime LastWriteUtc { get; set; }
            public required long Length { get; set; }
            public required long ReadOffset { get; set; }
            public string? ListenerName { get; init; }
            public required List<MiningLogEvent> Events { get; init; }
        }

        private sealed class AggregateCharacterState
        {
            public required int CharacterId { get; init; }
            public string CharacterName { get; set; } = string.Empty;
            public required DateTime SessionStartedUtc { get; set; }
            public required DateTime FirstActivityUtc { get; set; }
            public required DateTime LastActivityUtc { get; set; }
            public required string SourceFilePath { get; set; }
            public int? CurrentEfficiencyPercent { get; set; }
            public Dictionary<string, AggregateOreState> OresByName { get; } = new(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class AggregateOreState
        {
            public string OreName { get; init; } = string.Empty;
            public long MinedUnits { get; set; }
            public long BonusUnits { get; set; }
            public long WasteUnits { get; set; }
            public DateTime LastMinedUtc { get; set; }
            public int? LastKnownEfficiencyPercent { get; set; }
        }
    }
}
