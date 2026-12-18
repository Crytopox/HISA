using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Microsoft.Extensions.Logging;

namespace Hisa.Services.ThreatIntel;

/// <summary>
/// Stores the hand-made watchlist in settings. Pilots match by id or name; corporations by id, or by ticker once a
/// hostile from that corporation has been seen and its ticker looked up.
/// </summary>
public sealed class ThreatWatchlistService : IThreatWatchlist
{
    public const string SettingsKey = "ThreatIntel.Watchlist";
    /// <summary>Longest EVE corporation ticker; shorter unresolved corp names are treated as tickers.</summary>
    internal const int MaxTickerLength = 5;
    private readonly ISettingsService _settings;
    private readonly IEveCharacterResolver? _resolver;
    private readonly IEveCorporationResolver? _corporations;
    private readonly ILogger<ThreatWatchlistService>? _logger;
    private readonly object _gate = new();
    private IReadOnlyList<ThreatWatchEntry> _entries = [];
    private Dictionary<string, ThreatWatchEntry> _byName = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<long, ThreatWatchEntry> _byId = [];
    private Dictionary<long, ThreatWatchEntry> _byCorporationId = [];
    private List<ThreatWatchEntry> _unresolvedCorporations = [];
    private readonly HashSet<long> _tickerLookups = [];
    private int _loaded;

    public ThreatWatchlistService(ISettingsService settings, IEveCharacterResolver? resolver = null, ILogger<ThreatWatchlistService>? logger = null,
        IEveCorporationResolver? corporations = null)
    {
        _settings = settings;
        _resolver = resolver;
        _corporations = corporations;
        _logger = logger;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<ThreatWatchEntry> Entries
    {
        get { lock (_gate) return _entries; }
    }

    public ThreatWatchEntry? Find(string? name, long? characterId)
    {
        lock (_gate)
        {
            if (characterId is { } id && _byId.TryGetValue(id, out var byId)) return byId;
            if (!string.IsNullOrWhiteSpace(name) && _byName.TryGetValue(name.Trim(), out var byName)
                && (byName.CharacterId is null || characterId is null || byName.CharacterId == characterId))
            {
                return byName;
            }

            return null;
        }
    }

    public ThreatWatchEntry? FindCorporation(long? corporationId)
    {
        if (corporationId is not { } corpId || corpId <= 0) return null;
        ThreatWatchEntry? match = null;
        lock (_gate)
        {
            if (_byCorporationId.TryGetValue(corpId, out var known)) return known;
            if (_unresolvedCorporations.Count == 0) return null;
        }

        var ticker = _corporations?.GetCachedTicker(corpId);
        if (ticker is null)
        {
            WarmTicker(corpId);
            return null;
        }

        lock (_gate)
        {
            match = _unresolvedCorporations.FirstOrDefault(e => string.Equals(e.Ticker ?? e.Name, ticker, StringComparison.OrdinalIgnoreCase));
            if (match is null) return null;
            match.CorporationId = corpId;
            match.Ticker = ticker;
            _byCorporationId[corpId] = match;
            _unresolvedCorporations.Remove(match);
        }

        _ = _settings.SetAsync(SettingsKey, Entries.ToList());
        return match;
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _loaded, 1) == 1) return;
        var stored = await _settings.GetAsync<List<ThreatWatchEntry>>(SettingsKey, cancellationToken) ?? [];
        Apply(stored);
        _ = ResolveMissingIdsAsync(cancellationToken);
    }

    public async Task SaveAsync(IReadOnlyList<ThreatWatchEntry> entries, CancellationToken cancellationToken = default)
    {
        var cleaned = entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Name))
            .GroupBy(e => (e.Kind, Name: e.Name.Trim().ToUpperInvariant()))
            .Select(g =>
            {
                var e = g.Last();
                return new ThreatWatchEntry
                {
                    Name = e.Name.Trim(), Kind = e.Kind, CharacterId = e.CharacterId, CorporationId = e.CorporationId, Ticker = e.Ticker,
                    Label = e.Label.Trim(), Note = e.Note.Trim(), Mode = e.Mode
                };
            })
            .OrderBy(e => e.Kind)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Interlocked.Exchange(ref _loaded, 1);
        Apply(cleaned);
        await _settings.SetAsync(SettingsKey, cleaned, cancellationToken);
        _ = ResolveMissingIdsAsync(CancellationToken.None);
    }

    public void LearnCharacterId(string name, long characterId)
    {
        ThreatWatchEntry? entry;
        lock (_gate)
        {
            if (!_byName.TryGetValue(name, out entry) || entry.CharacterId is not null) return;
            entry.CharacterId = characterId;
            _byId[characterId] = entry;
        }

        _ = _settings.SetAsync(SettingsKey, Entries.ToList());
    }

    private void Apply(IReadOnlyList<ThreatWatchEntry> entries)
    {
        lock (_gate)
        {
            _entries = entries;
            var pilots = entries.Where(e => !e.IsCorporation).ToList();
            _byName = pilots.GroupBy(e => e.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            _byId = pilots.Where(e => e.CharacterId is not null).GroupBy(e => e.CharacterId!.Value)
                .ToDictionary(g => g.Key, g => g.Last());
            var corps = entries.Where(e => e.IsCorporation).ToList();
            _byCorporationId = corps.Where(e => e.CorporationId is not null).GroupBy(e => e.CorporationId!.Value)
                .ToDictionary(g => g.Key, g => g.Last());
            _unresolvedCorporations = corps.Where(e => e.CorporationId is null).ToList();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void WarmTicker(long corporationId)
    {
        if (_corporations is null) return;
        lock (_tickerLookups)
        {
            if (!_tickerLookups.Add(corporationId)) return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _corporations.GetTickerAsync(corporationId);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Failed to look up corporation ticker {Id}.", corporationId);
            }
            finally
            {
                lock (_tickerLookups) _tickerLookups.Remove(corporationId);
            }
        });
    }

    private async Task ResolveMissingIdsAsync(CancellationToken cancellationToken)
    {
        var changed = false;
        foreach (var entry in Entries.Where(e => !e.IsCorporation && e.CharacterId is null).ToList())
        {
            if (_resolver is null) break;
            try
            {
                if (await _resolver.ResolveIdByNameAsync(entry.Name, cancellationToken) is { } id)
                {
                    lock (_gate)
                    {
                        entry.CharacterId = id;
                        _byId[id] = entry;
                    }

                    changed = true;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogDebug(ex, "Failed to resolve watchlist pilot {Name}.", entry.Name);
            }
        }

        foreach (var entry in Entries.Where(e => e.IsCorporation && e.CorporationId is null).ToList())
        {
            if (_corporations is null) break;
            try
            {
                if (await _corporations.ResolveIdByNameAsync(entry.Name, cancellationToken) is { } corpId)
                {
                    var ticker = await _corporations.GetTickerAsync(corpId, cancellationToken);
                    lock (_gate)
                    {
                        entry.CorporationId = corpId;
                        entry.Ticker = ticker ?? entry.Ticker;
                        _byCorporationId[corpId] = entry;
                        _unresolvedCorporations.Remove(entry);
                    }

                    changed = true;
                }
                else if (entry.Name.Trim().Length <= MaxTickerLength && entry.Ticker is null)
                {
                    // Not a full corporation name: match it as a ticker once a member is seen.
                    lock (_gate) entry.Ticker = entry.Name.Trim();
                    changed = true;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogDebug(ex, "Failed to resolve watchlist corporation {Name}.", entry.Name);
            }
        }

        if (changed)
        {
            await _settings.SetAsync(SettingsKey, Entries.ToList(), cancellationToken);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
