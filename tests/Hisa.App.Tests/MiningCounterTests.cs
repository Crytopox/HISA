namespace Hisa.App.Tests;

public sealed class MiningCounterTests
{
    [Fact]
    public void BurstsKeepBothCountersMovingWithoutExtendingEarlierDeadlines()
    {
        var counter = new MiningCounter();
        counter.Reset(new(100, 200), 0);
        counter.Update(new(1100, 2200), 10_000);
        Assert.Equal(new MiningTotals(600, 1200), counter.Read(15_000));
        var before = counter.Read(18_000);
        counter.Update(new(1110, 2300), 18_000);
        counter.Update(new(1120, 5000), 18_000);
        Assert.Equal(before, counter.Read(18_000));

        for (var time = 18_025; time <= 28_000; time += 25)
        {
            var next = counter.Read(time);
            Assert.InRange(next.Volume, before.Volume, 1120);
            Assert.InRange(next.Isk, before.Isk, 5000);
            if (time == 20_000)
                Assert.True(next.Volume >= 1100 && next.Isk >= 2200);
            before = next;
        }
        Assert.Equal(new MiningTotals(1120, 5000), before);
        Assert.False(counter.Moving);
    }

    [Fact]
    public void SessionResetAndIdleGapsNeverReplayPastGains()
    {
        var counter = new MiningCounter();
        counter.Reset(new(10, 100), 0);
        counter.Update(new(20, 200), 1000);
        counter.Reset(new(5, 0), 2000);
        Assert.Equal(new MiningTotals(5, 0), counter.Read(2000));
        Assert.False(counter.Moving);
        counter.Update(new(55, 0), 3000);
        Assert.Equal(new MiningTotals(55, 0), counter.Read(30_000));
        Assert.False(counter.Moving);
    }
}
