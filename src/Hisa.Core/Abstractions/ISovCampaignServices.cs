using Hisa.Core.Models;

namespace Hisa.Core.Abstractions;

public interface ISovCampaignStateService
{
    SovCampaignSnapshot Current { get; }
    event EventHandler<SovCampaignSnapshot>? SovCampaignSnapshotUpdated;
    Task RefreshAsync(CancellationToken cancellationToken = default);
    Task RefreshCampaignsAsync(CancellationToken cancellationToken = default);
    Task RefreshSystemsAsync(CancellationToken cancellationToken = default);

    /// <summary>Systems currently shown on the map; campaigns there poll at the fast rate once in progress.</summary>
    IReadOnlySet<int> InterestSystemIds { get; }

    /// <summary>Campaign the user has focused, if any; always polled at the fast rate once in progress.</summary>
    long? FocusedCampaignId { get; }

    /// <summary>True while the campaign list (with live scores) is open, so every in-progress campaign is watched.</summary>
    bool WatchAllCampaigns { get; }

    /// <summary>Raised when <see cref="SetInterest"/> changes what is being looked at, so polling can re-evaluate at once.</summary>
    event EventHandler? InterestChanged;

    void SetInterest(IReadOnlySet<int> systemIds, long? focusedCampaignId, bool watchAllCampaigns = false);
}
