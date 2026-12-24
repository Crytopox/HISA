using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Hisa.Core.Models;
using Hisa.Rendering;

namespace Hisa.App.Tests;

public sealed class MiningPortraitTests
{
    [AvaloniaFact]
    public void OnlyDisplayedCardsResolvePortraitsAndReuseCachedBitmap()
    {
        var now = DateTime.UtcNow;
        var snapshot = new MiningCharacterStatsSnapshot
        {
            CharacterId = int.MaxValue, CharacterName = "Miner", SessionStartedUtc = now,
            FirstActivityUtc = now, LastActivityUtc = now, SourceFilePath = "test", Ores = []
        };
        var cache = (RecentCache<int, Bitmap>)typeof(MainWindowViewModel)
            .GetField("IntelPortraitBitmapCache", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        using var portrait = new RenderTargetBitmap(new(64, 64));
        var view = new MiningStatsCardView();
        var window = new Window { Content = view };
        Assert.False(cache.ContainsKey(snapshot.CharacterId));
        cache[snapshot.CharacterId] = portrait;
        try
        {
            var first = MainWindowViewModel.BuildMiningStatsCard(snapshot);
            view.DataContext = first;
            Assert.Null(first.PortraitBitmap);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(portrait, first.PortraitBitmap);
            var next = MainWindowViewModel.BuildMiningStatsCard(snapshot);
            view.DataContext = next;
            Assert.Same(portrait, next.PortraitBitmap);
        }
        finally
        {
            window.Close();
            cache.Remove(snapshot.CharacterId);
        }
    }
}
