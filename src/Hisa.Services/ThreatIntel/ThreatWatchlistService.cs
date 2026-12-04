using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Microsoft.Extensions.Logging;

namespace Hisa.Services.ThreatIntel;

/// <summary>Stores the hand-made watchlist in settings and matches pilots against it by id or name.</summary>
public sealed class ThreatWatchlistService : IThreatWatchlist
{
    public const string SettingsKey = "ThreatIntel.Watchlist";
    private readonly ISettingsService _settings;
    private readonly IEveCharacterResolver? _resolver;
    private readonly ILogger<ThreatWatchlistService>? _logger;
    private readonly object _gate = new();
    private IReadOnlyList<ThreatWatchEntry> _entries = [];
    private Dictionary<string, ThreatWatchEntry> _byName = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<long, ThreatWatchEntry> _byId = [];
    private int _loaded;

    public ThreatWatchlistService(ISettingsService settings, IEveCharacterResolver? resolver = null, ILogger<ThreatWatchlistService>? logger = null)
    {
        _settings = settings;
        _resolver = resolver;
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
            .GroupBy(e => e.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var e = g.Last();
                return new ThreatWatchEntry { Name = g.Key, CharacterId = e.CharacterId, Label = e.Label.Trim(), Note = e.Note.Trim(), Mode = e.Mode };
            })
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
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
            _byName = entries.GroupBy(e => e.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            _byId = entries.Where(e => e.CharacterId is not null).GroupBy(e => e.CharacterId!.Value)
                .ToDictionary(g => g.Key, g => g.Last());
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task ResolveMissingIdsAsync(CancellationToken cancellationToken)
    {
        if (_resolver is null) return;
        var changed = false;
        foreach (var entry in Entries.Where(e => e.CharacterId is null).ToList())
        {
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

        if (changed)
        {
            await _settings.SetAsync(SettingsKey, Entries.ToList(), cancellationToken);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
