using Hisa.Core.Models;

namespace Hisa.Core.Abstractions;

public interface ISovCampaignStateService
{
    SovCampaignSnapshot Current { get; }
    event EventHandler<SovCampaignSnapshot>? SovCampaignSnapshotUpdated;
    Task RefreshAsync(CancellationToken cancellationToken = default);
    Task RefreshCampaignsAsync(CancellationToken cancellationToken = default);
    Task RefreshSystemsAsync(CancellationToken cancellationToken = default);
}
