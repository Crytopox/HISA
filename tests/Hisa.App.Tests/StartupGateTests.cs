using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Hisa.App;
using Hisa.Core.Models;

namespace Hisa.App.Tests;

public sealed class StartupGateTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [AvaloniaFact]
    public void AlertsRaisedBehindTheSplashAppearOnlyOnceStartupCompletes()
    {
        var window = new MainWindow();
        try
        {
            Raise(window, "first");
            Raise(window, "second");
            Assert.Null(Popup(window));

            window.CompleteStartup();
            var popup = Popup(window);
            Assert.NotNull(popup);
            Assert.True(popup.IsVisible);
            Assert.Equal(["second", "first"], Details(window));

            // A repeated call must not replay them, and later alerts go straight through.
            window.CompleteStartup();
            Raise(window, "third");
            Assert.Equal(["third", "second", "first"], Details(window));
        }
        finally
        {
            Popup(window)?.Close();
            window.Close();
        }
    }

    private static void Raise(MainWindow window, string summary)
    {
        var now = DateTime.UtcNow;
        var alert = new AlertTriggered
        {
            RuleId = summary,
            RuleName = summary,
            SourceEvent = new AlertSourceEvent
            {
                EventType = AlertEventType.IntelReport,
                TimestampUtc = now,
                SolarSystemId = 30000142,
                DedupeKey = summary,
                Summary = summary
            },
            TriggeredAtUtc = now,
            Actions = [AlertActionType.ShowPopup],
            SoundFile = "default-alert.wav"
        };
        typeof(MainWindow).GetMethod("OnAlertTriggered", Private)!.Invoke(window, [null, alert]);
        Dispatcher.UIThread.RunJobs();
    }

    private static AlertPopupWindow? Popup(MainWindow window)
        => (AlertPopupWindow?)typeof(MainWindow).GetField("_alertPopupWindow", Private)!.GetValue(window);

    private static string[] Details(MainWindow window)
        => ((IEnumerable<ViewModels.AlertPopupCard>)typeof(MainWindow).GetField("_alertPopupCards", Private)!.GetValue(window)!)
            .Select(card => card.Details).ToArray();
}
