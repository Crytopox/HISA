using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Hisa.Core.Models;

namespace Hisa.App;

internal static class BeehiveDisplay
{
    private static readonly IReadOnlyDictionary<BeehiveState, IBrush> Colors = new Dictionary<BeehiveState, IBrush>
    {
        [BeehiveState.Green] = Brush.Parse("#4DDB84"),
        [BeehiveState.Blue] = Brush.Parse("#60ABFF"),
        [BeehiveState.Yellow] = Brush.Parse("#F9DE55"),
        [BeehiveState.Red] = Brush.Parse("#FF6464"),
        [BeehiveState.ThreatsIncoming] = Brush.Parse("#CE79FF"),
        [BeehiveState.NoNewBeacons] = Brush.Parse("#FF9F43"),
        [BeehiveState.SpoolingUp] = Brush.Parse("#FF9F43"),
        [BeehiveState.Offline] = Brush.Parse("#A1A7B0")
    };

    internal static void SetDot(Border dot, BeehiveStatus status)
    {
        var color = Colors.GetValueOrDefault(status.State);
        dot.Background = color ?? Brushes.Transparent;
        dot.BorderBrush = color ?? Brushes.Silver;
        dot.BorderThickness = new Thickness(1);
        ToolTip.SetTip(dot, color is null
            ? "Beehive status unknown · Waiting for a recognizable room topic"
            : $"Beehive · {status.Label}");
    }

    internal static void SetTopic(XmppLinkText preview, XmppLinkText body, string topic, BeehiveStatus status)
    {
        static string Flatten(string text) =>
            string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

        var flat = Flatten(topic);
        var color = Colors.GetValueOrDefault(status.State);
        // The matched phrase occupies a single line. Count back from the end so
        // CRLFs, blank lines and indentation before that line do not shift it.
        var start = color is null ? 0 : flat.Length - Flatten(topic[status.Start..]).Length;
        preview.SetHighlightedText(flat, start, status.Length, color);
        body.SetHighlightedText(topic, status.Start, status.Length, color);
    }
}
