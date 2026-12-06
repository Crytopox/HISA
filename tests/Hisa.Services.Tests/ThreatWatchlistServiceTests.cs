using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Services.ThreatIntel;

namespace Hisa.Services.Tests;

public sealed class ThreatWatchlistServiceTests
{
    private sealed class FakeCorporations : IEveCorporationResolver
    {
        public Dictionary<string, long> Ids { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<long, string> Tickers { get; } = [];
        public Task<long?> ResolveIdByNameAsync(string corporationName, CancellationToken cancellationToken = default) =>
            Task.FromResult(Ids.TryGetValue(corporationName, out var id) ? id : (long?)null);
        public Task<string?> GetTickerAsync(long corporationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Tickers.GetValueOrDefault(corporationId));
        public string? GetCachedTicker(long corporationId) => Tickers.GetValueOrDefault(corporationId);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
    }

    [Fact]
    public async Task Corporation_ByFullName_ResolvesIdAndTicker()
    {
        var corps = new FakeCorporations();
        corps.Ids["Bad Corp Inc"] = 9001;
        corps.Tickers[9001] = "BAD";
        var service = new ThreatWatchlistService(new FakeSettings(), corporations: corps);

        await service.SaveAsync([new ThreatWatchEntry { Name = "Bad Corp Inc", Kind = ThreatWatchKind.Corporation }]);
        await WaitUntil(() => service.FindCorporation(9001) is not null);

        var entry = service.FindCorporation(9001);
        Assert.NotNull(entry);
        Assert.Equal("BAD", entry!.Ticker);
        Assert.Null(service.Find("Bad Corp Inc", null));
    }

    [Fact]
    public async Task Corporation_ByTicker_MatchesOnceTheTickerIsKnown()
    {
        var corps = new FakeCorporations();
        var service = new ThreatWatchlistService(new FakeSettings(), corporations: corps);
        await service.SaveAsync([new ThreatWatchEntry { Name = "bad", Kind = ThreatWatchKind.Corporation, Label = "droppers" }]);

        Assert.Null(service.FindCorporation(9001)); // ticker unknown yet
        corps.Tickers[9001] = "BAD";

        var entry = service.FindCorporation(9001);
        Assert.NotNull(entry);
        Assert.Equal(9001, entry!.CorporationId);
        Assert.Null(service.FindCorporation(1234));
    }

    [Fact]
    public async Task PilotAndCorporation_WithTheSameName_AreSeparateEntries()
    {
        var service = new ThreatWatchlistService(new FakeSettings());
        await service.SaveAsync(
        [
            new ThreatWatchEntry { Name = "Echo", CharacterId = 5 },
            new ThreatWatchEntry { Name = "Echo", Kind = ThreatWatchKind.Corporation, CorporationId = 77 }
        ]);

        Assert.Equal(2, service.Entries.Count);
        Assert.Equal(ThreatWatchKind.Pilot, service.Find("Echo", 5)?.Kind);
        Assert.Equal(ThreatWatchKind.Corporation, service.FindCorporation(77)?.Kind);
    }
}
