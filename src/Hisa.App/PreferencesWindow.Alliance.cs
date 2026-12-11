using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;

namespace Hisa.App;

/// <summary>One coalition in the Preferences list.</summary>
public sealed record CoalitionRow(string Title, string Members, IBrush Swatch);

/// <summary>Alliance page: pick our alliance (offline search over the alliance directory) and see the coalitions.</summary>
public partial class PreferencesWindow
{
    private IStandingsService? _standings;

    private void InitializeAlliancePage(IStandingsService? standings)
    {
        _standings = standings;
        if (standings is null)
        {
            AlliancePage.IsEnabled = false;
            OwnAllianceStatus.Text = "Alliance settings are not available.";
            return;
        }

        AllianceSearchBox.AsyncPopulator = async (text, cancellationToken) =>
        {
            var query = text ?? string.Empty;
            await Task.Yield();
            return standings.SearchAlliances(query, 25).Cast<object>();
        };

        standings.Changed += OnStandingsChanged;
        Closed += (_, _) => standings.Changed -= OnStandingsChanged;
        RefreshAlliancePage();

        // First open may need the alliance list; search works on what's loaded and fills in once it lands.
        _ = Task.Run(async () =>
        {
            await standings.EnsureAllianceDirectoryAsync();
            Dispatcher.UIThread.Post(RefreshAlliancePage);
        });
    }

    private void OnStandingsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RefreshAlliancePage);

    private void RefreshAlliancePage()
    {
        if (_standings is null) return;
        var index = _standings.Current;
        var own = index.OwnAlliance;
        if (own is null)
        {
            OwnAllianceStatus.Text = "No alliance set. Every killmail is treated as hostile.";
        }
        else
        {
            var coalition = index.OwnCoalition;
            OwnAllianceStatus.Text = coalition is null
                ? $"Your alliance: {own.DisplayName}. Not in a known coalition, so only your alliance counts as friendly."
                : $"Your alliance: {own.DisplayName}. Friendly coalition: {coalition.Name}.";
        }

        var data = index.Data;
        CoalitionDataStatus.Text = string.IsNullOrWhiteSpace(data.Updated)
            ? "Coalition data bundled with HISA."
            : $"Coalition data as of {data.Updated}.";
        CoalitionList.ItemsSource = data.Coalitions
            .Select(c => new CoalitionRow(
                c.Name + (ReferenceEquals(c, index.OwnCoalition) ? "  (yours)" : string.Empty),
                string.Join(", ", c.Alliances.Select(a => a.DisplayName)),
                new ImmutableSolidColorBrush(Color.TryParse(c.Color, out var color) ? color : Colors.Gray)))
            .ToList();
    }

    private async void OnSaveAllianceClicked(object? sender, RoutedEventArgs e)
    {
        if (_standings is null) return;
        var alliance = AllianceSearchBox.SelectedItem as AllianceInfo
                       ?? _standings.SearchAlliances(AllianceSearchBox.Text ?? string.Empty, 1)
                           .FirstOrDefault(a => AllianceStanding.MatchesExactly(a, AllianceSearchBox.Text));
        if (alliance is null)
        {
            OwnAllianceStatus.Text = "Pick an alliance from the list first.";
            return;
        }

        // Fetch the ticker when the directory only had the name.
        alliance = await _standings.ResolveAllianceAsync(alliance.Id) ?? alliance;
        await _standings.SetOwnAllianceAsync(alliance);
        AllianceSearchBox.Text = string.Empty;
    }

    private async void OnClearAllianceClicked(object? sender, RoutedEventArgs e)
    {
        if (_standings is null) return;
        await _standings.SetOwnAllianceAsync(null);
        AllianceSearchBox.Text = string.Empty;
    }

    private static class AllianceStanding
    {
        public static bool MatchesExactly(AllianceInfo alliance, string? text)
        {
            var value = text?.Trim();
            if (string.IsNullOrEmpty(value)) return false;
            return string.Equals(alliance.Name, value, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(alliance.Ticker, value, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(alliance.DisplayName, value, StringComparison.OrdinalIgnoreCase);
        }
    }
}
