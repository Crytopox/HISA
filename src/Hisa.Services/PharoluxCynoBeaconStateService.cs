using System.Text.RegularExpressions;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Data.Database;

namespace Hisa.Services;

public sealed class PharoluxCynoBeaconStateService : IPharoluxCynoBeaconStateService
{
    private const string DataSettingsKey = "Map.PharoluxCynoBeacons";
    private static readonly Regex MarkdownLinkRegex = new(
        @"\[[^\]]*\]\([^)]*\)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex UrlRegex = new(
        @"https?://\S+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex MultiColumnRegex = new(
        @"\t+|\s{2,}",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex CodeNameRegex = new(
        @"^[A-Z0-9][A-Z0-9-]{0,11}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex WordRegex = new(
        @"^[A-Z0-9][A-Za-z0-9'-]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly HashSet<string> RejectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Notes", "Station", "Offline", "Yes", "No",
        "The", "Of", "A", "An", "Is", "To", "And", "For", "With", "From", "This", "That"
    };

    private readonly ISettingsService _settingsService;
    private readonly ISdeDatabase _sdeDatabase;
    private readonly SemaphoreSlim _sync = new(1, 1);
    private HashSet<int> _currentIds = [];

    public PharoluxCynoBeaconStateService(ISettingsService settingsService, ISdeDatabase sdeDatabase)
    {
        _settingsService = settingsService;
        _sdeDatabase = sdeDatabase;
    }

    public event EventHandler? SnapshotUpdated;

    public IReadOnlySet<int> CurrentSystemIds => _currentIds;

    public async Task<IReadOnlyList<PharoluxCynoSystemRecord>> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        int[] ids;
        await _sync.WaitAsync(cancellationToken);
        try
        {
            ids = _currentIds.ToArray();
        }
        finally
        {
            _sync.Release();
        }

        if (ids.Length == 0)
        {
            return [];
        }

        var nameById = await ResolveSystemNamesAsync(ids, cancellationToken);
        return ids
            .Select(id => new PharoluxCynoSystemRecord
            {
                SolarSystemId = id,
                SolarSystemName = nameById.TryGetValue(id, out var name) ? name : id.ToString()
            })
            .OrderBy(x => x.SolarSystemName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _sync.WaitAsync(cancellationToken);
        try
        {
            var stored = await _settingsService.GetAsync<List<int>>(DataSettingsKey, cancellationToken);
            _currentIds = stored is null ? [] : stored.ToHashSet();
        }
        finally
        {
            _sync.Release();
        }
    }

    public async Task<PharoluxCynoImportResult> ImportFromTextAsync(string rawText, SovImportMode mode, CancellationToken cancellationToken = default)
    {
        var names = ParseInput(rawText);
        var nameToId = await ResolveSystemIdsAsync(names, cancellationToken);
        var resolved = new HashSet<int>();
        var unrecognized = 0;
        foreach (var name in names)
        {
            if (nameToId.TryGetValue(name, out var id))
            {
                resolved.Add(id);
            }
            else
            {
                unrecognized++;
            }
        }

        int total;
        await _sync.WaitAsync(cancellationToken);
        try
        {
            var merged = mode == SovImportMode.Replace
                ? resolved
                : new HashSet<int>(_currentIds);
            if (mode != SovImportMode.Replace)
            {
                merged.UnionWith(resolved);
            }

            _currentIds = merged;
            total = _currentIds.Count;
            await SaveAsync(cancellationToken);
        }
        finally
        {
            _sync.Release();
        }

        SnapshotUpdated?.Invoke(this, EventArgs.Empty);
        return new PharoluxCynoImportResult
        {
            ParsedSystems = resolved.Count,
            UnrecognizedNames = unrecognized,
            TotalSystemsAfterImport = total
        };
    }

    public async Task<bool> AddSystemAsync(string systemName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(systemName))
        {
            return false;
        }

        var nameToId = await ResolveSystemIdsAsync([systemName.Trim()], cancellationToken);
        if (!nameToId.TryGetValue(systemName.Trim(), out var systemId))
        {
            return false;
        }

        await _sync.WaitAsync(cancellationToken);
        try
        {
            var next = _currentIds.ToHashSet();
            if (!next.Add(systemId))
            {
                return true;
            }

            _currentIds = next;
            await SaveAsync(cancellationToken);
        }
        finally
        {
            _sync.Release();
        }

        SnapshotUpdated?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public async Task<bool> RemoveSystemAsync(string systemName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(systemName))
        {
            return false;
        }

        var nameToId = await ResolveSystemIdsAsync([systemName.Trim()], cancellationToken);
        if (!nameToId.TryGetValue(systemName.Trim(), out var systemId))
        {
            return false;
        }

        await _sync.WaitAsync(cancellationToken);
        try
        {
            if (!_currentIds.Contains(systemId))
            {
                return false;
            }

            var next = _currentIds.ToHashSet();
            next.Remove(systemId);
            _currentIds = next;
            await SaveAsync(cancellationToken);
        }
        finally
        {
            _sync.Release();
        }

        SnapshotUpdated?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal static IReadOnlyList<string> ParseInput(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in rawText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var name in ExtractCandidates(rawLine))
            {
                if (seen.Add(name))
                {
                    result.Add(name);
                }
            }
        }

        return result;
    }

    private static IEnumerable<string> ExtractCandidates(string rawLine)
    {
        var line = UrlRegex.Replace(MarkdownLinkRegex.Replace(rawLine, " "), " ");
        line = line.Trim().TrimStart('-', '*', '•', '–', '—').Trim();
        if (line.Length == 0 || line.IndexOfAny(['!', '?', ';', '(', ')', '[', ']', ':', '/']) >= 0)
        {
            yield break;
        }

        IEnumerable<string> pieces;
        if (line.Contains('\t') || line.Contains("  ", StringComparison.Ordinal))
        {
            pieces = [MultiColumnRegex.Split(line)[0].Trim()];
        }
        else if (line.Contains(','))
        {
            pieces = line.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        else
        {
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            pieces = words.Length > 1 && words.Skip(1).All(IsYesNo)
                ? [words[0]]
                : [line];
        }

        foreach (var piece in pieces)
        {
            var name = piece.Trim().Trim('\'', '"', '`', '.');
            if (IsSystemNameCandidate(name))
            {
                yield return name;
            }
        }
    }

    private static bool IsYesNo(string token) =>
        token.Equals("Yes", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("No", StringComparison.OrdinalIgnoreCase);

    private static bool IsSystemNameCandidate(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 24 || RejectedNames.Contains(name))
        {
            return false;
        }

        if (!name.Contains(' '))
        {
            return CodeNameRegex.IsMatch(name) || WordRegex.IsMatch(name);
        }

        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.Length is >= 2 and <= 3 &&
               words.All(word => WordRegex.IsMatch(word) && !RejectedNames.Contains(word));
    }

    private async Task<Dictionary<string, int>> ResolveSystemIdsAsync(IEnumerable<string> names, CancellationToken cancellationToken)
    {
        var list = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0)
        {
            return [];
        }

        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        const int chunkSize = 200;
        for (var offset = 0; offset < list.Count; offset += chunkSize)
        {
            var chunk = list.Skip(offset).Take(chunkSize).ToList();
            var cmd = connection.CreateCommand();
            var parameters = new List<string>(chunk.Count);
            for (var i = 0; i < chunk.Count; i++)
            {
                var p = $"$n{i}";
                parameters.Add(p);
                cmd.Parameters.AddWithValue(p, chunk[i]);
            }

            cmd.CommandText = $"""
                SELECT solarSystemID, solarSystemName
                FROM mapSolarSystems
                WHERE solarSystemName COLLATE NOCASE IN ({string.Join(", ", parameters)});
                """;

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                result[reader.GetString(1)] = reader.GetInt32(0);
            }
        }

        return result;
    }

    private async Task<Dictionary<int, string>> ResolveSystemNamesAsync(IEnumerable<int> ids, CancellationToken cancellationToken)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0)
        {
            return [];
        }

        await using var connection = _sdeDatabase.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var result = new Dictionary<int, string>();
        const int chunkSize = 300;
        for (var offset = 0; offset < list.Count; offset += chunkSize)
        {
            var chunk = list.Skip(offset).Take(chunkSize).ToList();
            var cmd = connection.CreateCommand();
            var parameters = new List<string>(chunk.Count);
            for (var i = 0; i < chunk.Count; i++)
            {
                var p = $"$id{i}";
                parameters.Add(p);
                cmd.Parameters.AddWithValue(p, chunk[i]);
            }

            cmd.CommandText = $"""
                SELECT solarSystemID, solarSystemName
                FROM mapSolarSystems
                WHERE solarSystemID IN ({string.Join(", ", parameters)});
                """;

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                result[reader.GetInt32(0)] = reader.GetString(1);
            }
        }

        return result;
    }

    private Task SaveAsync(CancellationToken cancellationToken)
    {
        return _settingsService.SetAsync(DataSettingsKey, _currentIds.OrderBy(id => id).ToList(), cancellationToken);
    }
}
