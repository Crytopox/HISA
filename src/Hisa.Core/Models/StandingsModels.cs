using System.Text.Json.Serialization;

namespace Hisa.Core.Models;

/// <summary>How an alliance stands relative to the user's own alliance.</summary>
public enum StandingRelation
{
    Neutral = 0,
    Own = 1,
    Coalition = 2
}

/// <summary>An alliance as HISA knows it: id plus, when known, name and ticker.</summary>
public sealed record AllianceInfo
{
    [JsonPropertyName("id")] public long Id { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("ticker")] public string? Ticker { get; init; }

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Ticker) ? Name : $"[{Ticker}] {Name}";

    public override string ToString() => DisplayName;
}

/// <summary>A group of allied alliances. Coalitions have no in-game record, so they come from curated data.</summary>
public sealed record CoalitionDefinition
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("color")] public string Color { get; init; } = "#98A6B8";
    [JsonPropertyName("alliances")] public IReadOnlyList<AllianceInfo> Alliances { get; init; } = [];
}

/// <summary>A colour pinned to an alliance that is in no coalition.</summary>
public sealed record AllianceColorOverride
{
    [JsonPropertyName("id")] public long Id { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("ticker")] public string? Ticker { get; init; }
    [JsonPropertyName("color")] public string Color { get; init; } = "#98A6B8";
}

/// <summary>
/// HISA's coalition data file. Ships as a bundled seed; a newer copy (later from a HISA endpoint) replaces it whole,
/// so added, changed and removed coalitions all come through.
/// </summary>
public sealed record CoalitionDataSet
{
    [JsonPropertyName("version")] public int Version { get; init; } = 1;
    /// <summary>Date the data was curated (yyyy-MM-dd); the newer data set wins.</summary>
    [JsonPropertyName("updated")] public string Updated { get; init; } = string.Empty;
    [JsonPropertyName("coalitions")] public IReadOnlyList<CoalitionDefinition> Coalitions { get; init; } = [];
    [JsonPropertyName("allianceColors")] public IReadOnlyList<AllianceColorOverride> AllianceColors { get; init; } = [];
}

/// <summary>The user's own alliance, chosen in Preferences (no ESI login needed).</summary>
public sealed record StandingsSettings
{
    public AllianceInfo? OwnAlliance { get; init; }
}

/// <summary>
/// Who holds a system, for the map. <paramref name="ColorHex"/> / <paramref name="GroupKey"/> / <paramref name="GroupName"/>
/// are the coalition view (the alliance itself when in none); <paramref name="AllianceColorHex"/> and
/// <paramref name="AllianceName"/> are the per-alliance view. <paramref name="Label"/> is the text shown in indicators
/// and the info box ("Coalition · TICKER" or "[TICKER] Alliance").
/// </summary>
public sealed record SovereigntyHolder(long AllianceId, string ColorHex, string GroupKey, string GroupName, StandingRelation Relation,
    string Label = "", string AllianceColorHex = "", string AllianceName = "")
{
    public string AllianceGroupKey => "a:" + AllianceId.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
