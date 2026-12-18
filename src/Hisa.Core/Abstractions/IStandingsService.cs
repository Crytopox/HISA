using Hisa.Core.Models;
using Hisa.Core.Standings;

namespace Hisa.Core.Abstractions;

/// <summary>
/// The user's alliance, the coalition data, and a local directory of every alliance (for search and names).
/// </summary>
public interface IStandingsService
{
    /// <summary>Raised (any thread) after the own alliance or the coalition data changes.</summary>
    event EventHandler? Changed;

    /// <summary>Current lookup; replaced as a whole on every change, so callers can hold one for a pass.</summary>
    StandingsIndex Current { get; }

    Task LoadAsync(CancellationToken cancellationToken = default);

    Task SetOwnAllianceAsync(AllianceInfo? alliance, CancellationToken cancellationToken = default);

    /// <summary>Replaces the coalition data when the given set is newer (used by the future update endpoint).</summary>
    Task<bool> ApplyCoalitionDataAsync(CoalitionDataSet data, CancellationToken cancellationToken = default);

    /// <summary>Alliance name from the coalition data or the alliance directory, if known; never blocks.</summary>
    AllianceInfo? FindAlliance(long allianceId);

    /// <summary>Alliances whose name or ticker contains the text (prefix matches first).</summary>
    IReadOnlyList<AllianceInfo> SearchAlliances(string text, int max = 20);

    /// <summary>Loads (or refreshes, at most weekly) the list of every alliance from public ESI.</summary>
    Task EnsureAllianceDirectoryAsync(CancellationToken cancellationToken = default);

    /// <summary>The alliance with its ticker, looked up from public ESI when not yet known.</summary>
    Task<AllianceInfo?> ResolveAllianceAsync(long allianceId, CancellationToken cancellationToken = default);
}
