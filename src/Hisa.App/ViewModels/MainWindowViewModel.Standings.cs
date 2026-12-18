using Avalonia.Threading;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.Standings;

namespace Hisa.App;

/// <summary>Our alliance and the coalition data: sov colours on the map and friendly killmails.</summary>
public sealed partial class MainWindowViewModel
{
    private IStandingsService? _standings;
    private IReadOnlySet<long> _friendlyIntelNodeIds = new HashSet<long>();

    public IReadOnlySet<long> FriendlyIntelNodeIdsForView => _friendlyIntelNodeIds;

    public IStandingsService? Standings => _standings;

    private const string ShowIndicatorSovHolderKey = "Map.ShowIndicatorSovHolder";
    private const string InfoBoxShowSovHolderKey = "Map.InfoBoxShowSovHolder";
    private bool _showIndicatorSovHolder;
    private bool _infoBoxShowSovHolder = true;

    /// <summary>Indicator filter: sov holder (coalition / alliance) under system names.</summary>
    public bool ShowIndicatorSovHolder
    {
        get => _showIndicatorSovHolder;
        set
        {
            if (SetProperty(ref _showIndicatorSovHolder, value) && !_isInitializing)
            {
                _ = _settingsService.SetAsync(ShowIndicatorSovHolderKey, value);
            }
        }
    }

    /// <summary>Info box field: sov holder (coalition / alliance).</summary>
    public bool InfoBoxShowSovHolder
    {
        get => _infoBoxShowSovHolder;
        set
        {
            if (SetProperty(ref _infoBoxShowSovHolder, value) && !_isInitializing)
            {
                _ = _settingsService.SetAsync(InfoBoxShowSovHolderKey, value);
            }
        }
    }

    private StandingsIndex CurrentStandings => _standings?.Current ?? StandingsIndex.Empty;

    /// <summary>True when most player attackers on the killmail are in our alliance or coalition.</summary>
    private bool IsFriendlyKill(IntelKillmailDetails? killmail) => KillmailStanding.IsFriendlyKill(killmail, CurrentStandings);

    private void AttachStandings(IStandingsService? standings)
    {
        _standings = standings;
        if (standings is not null)
        {
            standings.Changed += OnStandingsChanged;
        }
    }

    private async Task LoadStandingsAsync()
    {
        ShowIndicatorSovHolder = await _settingsService.GetAsync<bool?>(ShowIndicatorSovHolderKey) ?? false;
        InfoBoxShowSovHolder = await _settingsService.GetAsync<bool?>(InfoBoxShowSovHolderKey) ?? true;
        if (_standings is null) return;
        try
        {
            await _standings.LoadAsync();
        }
        catch (Exception)
        {
            // Standings are optional: the map and intel work without them.
            return;
        }

        // The full alliance list (names for sov holders outside the coalition data, and Preferences search) comes
        // from public ESI at most weekly; redraw once it lands so territory labels get real names.
        _ = Task.Run(async () =>
        {
            try
            {
                await _standings.EnsureAllianceDirectoryAsync();
                Dispatcher.UIThread.Post(async () => await RefreshGraphOverlaysAsync());
            }
            catch (Exception)
            {
                // Retried on the next start.
            }
        });
    }

    private void OnStandingsChanged(object? sender, EventArgs e)
    {
        if (_isInitializing) return;
        Dispatcher.UIThread.Post(async () =>
        {
            RebuildIntelPresenceForView();
            await RefreshGraphOverlaysAsync();
        });
    }
}
