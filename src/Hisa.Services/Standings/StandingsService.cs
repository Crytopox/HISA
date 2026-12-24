using Hisa.Core.Json;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.Standings;
using Hisa.Esi.Clients;
using Microsoft.Extensions.Logging;

namespace Hisa.Services.Standings;

/// <summary>
/// Holds the user's alliance (Preferences), the coalition data (bundled seed, replaceable by a newer set), and a
/// local directory of every alliance built from public ESI (<c>/alliances/</c> + <c>/universe/names/</c>).
/// </summary>
public sealed class StandingsService : IStandingsService
{
    public const string SettingsKey = "Standings";
    public const string CoalitionDataSettingsKey = "Standings.Coalitions";
    public const string DirectorySettingsKey = "Standings.AllianceDirectory";
    private const string SeedResourceName = "Hisa.Services.Standings.coalitions.seed.json";
    private static readonly TimeSpan DirectoryMaxAge = TimeSpan.FromDays(7);
    private const int NamesBatchSize = 1000;

    private readonly ISettingsService _settings;
    private readonly IHttpClientFactory? _httpFactory;
    private readonly ILogger<StandingsService>? _logger;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly SemaphoreSlim _directoryGate = new(1, 1);
    private readonly ConcurrentDictionary<long, AllianceInfo> _directory = new();
    private readonly ConcurrentDictionary<long, DateTimeOffset> _tickerFailedUntil = new();
    private StandingsSettings _standingsSettings = new();
    private CoalitionDataSet _data = new();
    private volatile StandingsIndex _current = StandingsIndex.Empty;
    private bool _loaded;

    public StandingsService(ISettingsService settings, IHttpClientFactory? httpFactory = null, ILogger<StandingsService>? logger = null)
    {
        _settings = settings;
        _httpFactory = httpFactory;
        _logger = logger;
        _data = LoadSeed();
        _current = new StandingsIndex(_data, null);
    }

    public event EventHandler? Changed;

    public StandingsIndex Current => _current;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            if (_loaded) return;
            _standingsSettings = await _settings.GetAsync<StandingsSettings>(SettingsKey, cancellationToken) ?? new StandingsSettings();
            // A stored set (from the update endpoint) wins only when newer than the bundled seed.
            var stored = await _settings.GetAsync<CoalitionDataSet>(CoalitionDataSettingsKey, cancellationToken);
            if (stored is not null && IsNewer(stored, _data)) _data = stored;

            var directory = await _settings.GetAsync<StoredDirectory>(DirectorySettingsKey, cancellationToken);
            if (directory?.Alliances is { } alliances)
            {
                foreach (var alliance in alliances.Where(a => a.Id > 0)) _directory[alliance.Id] = alliance;
                _directoryFetchedUtc = directory.FetchedUtc;
            }

            _loaded = true;
            Rebuild();
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private DateTimeOffset _directoryFetchedUtc = DateTimeOffset.MinValue;

    public async Task SetOwnAllianceAsync(AllianceInfo? alliance, CancellationToken cancellationToken = default)
    {
        await LoadAsync(cancellationToken);
        _standingsSettings = _standingsSettings with { OwnAlliance = alliance is { Id: > 0 } ? alliance : null };
        await _settings.SetAsync(SettingsKey, _standingsSettings, cancellationToken);
        if (alliance is { Id: > 0 }) _directory[alliance.Id] = alliance;
        Rebuild();
    }

    public async Task<bool> ApplyCoalitionDataAsync(CoalitionDataSet data, CancellationToken cancellationToken = default)
    {
        await LoadAsync(cancellationToken);
        if (!IsNewer(data, _data)) return false;
        _data = data;
        await _settings.SetAsync(CoalitionDataSettingsKey, data, cancellationToken);
        Rebuild();
        return true;
    }

    public AllianceInfo? FindAlliance(long allianceId)
    {
        if (allianceId <= 0) return null;
        var known = _current.KnownAlliance(allianceId);
        if (known is { Ticker.Length: > 0 }) return known;
        return _directory.TryGetValue(allianceId, out var fromDirectory) ? fromDirectory : known;
    }

    public IReadOnlyList<AllianceInfo> SearchAlliances(string text, int max = 20)
    {
        var query = text?.Trim() ?? string.Empty;
        if (query.Length == 0) return [];
        var pool = new Dictionary<long, AllianceInfo>(_directory);
        foreach (var coalition in _current.Data.Coalitions)
        {
            foreach (var alliance in coalition.Alliances.Where(a => a.Id > 0)) pool[alliance.Id] = alliance;
        }

        return pool.Values
            .Select(a => (Alliance: a, Rank: Rank(a, query)))
            .Where(x => x.Rank < int.MaxValue)
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Alliance.Name, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, max))
            .Select(x => x.Alliance)
            .ToList();
    }

    internal static int Rank(AllianceInfo alliance, string query)
    {
        if (string.Equals(alliance.Ticker, query, StringComparison.OrdinalIgnoreCase)) return 0;
        if (string.Equals(alliance.Name, query, StringComparison.OrdinalIgnoreCase)) return 1;
        if (alliance.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 2;
        if (alliance.Ticker?.StartsWith(query, StringComparison.OrdinalIgnoreCase) == true) return 3;
        if (alliance.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return 4;
        return int.MaxValue;
    }

    public async Task EnsureAllianceDirectoryAsync(CancellationToken cancellationToken = default)
    {
        await LoadAsync(cancellationToken);
        if (_httpFactory is null || (_directory.Count > 0 && DateTimeOffset.UtcNow - _directoryFetchedUtc < DirectoryMaxAge)) return;
        await _directoryGate.WaitAsync(cancellationToken);
        try
        {
            if (_directory.Count > 0 && DateTimeOffset.UtcNow - _directoryFetchedUtc < DirectoryMaxAge) return;
            var http = _httpFactory.CreateClient(EveCharacterResolver.ClientName);
            var ids = await http.GetFromJsonAsync("https://esi.evetech.net/alliances/", ServicesJson.Web.Int64Array, cancellationToken) ?? [];
            if (ids.Length == 0) return;

            var fetched = new List<AllianceInfo>(ids.Length);
            foreach (var batch in ids.Chunk(NamesBatchSize))
            {
                // A sized body: ESI refuses the chunked upload PostAsJsonAsync would send.
                using var content = new StringContent(JsonSerializer.Serialize(batch, CoreJson.Default.Int64Array), System.Text.Encoding.UTF8, "application/json");
                using var response = await http.PostAsync("https://esi.evetech.net/universe/names/", content, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    _logger?.LogWarning("Alliance directory: /universe/names returned {Status}.", (int)response.StatusCode);
                    return;
                }

                var names = await response.Content.ReadFromJsonAsync(ServicesJson.Web.NameDtoArray, cancellationToken) ?? [];
                foreach (var name in names.Where(n => n.Category == "alliance" && n.Id > 0 && !string.IsNullOrWhiteSpace(n.Name)))
                {
                    // Keep tickers learned earlier: /universe/names doesn't return them.
                    var ticker = _directory.TryGetValue(name.Id, out var existing) ? existing.Ticker : null;
                    fetched.Add(new AllianceInfo { Id = name.Id, Name = name.Name!, Ticker = ticker });
                }
            }

            foreach (var alliance in fetched) _directory[alliance.Id] = alliance;
            _directoryFetchedUtc = DateTimeOffset.UtcNow;
            await SaveDirectoryAsync(cancellationToken);
            _logger?.LogInformation("Alliance directory refreshed: {Count} alliances.", fetched.Count);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
                                   || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning(ex, "Alliance directory refresh failed.");
        }
        finally
        {
            _directoryGate.Release();
        }
    }

    public async Task<AllianceInfo?> ResolveAllianceAsync(long allianceId, CancellationToken cancellationToken = default)
    {
        var known = FindAlliance(allianceId);
        if (known is { Ticker.Length: > 0 } || allianceId <= 0 || _httpFactory is null) return known;
        if (_tickerFailedUntil.TryGetValue(allianceId, out var until) && until > DateTimeOffset.UtcNow) return known;
        try
        {
            var http = _httpFactory.CreateClient(EveCharacterResolver.ClientName);
            var dto = await http.GetFromJsonAsync(
                $"https://esi.evetech.net/alliances/{allianceId.ToString(CultureInfo.InvariantCulture)}/", ServicesJson.Web.AllianceDto, cancellationToken);
            if (dto?.Name is not { Length: > 0 } name) return known;
            var resolved = new AllianceInfo { Id = allianceId, Name = name, Ticker = dto.Ticker };
            _directory[allianceId] = resolved;
            await SaveDirectoryAsync(cancellationToken);
            return resolved;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
                                   || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _tickerFailedUntil[allianceId] = DateTimeOffset.UtcNow.AddMinutes(10);
            _logger?.LogDebug(ex, "Alliance lookup failed for {Id}.", allianceId);
            return known;
        }
    }

    private Task SaveDirectoryAsync(CancellationToken cancellationToken) =>
        _settings.SetAsync(DirectorySettingsKey, new StoredDirectory
        {
            FetchedUtc = _directoryFetchedUtc,
            Alliances = _directory.Values.OrderBy(a => a.Id).ToList()
        }, cancellationToken);

    private void Rebuild()
    {
        _current = new StandingsIndex(_data, _standingsSettings.OwnAlliance);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal static bool IsNewer(CoalitionDataSet candidate, CoalitionDataSet current) =>
        string.CompareOrdinal(candidate.Updated ?? string.Empty, current.Updated ?? string.Empty) > 0;

    internal static CoalitionDataSet LoadSeed()
    {
        using var stream = typeof(StandingsService).Assembly.GetManifestResourceStream(SeedResourceName);
        if (stream is null) return new CoalitionDataSet();
        return JsonSerializer.Deserialize(stream, CoreJson.Default.CoalitionDataSet) ?? new CoalitionDataSet();
    }

    internal sealed record StoredDirectory
    {
        public DateTimeOffset FetchedUtc { get; init; }
        public List<AllianceInfo> Alliances { get; set; } = [];
    }

    internal sealed record NameDto
    {
        [JsonPropertyName("id")] public long Id { get; init; }
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("category")] public string? Category { get; init; }
    }

    internal sealed record AllianceDto
    {
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("ticker")] public string? Ticker { get; init; }
    }
}
