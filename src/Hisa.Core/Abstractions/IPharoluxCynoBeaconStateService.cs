using Hisa.Core.Models;

namespace Hisa.Core.Abstractions;

public interface IPharoluxCynoBeaconStateService
{
    event EventHandler? SnapshotUpdated;
    IReadOnlySet<int> CurrentSystemIds { get; }
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PharoluxCynoSystemRecord>> GetSnapshotAsync(CancellationToken cancellationToken = default);
    Task<PharoluxCynoImportResult> ImportFromTextAsync(string rawText, SovImportMode mode, CancellationToken cancellationToken = default);
    Task<bool> AddSystemAsync(string systemName, CancellationToken cancellationToken = default);
    Task<bool> RemoveSystemAsync(string systemName, CancellationToken cancellationToken = default);
}
