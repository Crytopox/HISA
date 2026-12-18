using Hisa.Core.Models;
using Hisa.Services.Standings;

namespace Hisa.Services.Tests;

public sealed class StandingsServiceTests
{
    [Fact]
    public void Seed_LoadsCoalitionsWithResolvedAllianceIds()
    {
        var seed = StandingsService.LoadSeed();
        Assert.Equal(5, seed.Coalitions.Count);
        Assert.All(seed.Coalitions, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Name));
            Assert.Matches("^#[0-9A-F]{6}$", c.Color);
            Assert.All(c.Alliances, a => Assert.True(a.Id > 0));
        });
        Assert.Contains(seed.Coalitions, c => c.Name == "Imperium" && c.Alliances.Any(a => a.Ticker == "CONDI"));
        Assert.Single(seed.AllianceColors);
    }

    [Fact]
    public async Task OwnAlliance_MakesItsCoalitionFriendly_AndPersists()
    {
        var settings = new FakeSettings();
        var service = new StandingsService(settings);
        await service.LoadAsync();
        var raised = 0;
        service.Changed += (_, _) => raised++;

        await service.SetOwnAllianceAsync(new AllianceInfo { Id = 99003581, Name = "Fraternity.", Ticker = "FRT" });

        Assert.Equal(1, raised);
        Assert.Equal("Winter Coalition", service.Current.OwnCoalition?.Name);
        Assert.True(service.Current.IsFriendly(498125261)); // TEST, same coalition
        Assert.False(service.Current.IsFriendly(1354830081)); // Goonswarm

        var reloaded = new StandingsService(settings);
        await reloaded.LoadAsync();
        Assert.Equal(99003581, reloaded.Current.OwnAlliance?.Id);
    }

    [Fact]
    public async Task ApplyCoalitionData_OnlyNewerDataReplacesTheSeed()
    {
        var service = new StandingsService(new FakeSettings());
        Assert.False(await service.ApplyCoalitionDataAsync(new CoalitionDataSet { Updated = "2020-01-01" }));
        Assert.True(await service.ApplyCoalitionDataAsync(new CoalitionDataSet
        {
            Updated = "2027-01-01",
            Coalitions = [new CoalitionDefinition { Id = "x", Name = "New", Alliances = [new AllianceInfo { Id = 5, Name = "Five" }] }]
        }));
        Assert.Equal("New", Assert.Single(service.Current.Data.Coalitions).Name);
    }

    [Fact]
    public void Search_MatchesTickerAndName_PrefixFirst()
    {
        var service = new StandingsService(new FakeSettings());
        var byTicker = service.SearchAlliances("test");
        Assert.Equal("Test Alliance Please Ignore", byTicker.First().Name);

        var byName = service.SearchAlliances("frat");
        Assert.Equal(["Fraternity Auxiliary", "Fraternity."], byName.Select(a => a.Name).Order().ToArray());
        Assert.Empty(service.SearchAlliances("   "));
    }
}
