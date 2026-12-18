using Hisa.Data.Database;
using Microsoft.Extensions.Logging;

namespace Hisa.Services.ThreatIntel;

/// <summary>Ship type → group id and name, from the SDE (categoryID 6). Loaded once, lazily.</summary>
public sealed class ShipTypeCatalog
{
    private readonly ISdeDatabase _sde;
    private readonly ILogger<ShipTypeCatalog> _logger;
    private readonly Lazy<(Dictionary<int, int> Groups, Dictionary<int, string> Names)> _maps;

    public ShipTypeCatalog(ISdeDatabase sde, ILogger<ShipTypeCatalog> logger)
    {
        _sde = sde;
        _logger = logger;
        _maps = new Lazy<(Dictionary<int, int>, Dictionary<int, string>)>(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>For tests: a catalog built from an explicit map.</summary>
    internal ShipTypeCatalog(IReadOnlyDictionary<int, int> groups, IReadOnlyDictionary<int, string>? names = null)
    {
        _sde = null!;
        _logger = null!;
        var g = new Dictionary<int, int>(groups);
        var n = names is null ? new Dictionary<int, string>() : new Dictionary<int, string>(names);
        _maps = new Lazy<(Dictionary<int, int>, Dictionary<int, string>)>(() => (g, n));
    }

    public int? GroupOf(long typeId) =>
        typeId is > 0 and <= int.MaxValue && _maps.Value.Groups.TryGetValue((int)typeId, out var group) ? group : null;

    public string? NameOf(int typeId) => _maps.Value.Names.TryGetValue(typeId, out var name) ? name : null;

    private (Dictionary<int, int>, Dictionary<int, string>) Load()
    {
        var groups = new Dictionary<int, int>();
        var names = new Dictionary<int, string>();
        try
        {
            using var connection = _sde.CreateConnection();
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT t.typeID, t.groupID, t.typeName
                FROM invTypes t INNER JOIN invGroups g ON g.groupID = t.groupID
                WHERE g.categoryID = 6
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var typeId = reader.GetInt32(0);
                groups[typeId] = reader.GetInt32(1);
                if (!reader.IsDBNull(2)) names[typeId] = reader.GetString(2);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load ship groups from the SDE; threat classification will be limited.");
        }

        return (groups, names);
    }
}
