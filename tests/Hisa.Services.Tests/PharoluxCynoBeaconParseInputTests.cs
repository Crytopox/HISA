using Hisa.Services;

namespace Hisa.Services.Tests;

public sealed class PharoluxCynoBeaconParseInputTests
{
    [Fact]
    public void ParseInput_PlainList_ReadsOneNamePerLine()
    {
        var names = PharoluxCynoBeaconStateService.ParseInput("""
            08-N7Q
            Atioth
            Old Man Star
            08-N7Q
            """);

        Assert.Equal(["08-N7Q", "Atioth", "Old Man Star"], names);
    }

    [Fact]
    public void ParseInput_CommaSeparatedLine_ReadsEachName()
    {
        var names = PharoluxCynoBeaconStateService.ParseInput("Jita, Amarr, 08-N7Q");

        Assert.Equal(["Jita", "Amarr", "08-N7Q"], names);
    }

    [Fact]
    public void ParseInput_WikiTable_KeepsSystemsAndIgnoresStationAndOffline()
    {
        var names = PharoluxCynoBeaconStateService.ParseInput("""
            System	Notes	Station	Offline
            08-N7Q		No	No
            Atioth		No	No
            F-EM4Q		No	Yes
            O2O-2X  No  No
            """);

        Assert.Equal(["08-N7Q", "Atioth", "F-EM4Q", "O2O-2X"], names);
    }

    [Fact]
    public void ParseInput_FullWikiPaste_DropsChromeAndProse()
    {
        var names = PharoluxCynoBeaconStateService.ParseInput("""
            Toggle search
            Toggle menu
            Alliance:Cyno Arrays
            From Goon Wiki
            - [Read](https://wiki.goonswarm.org/w/Alliance:Cyno_Arrays)
            - [Edit](https://wiki.goonswarm.org/index.php?title=Alliance:Cyno_Arrays&action=edit)
            This is an alliance only page!
            An Pharolux Cyno beacon is a structure that allows ships with jump drives to jump to it as a cyno beacon.
            The Beacons of Goondor
            System	Notes	Station	Offline
            08-N7Q		No	No
            LK1K-5		No	No
            Atioth		No	No
            No
            Things to note
            Access to these beacons is not public, and is limited by ACLs.
            Last modified
            - [Travel](https://wiki.goonswarm.org/index.php?title=Category:Travel&action=edit&redlink=1)
            """);

        Assert.Equal(["08-N7Q", "LK1K-5", "Atioth"], names);
    }
}
