using Hisa.Core.Models;
using Hisa.Logs.IntelChatLogs;

namespace Hisa.Logs.Tests;

/// <summary>
/// Report shapes taken from real intel channels, with made-up pilot names.
/// Double spaces are how the EVE client joins items dragged into chat.
/// </summary>
public sealed class IntelChatReportPatternTests
{
    private static readonly IReadOnlyDictionary<string, long> Systems = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
    {
        ["D-P1EH"] = 1,
        ["YPW-M4"] = 2,
        ["X1-IZ0"] = 3,
        ["HFC-AQ"] = 4,
        ["L-FM3P"] = 5,
        ["TTP-2B"] = 6,
        ["C-J6MT"] = 7,
        ["0-6VZ5"] = 8,
        ["EFM-C4"] = 9,
        ["GPLB-C"] = 10,
        ["F2A-GX"] = 11,
        ["LVL-GZ"] = 12,
        ["M4-GJ6"] = 13
    };

    private static readonly IReadOnlyDictionary<string, IntelShipClass> Ships = new Dictionary<string, IntelShipClass>(StringComparer.OrdinalIgnoreCase)
    {
        ["Kikimora"] = IntelShipClass.Destroyer,
        ["Golem"] = IntelShipClass.Battleship,
        ["Nyx"] = IntelShipClass.Supercapital,
        ["Sabre"] = IntelShipClass.Destroyer,
        ["Blackbird"] = IntelShipClass.Cruiser,
        ["Thrasher"] = IntelShipClass.Destroyer,
        ["Retribution"] = IntelShipClass.Frigate,
        ["Maelstrom"] = IntelShipClass.Battleship,
        ["Keres"] = IntelShipClass.Frigate,
        ["Leshak"] = IntelShipClass.Battleship,
        ["Magus"] = IntelShipClass.Battlecruiser,
        ["Drekavac"] = IntelShipClass.Battlecruiser,
        ["Oneiros"] = IntelShipClass.Cruiser,
        ["Sacrilege"] = IntelShipClass.Cruiser,
        ["Jackdaw"] = IntelShipClass.Destroyer,
        ["Crow"] = IntelShipClass.Frigate,
        ["Stratios"] = IntelShipClass.Cruiser,
        ["Typhoon"] = IntelShipClass.Battleship,
        ["Hurricane"] = IntelShipClass.Battlecruiser,
        ["Caracal Navy Issue"] = IntelShipClass.Cruiser,
        ["Stabber Fleet Issue"] = IntelShipClass.Cruiser,
        ["Malediction"] = IntelShipClass.Frigate,
        ["Scorpion Navy Issue"] = IntelShipClass.Battleship,
        ["Raven"] = IntelShipClass.Battleship,
        ["Cyclone Fleet Issue"] = IntelShipClass.Battlecruiser,
        ["Hurricane Fleet Issue"] = IntelShipClass.Battlecruiser,
        ["Oracle Navy Issue"] = IntelShipClass.Battlecruiser
    };

    private static readonly IntelChatMessageParser Parser = new(Systems, Ships);

    private static IntelParseResult Final(string message, params string[] confirmed) =>
        Parser.Interpret(Parser.Parse(message), confirmed);

    private static int ShipCount(IntelParseResult result, string ship) =>
        result.ShipNames.Count(x => string.Equals(x, ship, StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData("YPW-M4 +70 kikimora", 70)]
    [InlineData("YPW-M4 70 kikis", 70)]
    [InlineData("YPW-M4 kikimora x70", 70)]
    [InlineData("YPW-M4 +70 kikimoras", 70)]
    public void LargeShipCounts_AreNotCapped(string message, int expected)
    {
        var result = Final(message);

        Assert.Equal(expected, ShipCount(result, "Kikimora"));
        Assert.Equal(expected, result.HostileCount);
    }

    [Fact]
    public void ConfirmedPilotWithNumber_IsNotReadAsShips()
    {
        var result = Final("L-FM3P*  Golem 2 nv", "Golem 2");

        Assert.Equal(["Golem 2"], result.HostileNames);
        Assert.Empty(result.ShipNames);
        Assert.Equal(1, result.HostileCount);
    }

    [Fact]
    public void PilotNameWithNumber_IsOfferedToEsi()
    {
        var result = Parser.Parse("L-FM3P  Golem 2 nv");

        Assert.Contains("Golem 2", result.HostileNameCandidates, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("Golem", result.HostileNameCandidates, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoneHullWord_IsTheShipEvenWhenEsiKnowsTheName()
    {
        var result = Final("D-P1EH  Nyx", "Nyx");

        Assert.Empty(result.HostileNames);
        Assert.Equal(1, ShipCount(result, "Nyx"));
    }

    [Theory]
    [InlineData("D-P1EH  Nyx (Sabre)")]
    [InlineData("D-P1EH  Nyx  Sabre*")]
    public void HullWordFollowedByAShip_IsThePilot(string message)
    {
        var result = Final(message, "Nyx");

        Assert.Equal(["Nyx"], result.HostileNames);
        var pair = Assert.Single(result.PilotShips);
        Assert.Equal("Nyx", pair.PilotName);
        Assert.Equal("Sabre", pair.ShipName, ignoreCase: true);
        Assert.Equal(1, result.HostileCount);
    }

    [Fact]
    public void StarredHull_IsAlwaysTheShip()
    {
        var result = Final("D-P1EH  Nyx*  Sabre*", "Nyx");

        Assert.Empty(result.HostileNames);
        Assert.Equal(2, result.ShipNames.Count);
    }

    [Fact]
    public void MultiWordNameContainingAHull_IsThePilot()
    {
        var result = Final("D-P1EH  Gabriel Blackbird +10", "Gabriel Blackbird");

        Assert.Equal(["Gabriel Blackbird"], result.HostileNames);
        Assert.Empty(result.ShipNames);
        Assert.Equal(11, result.HostileCount);
    }

    [Theory]
    [InlineData("YPW-M4  Essew Moonray +10", new[] { "Essew Moonray" }, 11)]
    [InlineData("Kana Ito Jolan Jog +22 YPW-M4", new[] { "Kana Ito", "Jolan Jog" }, 24)]
    [InlineData("TTP-2B +7", new string[0], 7)]
    [InlineData("YPW-M4 mashang + 15", new[] { "mashang" }, 16)]
    [InlineData("YPW-M4 At +8 now", new string[0], 8)]
    [InlineData("TTP-2B  Lone Wolfe +2  Other Pilot", new[] { "Lone Wolfe", "Other Pilot" }, 4)]
    public void PlusCount_IsNamedPilotsPlusN(string message, string[] confirmed, int expected)
    {
        var result = Final(message, confirmed);

        Assert.Equal(expected, result.HostileCount);
    }

    [Theory]
    [InlineData("YPW-M4  Ayla Mie  Bento Wibu  Ayla Mie 7=", 7)]
    [InlineData("LVL-GZ*  Brig Warl 6=", 6)]
    [InlineData("0-6VZ5  Devia Chase =5", 5)]
    [InlineData("X1-IZ0 14 hostiles", 14)]
    [InlineData("YPW-M4 10 neuts", 10)]
    public void TotalCount_IsTheWholeCount(string message, int expected)
    {
        var result = Final(message, "Ayla Mie", "Bento Wibu", "Brig Warl", "Devia Chase");

        Assert.Equal(expected, result.HostileCount);
    }

    [Theory]
    [InlineData(". Sokole x15 YPW-M4", 15)]
    [InlineData("EFM-C4  Zarvia Caldera x7 still", 7)]
    [InlineData("Nyota Isa  M4-GJ6 x4", 4)]
    public void XCountNextToPilots_IsTheGroupSize(string message, int expected)
    {
        var result = Final(message, "Sokole", "Zarvia Caldera", "Nyota Isa");

        Assert.Equal(expected, result.HostileCount);
    }

    [Fact]
    public void MixedShipCounts_AreSummed()
    {
        var result = Final("YPW-M4 ansiblex camped by 1x Blackbird 2x Sabre and 8x Thrasher");

        Assert.Equal(1, ShipCount(result, "Blackbird"));
        Assert.Equal(2, ShipCount(result, "Sabre"));
        Assert.Equal(8, ShipCount(result, "Thrasher"));
        Assert.Equal(11, result.HostileCount);
        Assert.Empty(result.HostileNames);
        Assert.Contains(IntelAlertType.GateCamp, result.Alerts);
    }

    [Fact]
    public void SlashListWithSuffixCount_IsSplitPerShip()
    {
        var result = Final("GPLB-C retri x3/mael/keres jumped");

        Assert.Equal(3, ShipCount(result, "Retribution"));
        Assert.Equal(1, ShipCount(result, "Maelstrom"));
        Assert.Equal(1, ShipCount(result, "Keres"));
        Assert.Equal(5, result.HostileCount);
    }

    [Theory]
    [InlineData("D-P1EH Leshak x9 +  Magus 1", "Leshak", 9, 10)]
    [InlineData("LVL-GZ 4 drekavac + 1 oneiros", "Drekavac", 4, 5)]
    [InlineData("D-P1EH Drekavac x4 Oneiros", "Drekavac", 4, 5)]
    [InlineData("D-P1EH scorp navy x2, raven x2", "Scorpion Navy Issue", 2, 4)]
    [InlineData("C-J6MT like 10-15 sacs", "Sacrilege", 15, 15)]
    public void ShipQuantities_AreRead(string message, string ship, int shipCount, int hostiles)
    {
        var result = Final(message);

        Assert.Equal(shipCount, ShipCount(result, ship));
        Assert.Equal(hostiles, result.HostileCount);
    }

    [Fact]
    public void SuffixCountAcrossSegments_BelongsToThePreviousShip()
    {
        var result = Final("D-P1EH  Ilya Khem  Monti yo  Malediction 2x  Malediction", "Ilya Khem", "Monti yo");

        Assert.Equal(3, ShipCount(result, "Malediction"));
        Assert.Equal(3, result.HostileCount);
    }

    [Fact]
    public void PlusBeforeAShip_IsRelativeToNamedPilots()
    {
        var result = Final("TTP-2B  San Lynx +11 thrasher fleet", "San Lynx");

        Assert.Equal(11, ShipCount(result, "Thrasher"));
        Assert.Equal(12, result.HostileCount);
    }

    [Fact]
    public void ClassWords_CountAsAShipClass()
    {
        var result = Final("X1-IZ0  Ardnas Orko +13 interceptors and bc/cruiser gang", "Ardnas Orko");

        Assert.Equal(13, result.ShipClasses.Count(x => x == IntelShipClass.Frigate));
        Assert.Contains(IntelShipClass.Battlecruiser, result.ShipClasses);
        Assert.Contains(IntelShipClass.Cruiser, result.ShipClasses);
        Assert.Equal(14, result.HostileCount);
    }

    [Theory]
    [InlineData("HFC-AQ ess 5.40 min outside")]
    [InlineData("D-P1EH ess 5:35 nv")]
    [InlineData("D-P1EH Need tackle to deal with 3.5k nano")]
    public void TimesAndAmounts_AreNotCounts(string message)
    {
        var result = Final(message);

        Assert.Equal(0, result.HostileCount);
        Assert.Equal(0, result.ExplicitHostileCount);
    }

    [Fact]
    public void NumbersInsideConfirmedNames_AreNotCounts()
    {
        var result = Final("D-P1EH  Bad Santa 13  Fest4Eve  Korol100", "Bad Santa 13", "Fest4Eve", "Korol100");

        Assert.Equal(["Bad Santa 13", "Fest4Eve", "Korol100"], result.HostileNames);
        Assert.Equal(3, result.HostileCount);
    }

    [Theory]
    [InlineData("0-6VZ5 status?")]
    [InlineData("HFC-AQ who is it>?")]
    [InlineData("0-6VZ5 status")]
    [InlineData("WTS  Hydrogen Fuel Block x 40000  D-P1EH")]
    public void QuestionsAndAdverts_AreNotSightings(string message)
    {
        var result = Final(message);

        Assert.True(result.IsQuery);
        Assert.False(result.IsClear);
    }

    [Theory]
    [InlineData("HFC-AQ Crow hunting for ratters")]
    [InlineData("C-J6MT gang going in direction of the gate")]
    [InlineData("F2A-GX Hole to thera, less than 50% but its camped on the other side")]
    [InlineData("X1-IZ0 im tackled on keepstar frigates")]
    public void Chatter_GivesNoNameCandidates(string message)
    {
        var result = Parser.Parse(message);

        Assert.Empty(result.HostileNameCandidates);
        Assert.Empty(result.HostileNames);
    }

    [Fact]
    public void ChatterStillKeepsShips()
    {
        var result = Final("HFC-AQ Crow hunting for ratters");

        Assert.Equal(1, ShipCount(result, "Crow"));
        Assert.Equal(1, result.HostileCount);
    }

    [Fact]
    public void ParenthesisedShip_IsPairedWithItsPilot()
    {
        var result = Final("HFC-AQ  Monika Jann (Typhoon)  Orlan Feuf", "Monika Jann", "Orlan Feuf");

        var pair = Assert.Single(result.PilotShips);
        Assert.Equal("Monika Jann", pair.PilotName);
        Assert.Equal("Typhoon", pair.ShipName, ignoreCase: true);
        Assert.Equal(2, result.HostileCount);
    }

    [Fact]
    public void LinkedSegments_AreOnePilotEachWithoutEsi()
    {
        var result = Parser.Parse("XV-MWG*  Dahrk Erat  Nado Toral");

        Assert.Equal(2, result.HostileCount);
    }

    [Fact]
    public void NumberAfterAnUnconfirmedName_IsNotAShipCount()
    {
        var result = Parser.Parse("D-P1EH  DANILA 82 cyclone fleet issue");

        Assert.Equal(1, ShipCount(result, "Cyclone Fleet Issue"));
        Assert.True(result.HostileCount < 10);
    }

    [Fact]
    public void MoonNumbers_AreNotCounts()
    {
        var result = Final("D-P1EH VIII - Moon 14 neutral metenox");

        Assert.Equal(0, result.HostileCount);
    }

    [Theory]
    [InlineData("D-P1EH Hurrican FI", "Hurricane Fleet Issue")]
    [InlineData("D-P1EH 4 oracle navy", "Oracle Navy Issue")]
    [InlineData("D-P1EH cyclone fleet", "Cyclone Fleet Issue")]
    public void FleetAndNavyShorthand_ResolvesToTheHull(string message, string ship)
    {
        var result = Final(message);

        Assert.True(ShipCount(result, ship) >= 1);
        Assert.Empty(result.HostileNames);
    }

    [Fact]
    public void CalloutAfterAName_IsNotPartOfIt()
    {
        var result = Parser.Parse("D-P1EH +2  Lexxo Kapran  Umbra808 Nakamt NV");

        Assert.DoesNotContain("Umbra808 Nakamt NV", result.HostileNameCandidates, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Umbra808 Nakamt", result.HostileNameCandidates, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClearReport_HasNoHostiles()
    {
        var result = Final("D-P1EH* clr", "Someone");

        Assert.True(result.IsClear);
        Assert.Equal(0, result.HostileCount);
        Assert.Empty(result.HostileNames);
    }
}
