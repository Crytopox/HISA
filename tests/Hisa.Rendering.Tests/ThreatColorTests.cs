using Hisa.Core.Models;
using Hisa.Rendering.Controls;

namespace Hisa.Rendering.Tests;

public sealed class ThreatColorTests
{
    [Fact]
    public void ThreatScoreColor_UsesTheLevelColourAtTheStartOfEachLevel()
    {
        Assert.Equal(MapControl.ThreatLevelColor(ThreatLevel.Low), MapControl.ThreatScoreColor(0));
        Assert.Equal(MapControl.ThreatLevelColor(ThreatLevel.Medium), MapControl.ThreatScoreColor(25));
        Assert.Equal(MapControl.ThreatLevelColor(ThreatLevel.High), MapControl.ThreatScoreColor(50));
        Assert.Equal(MapControl.ThreatLevelColor(ThreatLevel.Critical), MapControl.ThreatScoreColor(75));
    }

    [Fact]
    public void ThreatScoreColor_ShiftsWithinALevel()
    {
        Assert.NotEqual(MapControl.ThreatScoreColor(50), MapControl.ThreatScoreColor(70));
        Assert.Equal(MapControl.ThreatScoreColor(100), MapControl.ThreatScoreColor(140));
    }
}
