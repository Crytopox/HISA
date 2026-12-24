using Avalonia.Headless.XUnit;
using Avalonia.Threading;

namespace Hisa.App.Tests;

public sealed class CharacterCardsTests
{
    // A 1x1 picture is enough: only the number of downloads and the kept instances matter.
    internal static readonly byte[] PortraitPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static MainWindowViewModel.CharacterCardState State(int id, string location, bool enabled = true, int priority = 1) =>
        new(id, $"Pilot {id}", location, "1m ago", enabled, priority);

    [AvaloniaFact]
    public async Task Portraits_LoadOncePerCharacter_AndAFailedOneIsTriedAgain()
    {
        var attempts = new Dictionary<string, int>();
        var original = MainWindowViewModel.CharacterTrackingCardViewModel.PortraitDownload;
        MainWindowViewModel.CharacterTrackingCardViewModel.PortraitDownload = (url, _) =>
        {
            lock (attempts) attempts[url] = attempts.GetValueOrDefault(url) + 1;
            return url.Contains("/characters/2/") && attempts[url] == 1
                ? Task.FromException<Stream>(new HttpRequestException("offline"))
                : Task.FromResult<Stream>(new MemoryStream(PortraitPng));
        };
        try
        {
            var list = new MainWindowViewModel.CharacterCardList();
            list.Update([State(1, "Jita"), State(2, "Jita")]);
            list.Update([State(1, "Perimeter"), State(2, "Jita")]);
            Assert.Empty(attempts);

            list.SetPortraitsWanted(true);
            await WaitFor(() => list.All[0].Portrait is not null);
            Assert.Null(list.All[1].Portrait);

            await WaitFor(() =>
            {
                list.Update([State(1, "Amarr"), State(2, "Jita")]);
                return list.All[1].Portrait is not null;
            });
            for (var i = 0; i < 20; i++) list.Update([State(1, $"System {i}"), State(2, "Jita")]);
            Assert.Equal([1, 2], attempts.OrderBy(pair => pair.Key).Select(pair => pair.Value));
        }
        finally
        {
            MainWindowViewModel.CharacterTrackingCardViewModel.PortraitDownload = original;
        }
    }

    [AvaloniaFact]
    public void Update_LeavesTheListsAlone_WhenOnlyTextChanged()
    {
        var list = new MainWindowViewModel.CharacterCardList();
        list.Update([State(1, "Jita"), State(2, "Jita", enabled: false)]);
        var changes = 0;
        foreach (var cards in new[] { list.All, list.Enabled, list.Disabled }) cards.CollectionChanged += (_, _) => changes++;

        list.Update([State(1, "Amarr", priority: 7), State(2, "Jita", enabled: false)]);
        Assert.Equal(0, changes);
        Assert.Equal(("Amarr", 7), (list.All[0].LastLocation, list.All[0].Priority));

        list.Update([State(2, "Jita")]);
        Assert.Equal(2, Assert.Single(list.All).CharacterId);
        Assert.Equal(2, Assert.Single(list.Enabled).CharacterId);
        Assert.Empty(list.Disabled);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }
}
