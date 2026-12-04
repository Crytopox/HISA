using Hisa.Core.Models;
using Hisa.Rendering.Controls;

namespace Hisa.Rendering.Tests;

public sealed class ThreatColorTests
{
    [Fact]
    public void ThreatEquivalentCount_MapsScoreBandsOntoHostileCountBands()
    {
        var settings = new HostileColorSettings { LowMaxHostiles = 5, MediumMaxHostiles = 15, HighMaxHostiles = 25 };

        Assert.Equal(0, MapControl.ThreatEquivalentCount(20, settings));
        Assert.InRange(MapControl.ThreatEquivalentCount(30, settings), 5, 15);
        Assert.InRange(MapControl.ThreatEquivalentCount(60, settings), 15, 25);
        Assert.True(MapControl.ThreatEquivalentCount(80, settings) > 25);
        Assert.True(MapControl.ThreatEquivalentCount(70, settings) > MapControl.ThreatEquivalentCount(55, settings));
    }
}
