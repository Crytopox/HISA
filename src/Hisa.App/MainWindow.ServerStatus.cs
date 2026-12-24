using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Hisa.Esi.Clients;
using Microsoft.Extensions.DependencyInjection;

namespace Hisa.App;

public partial class MainWindow
{
    private static readonly IBrush ServerOnlineBrush = ThemeResources.Brush("Status.Success");
    private static readonly IBrush ServerOfflineBrush = ThemeResources.Brush("Status.Error");
    private static readonly IBrush ServerUnknownBrush = ThemeResources.Brush("Status.Unknown");
    private static readonly IBrush ServerOnlineTextBrush = ThemeResources.Brush("Status.Success");
    private static readonly IBrush ServerOfflineTextBrush = ThemeResources.Brush("Status.Error");
    private static readonly IBrush ServerMutedTextBrush = ThemeResources.Brush("Text.Muted");

    // Bounds how long the clock can be wrong after the computer sleeps or its time is changed.
    private const int UtcClockMaxSeconds = 15;

    private DispatcherTimer? _utcClockTimer;
    private CancellationTokenSource? _serverStatusCts;

    private void StartServerStatus(IServiceProvider services)
    {
        _utcClockTimer = new DispatcherTimer();
        _utcClockTimer.Tick += (_, _) => UpdateUtcClock();
        Closed += (_, _) => _utcClockTimer.Stop();
        UpdateUtcClock();

        var client = services.GetService<IEveServerStatusClient>();
        if (client is null)
        {
            ServerStatusPanel.IsVisible = false;
            return;
        }

        _serverStatusCts = new CancellationTokenSource();
        Closed += (_, _) => _serverStatusCts?.Cancel();
        _ = RunServerStatusLoopAsync(client, _serverStatusCts.Token);
    }

    /// <summary>Shows the current minute and waits for the next one. Stops while the window is hidden.</summary>
    private void UpdateUtcClock()
    {
        if (_utcClockTimer is null) return;
        _utcClockTimer.Stop();
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            _utcClockTimer.Interval = GetUtcClockDelay(DateTime.UtcNow);
            _utcClockTimer.Start();
        }

        var text = DateTime.UtcNow.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (!string.Equals(ServerUtcClockText.Text, text, StringComparison.Ordinal))
        {
            ServerUtcClockText.Text = text;
        }
    }

    internal static TimeSpan GetUtcClockDelay(DateTime nowUtc)
    {
        var untilNextMinute = TimeSpan.TicksPerMinute - nowUtc.Ticks % TimeSpan.TicksPerMinute;
        // Just past the minute, so an early timer doesn't find the old one.
        return TimeSpan.FromTicks(Math.Min(untilNextMinute, UtcClockMaxSeconds * TimeSpan.TicksPerSecond)) + TimeSpan.FromMilliseconds(20);
    }

    // The client owns the cache/backoff schedule; this loop only asks when that schedule allows,
    // and skips polling while the map window is hidden to the tray or minimized.
    private async Task RunServerStatusLoopAsync(IEveServerStatusClient client, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var wait = client.NextFetchAtUtc - DateTimeOffset.UtcNow;
                var canPoll = IsVisible && WindowState != WindowState.Minimized;
                if (wait <= TimeSpan.Zero && canPoll)
                {
                    var status = await client.GetStatusAsync(cancellationToken);
                    ApplyServerStatus(status);
                    continue;
                }

                var delay = wait > TimeSpan.Zero && wait < TimeSpan.FromSeconds(5) ? wait : TimeSpan.FromSeconds(5);
                await Task.Delay(delay, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None);
            }
        }
    }

    private void ApplyServerStatus(EveServerStatus status)
    {
        switch (status.State)
        {
            case EveServerState.Online:
                ServerStatusDot.Fill = ServerOnlineBrush;
                ServerStatusText.Text = status.IsVip ? "Online · VIP" : "Online";
                ServerStatusText.Foreground = ServerOnlineTextBrush;
                break;
            case EveServerState.Offline:
                ServerStatusDot.Fill = ServerOfflineBrush;
                ServerStatusText.Text = "Offline";
                ServerStatusText.Foreground = ServerOfflineTextBrush;
                break;
            default:
                ServerStatusDot.Fill = ServerUnknownBrush;
                ServerStatusText.Text = "Tranquility";
                ServerStatusText.Foreground = ServerMutedTextBrush;
                break;
        }

        var showPlayers = status.State == EveServerState.Online && status.Players is not null;
        ServerPlayersSeparator.IsVisible = showPlayers;
        ServerPlayersText.IsVisible = showPlayers;
        if (showPlayers)
        {
            ServerPlayersText.Text = $"{status.Players!.Value.ToString("N0", CultureInfo.InvariantCulture)} players";
        }

        ToolTip.SetTip(ServerStatusPanel, BuildServerStatusTooltip(status));
    }

    private static string BuildServerStatusTooltip(EveServerStatus status)
    {
        var lines = new List<string>
        {
            status.State switch
            {
                EveServerState.Online => "Tranquility is online",
                EveServerState.Offline => "Tranquility is offline",
                _ => "Tranquility status unavailable"
            }
        };

        if (status.StartTimeUtc is { } start)
        {
            lines.Add($"Up since {start.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC");
        }

        if (!string.IsNullOrWhiteSpace(status.ServerVersion))
        {
            lines.Add($"Server version {status.ServerVersion}");
        }

        if (status.LastCheckedUtc is { } checkedAt)
        {
            lines.Add($"Checked {checkedAt.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} UTC via ESI");
        }

        return string.Join(Environment.NewLine, lines);
    }
}
