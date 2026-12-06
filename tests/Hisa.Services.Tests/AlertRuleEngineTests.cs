using Hisa.Core.Models;
using Hisa.Services.Alerts;
using Hisa.Services.Routing;

namespace Hisa.Services.Tests;

public sealed class AlertRuleEngineTests
{
    [Fact]
    public void Evaluate_ClearIntelReport_IsSuppressedByDefault()
    {
        var result = EvaluateClearIntelReport(showClearIntelReports: false);

        Assert.Empty(result);
    }

    [Fact]
    public void Evaluate_ClearIntelReport_IsIncludedWhenRuleOptsIn()
    {
        var result = EvaluateClearIntelReport(showClearIntelReports: true);

        Assert.Single(result);
    }

    [Fact]
    public void Evaluate_DuplicateIntelAlert_IsOnlyEmittedOnce()
    {
        var engine = new AlertRuleEngine(new DijkstraRouteDistanceService());
        var request = CreateIntelRequest("intel:30000142:2026-06-02T12:00:00.0000000Z:Intel:Scout:GPLB-C Crytopox Haakario nv");

        var first = engine.Evaluate(request);
        var duplicate = engine.Evaluate(request);

        Assert.Single(first);
        Assert.Empty(duplicate);
    }

    [Fact]
    public void Evaluate_DistinctIntelAlerts_AreBothEmitted()
    {
        var engine = new AlertRuleEngine(new DijkstraRouteDistanceService());

        var first = engine.Evaluate(CreateIntelRequest("intel:30000142:2026-06-02T12:00:00.0000000Z:Intel:Scout:GPLB-C Crytopox Haakario nv"));
        var second = engine.Evaluate(CreateIntelRequest("intel:30000142:2026-06-02T12:00:05.0000000Z:Intel:Scout:GPLB-C Crytopox Haakario nv"));

        Assert.Single(first);
        Assert.Single(second);
    }

    [Fact]
    public void Evaluate_OverlappingJumpRules_UsesTheTightestMatchingRule()
    {
        var result = new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(CreateOverlappingJumpRulesRequest());

        var triggered = Assert.Single(result);
        Assert.Equal("one-jump", triggered.RuleId);
    }

    [Fact]
    public void Evaluate_EquallySpecificRules_UsesListOrder()
    {
        var request = CreateOverlappingJumpRulesRequest();
        request = new AlertEvaluationRequest
        {
            Rules =
            [
                new AlertRule { Id = "first", Name = "First", ScopeMode = AlertLocationScopeMode.AnyTrackedCharacter, DistanceMode = AlertDistanceMode.MaxJumps, MaxJumps = 5 },
                new AlertRule { Id = "second", Name = "Second", ScopeMode = AlertLocationScopeMode.AnyTrackedCharacter, DistanceMode = AlertDistanceMode.MaxJumps, MaxJumps = 5 }
            ],
            SourceEvent = request.SourceEvent,
            Graph = request.Graph,
            CharacterLocationsByCharacterId = request.CharacterLocationsByCharacterId
        };

        var result = new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(request);

        var triggered = Assert.Single(result);
        Assert.Equal("first", triggered.RuleId);
    }

    [Fact]
    public void Evaluate_IntelTextMatch_OverridesGeneralIntelRule()
    {
        var result = new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(new AlertEvaluationRequest
        {
            Rules =
            [
                new AlertRule { Id = "general", Name = "General", EventType = AlertEventType.IntelReport },
                new AlertRule { Id = "phrase", Name = "Phrase", EventType = AlertEventType.IntelTextMatch, TextPattern = "capsuleer spotted" }
            ],
            SourceEvent = new AlertSourceEvent
            {
                EventType = AlertEventType.IntelReport,
                TimestampUtc = DateTime.UtcNow,
                SolarSystemId = 42,
                Summary = "CAPSULEER spotted near the gate"
            },
            Graph = null,
            CharacterLocationsByCharacterId = new Dictionary<int, long>()
        });

        Assert.Equal("phrase", Assert.Single(result).RuleId);
    }

    [Fact]
    public void Evaluate_IntelTextMatch_InvalidRegexDoesNotTrigger()
    {
        var result = new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(new AlertEvaluationRequest
        {
            Rules = [new AlertRule { Id = "regex", Name = "Regex", EventType = AlertEventType.IntelTextMatch, TextPattern = "[", UseRegex = true }],
            SourceEvent = new AlertSourceEvent { EventType = AlertEventType.IntelReport, TimestampUtc = DateTime.UtcNow, SolarSystemId = 42, Summary = "anything" },
            Graph = null,
            CharacterLocationsByCharacterId = new Dictionary<int, long>()
        });

        Assert.Empty(result);
    }

    [Fact]
    public void Evaluate_SelectedRegions_OnlyMatchesConfiguredRegions()
    {
        var rule = new AlertRule
        {
            Id = "regions",
            Name = "Regions",
            EventType = AlertEventType.StormSpawn,
            ScopeMode = AlertLocationScopeMode.SelectedRegions,
            RegionIds = [10000002, 10000043]
        };
        var engine = new AlertRuleEngine(new DijkstraRouteDistanceService());

        var matching = engine.Evaluate(new AlertEvaluationRequest
        {
            Rules = [rule],
            SourceEvent = new AlertSourceEvent { EventType = AlertEventType.StormSpawn, TimestampUtc = DateTime.UtcNow, SolarSystemId = 1, RegionId = 10000043 },
            Graph = null,
            CharacterLocationsByCharacterId = new Dictionary<int, long>()
        });
        var nonMatching = engine.Evaluate(new AlertEvaluationRequest
        {
            Rules = [rule],
            SourceEvent = new AlertSourceEvent { EventType = AlertEventType.StormSpawn, TimestampUtc = DateTime.UtcNow, SolarSystemId = 2, RegionId = 10000069 },
            Graph = null,
            CharacterLocationsByCharacterId = new Dictionary<int, long>()
        });

        Assert.Single(matching);
        Assert.Empty(nonMatching);
    }

    [Fact]
    public void Evaluate_JumpCount_UsesSpecificCharacterEvenWhenAnotherIsCloser()
    {
        var graph = CreateChainGraph();
        var result = new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(new AlertEvaluationRequest
        {
            Rules =
            [
                new AlertRule
                {
                    Id = "specific",
                    Name = "Specific",
                    ScopeMode = AlertLocationScopeMode.SpecificCharacters,
                    CharacterIds = [1],
                    DistanceMode = AlertDistanceMode.Any
                }
            ],
            SourceEvent = new AlertSourceEvent
            {
                EventType = AlertEventType.IntelReport,
                TimestampUtc = DateTime.UtcNow,
                SolarSystemId = 3,
                DedupeKey = "jump-specific"
            },
            Graph = graph,
            RoutingGraph = graph,
            CharacterLocationsByCharacterId = new Dictionary<int, long> { [1] = 1, [2] = 3 }
        });

        Assert.Equal(2, Assert.Single(result).JumpCount);
    }

    [Fact]
    public void Evaluate_JumpCount_UsesClosestTrackedCharacter()
    {
        var graph = CreateChainGraph();
        var result = new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(new AlertEvaluationRequest
        {
            Rules =
            [
                new AlertRule
                {
                    Id = "any",
                    Name = "Any",
                    ScopeMode = AlertLocationScopeMode.AnyTrackedCharacter,
                    DistanceMode = AlertDistanceMode.Any
                }
            ],
            SourceEvent = new AlertSourceEvent
            {
                EventType = AlertEventType.IntelReport,
                TimestampUtc = DateTime.UtcNow,
                SolarSystemId = 3,
                DedupeKey = "jump-closest"
            },
            Graph = graph,
            RoutingGraph = graph,
            CharacterLocationsByCharacterId = new Dictionary<int, long> { [1] = 1, [2] = 2 }
        });

        Assert.Equal(1, Assert.Single(result).JumpCount);
    }

    [Fact]
    public void Evaluate_JumpCount_SameSystemIsZero()
    {
        var graph = CreateChainGraph();
        var result = new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(new AlertEvaluationRequest
        {
            Rules =
            [
                new AlertRule
                {
                    Id = "zero",
                    Name = "Zero",
                    ScopeMode = AlertLocationScopeMode.Global
                }
            ],
            SourceEvent = new AlertSourceEvent
            {
                EventType = AlertEventType.IntelReport,
                TimestampUtc = DateTime.UtcNow,
                SolarSystemId = 2,
                DedupeKey = "jump-zero"
            },
            Graph = graph,
            RoutingGraph = graph,
            CharacterLocationsByCharacterId = new Dictionary<int, long> { [9] = 2 }
        });

        Assert.Equal(0, Assert.Single(result).JumpCount);
    }

    [Fact]
    public void Evaluate_JumpCount_OmittedWhenNoCharacterLocation()
    {
        var graph = CreateChainGraph();
        var result = new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(new AlertEvaluationRequest
        {
            Rules = [new AlertRule { Id = "global", Name = "Global", ScopeMode = AlertLocationScopeMode.Global }],
            SourceEvent = new AlertSourceEvent
            {
                EventType = AlertEventType.IntelReport,
                TimestampUtc = DateTime.UtcNow,
                SolarSystemId = 2,
                DedupeKey = "jump-none"
            },
            Graph = graph,
            RoutingGraph = graph,
            CharacterLocationsByCharacterId = new Dictionary<int, long>()
        });

        Assert.Null(Assert.Single(result).JumpCount);
    }

    private static IReadOnlyList<AlertTriggered> EvaluateClearIntelReport(bool showClearIntelReports)
    {
        var engine = new AlertRuleEngine(new DijkstraRouteDistanceService());
        return engine.Evaluate(new AlertEvaluationRequest
        {
            Rules =
            [
                new AlertRule
                {
                    Id = "intel-rule",
                    Name = "Intel",
                    EventType = AlertEventType.IntelReport,
                    ShowClearIntelReports = showClearIntelReports
                }
            ],
            SourceEvent = new AlertSourceEvent
            {
                EventType = AlertEventType.IntelReport,
                TimestampUtc = DateTime.UtcNow,
                SolarSystemId = 30000142,
                IsClearIntelReport = true
            },
            Graph = null,
            CharacterLocationsByCharacterId = new Dictionary<int, long>()
        });
    }

    [Theory]
    [InlineData(AlertEventType.ThreatSighting, true, 10, true)]   // watchlisted pilot -> watchlist rule
    [InlineData(AlertEventType.ThreatSighting, false, 95, false)] // high score alone never fires the watchlist rule
    [InlineData(AlertEventType.ThreatScore, false, 80, true)]     // score met
    [InlineData(AlertEventType.ThreatScore, false, 60, false)]    // score not met
    [InlineData(AlertEventType.ThreatScore, true, 10, false)]     // watchlisted but low score -> no score alert
    public void Evaluate_ThreatRules_WatchlistAndScoreAreSeparate(AlertEventType ruleType, bool watchlisted, int score, bool expected)
    {
        // The app emits one event per rule kind, so each source event carries the matching type.
        var result = new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(
            CreateThreatRequest([ThreatRule("rule", ruleType, AlertLocationScopeMode.Global)], ruleType, watchlisted, score));

        Assert.Equal(expected, result.Count == 1);
    }

    [Fact]
    public void Evaluate_ThreatEvents_AreMatchedOnlyByTheirOwnRuleKind()
    {
        var rules = new[]
        {
            ThreatRule("watch", AlertEventType.ThreatSighting, AlertLocationScopeMode.Global),
            ThreatRule("score", AlertEventType.ThreatScore, AlertLocationScopeMode.Global)
        };
        var engine = new AlertRuleEngine(new DijkstraRouteDistanceService());

        // A watchlisted, high-score pilot: the per-pilot event goes to the watchlist rule,
        // the per-report score event goes to the score rule.
        var watchHit = Assert.Single(engine.Evaluate(CreateThreatRequest(rules, AlertEventType.ThreatSighting, true, 95)));
        var scoreHit = Assert.Single(engine.Evaluate(CreateThreatRequest(rules, AlertEventType.ThreatScore, true, 95)));

        Assert.Equal("watch", watchHit.RuleId);
        Assert.Equal("score", scoreHit.RuleId);
    }

    [Theory]
    [InlineData(30000142L, true)]  // inside the open map
    [InlineData(30002187L, false)] // outside the open map
    public void Evaluate_OpenMapScope_FollowsTheOpenMapFilter(long systemId, bool expected)
    {
        var openMap = new HashSet<long> { 30000142 };
        var request = CreateThreatRequest(
            [ThreatRule("watch", AlertEventType.ThreatSighting, AlertLocationScopeMode.OpenMap)],
            AlertEventType.ThreatSighting, true, 0, systemId, openMap.Contains);

        var result = new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(request);

        Assert.Equal(expected, result.Count == 1);
    }

    [Fact]
    public void Evaluate_OpenMapScope_WithNoFilter_MatchesEverywhere()
    {
        var request = CreateThreatRequest(
            [ThreatRule("watch", AlertEventType.ThreatSighting, AlertLocationScopeMode.OpenMap)],
            AlertEventType.ThreatSighting, true, 0, 30002187, openMapFilter: null);

        Assert.Single(new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(request));
    }

    [Fact]
    public void Evaluate_OpenMapScope_AppliesToNonThreatEventsToo()
    {
        var request = new AlertEvaluationRequest
        {
            Rules = [new AlertRule { Id = "intel", Name = "Intel", EventType = AlertEventType.IntelReport, ScopeMode = AlertLocationScopeMode.OpenMap }],
            SourceEvent = new AlertSourceEvent { EventType = AlertEventType.IntelReport, TimestampUtc = DateTime.UtcNow, SolarSystemId = 30002187, DedupeKey = "intel-open-map" },
            Graph = null,
            CharacterLocationsByCharacterId = new Dictionary<int, long>(),
            OpenMapFilter = id => id == 30000142
        };

        Assert.Empty(new AlertRuleEngine(new DijkstraRouteDistanceService()).Evaluate(request));
    }

    [Fact]
    public void Migrate_MixedGlobalRule_SplitsIntoOpenMapWatchlistAndScoreRules()
    {
        var old = new AlertRule
        {
            Id = "old", Name = "Threats", EventType = AlertEventType.ThreatSighting, ScopeMode = AlertLocationScopeMode.Global,
            ThreatIncludeWatchlist = true, ThreatMinimumScore = 60, CooldownSeconds = 45,
            Actions = [AlertActionType.ShowPopup, AlertActionType.PlaySound]
        };
        var intel = new AlertRule { Id = "intel", Name = "Intel", EventType = AlertEventType.IntelReport };

        var result = ThreatAlertRuleMigration.Migrate([intel, old]);

        Assert.Equal(3, result.Count);
        Assert.Same(intel, result[0]);
        var watch = result.Single(r => r.EventType == AlertEventType.ThreatSighting);
        var score = result.Single(r => r.EventType == AlertEventType.ThreatScore);
        Assert.Equal("old", watch.Id);
        Assert.Equal(0, watch.ThreatMinimumScore);
        Assert.Equal(AlertLocationScopeMode.OpenMap, watch.ScopeMode);
        Assert.NotEqual("old", score.Id);
        Assert.Equal(60, score.ThreatMinimumScore);
        Assert.Equal(AlertLocationScopeMode.OpenMap, score.ScopeMode);
        Assert.Equal(45, score.CooldownSeconds);
        Assert.Equal(old.Actions, score.Actions);
    }

    [Fact]
    public void Migrate_ScoreOnlyRule_BecomesScoreRuleAndKeepsItsScope()
    {
        var old = new AlertRule
        {
            Id = "old", Name = "Big threats", EventType = AlertEventType.ThreatSighting, ScopeMode = AlertLocationScopeMode.SelectedRegions,
            RegionIds = [10000060], ThreatIncludeWatchlist = false, ThreatMinimumScore = 80
        };

        var rule = Assert.Single(ThreatAlertRuleMigration.Migrate([old]));

        Assert.Equal("old", rule.Id);
        Assert.Equal(AlertEventType.ThreatScore, rule.EventType);
        Assert.Equal(AlertLocationScopeMode.SelectedRegions, rule.ScopeMode);
        Assert.Equal([10000060], rule.RegionIds);
        Assert.Equal(80, rule.ThreatMinimumScore);
    }

    [Fact]
    public void Migrate_WatchlistOnlyRule_SeedsDefaultHighThreatRule()
    {
        var old = new AlertRule
        {
            Id = "old", Name = "Watchlist pilot seen", EventType = AlertEventType.ThreatSighting, ScopeMode = AlertLocationScopeMode.Global
        };

        var result = ThreatAlertRuleMigration.Migrate([old]);

        Assert.Equal(2, result.Count);
        Assert.Equal(AlertLocationScopeMode.OpenMap, result[0].ScopeMode);
        var seeded = result[1];
        Assert.Equal("High-threat pilot seen", seeded.Name);
        Assert.Equal(AlertEventType.ThreatScore, seeded.EventType);
        Assert.Equal(AlertLocationScopeMode.OpenMap, seeded.ScopeMode);
        Assert.Equal(75, seeded.ThreatMinimumScore);
        Assert.Equal(60, seeded.CooldownSeconds);
        Assert.Equal([AlertActionType.ShowPopup, AlertActionType.PlaySound], seeded.Actions);
    }

    private static AlertRule ThreatRule(string id, AlertEventType eventType, AlertLocationScopeMode scope) => new()
    {
        Id = id, Name = id, EventType = eventType, ScopeMode = scope,
        ThreatMinimumScore = eventType == AlertEventType.ThreatScore ? 75 : 0
    };

    private static AlertEvaluationRequest CreateThreatRequest(
        IReadOnlyList<AlertRule> rules, AlertEventType sourceType, bool watchlisted, int score,
        long systemId = 30000142, Func<long, bool>? openMapFilter = null) => new()
    {
        Rules = rules,
        SourceEvent = new AlertSourceEvent
        {
            EventType = sourceType, TimestampUtc = DateTime.UtcNow, SolarSystemId = systemId,
            DedupeKey = $"threat:{sourceType}:{watchlisted}:{score}:{systemId}",
            ThreatPilotName = "Some FC", ThreatScore = score, ThreatWatchlisted = watchlisted
        },
        Graph = null,
        CharacterLocationsByCharacterId = new Dictionary<int, long>(),
        OpenMapFilter = openMapFilter
    };

    private static AlertEvaluationRequest CreateIntelRequest(string dedupeKey)
    {
        return new AlertEvaluationRequest
        {
            Rules =
            [
                new AlertRule
                {
                    Id = "intel-rule",
                    Name = "Intel",
                    EventType = AlertEventType.IntelReport
                }
            ],
            SourceEvent = new AlertSourceEvent
            {
                EventType = AlertEventType.IntelReport,
                TimestampUtc = DateTime.UtcNow,
                SolarSystemId = 30000142,
                DedupeKey = dedupeKey
            },
            Graph = null,
            CharacterLocationsByCharacterId = new Dictionary<int, long>()
        };
    }

    private static AlertEvaluationRequest CreateOverlappingJumpRulesRequest()
    {
        var graph = new MapGraph
        {
            Nodes =
            [
                new MapNode { Id = 1, Name = "Home", X = 0, Y = 0 },
                new MapNode { Id = 2, Name = "One jump", X = 1, Y = 0 }
            ],
            Links = [new MapLink { FromId = 1, ToId = 2 }]
        };

        return new AlertEvaluationRequest
        {
            Rules =
            [
                new AlertRule { Id = "five-jump", Name = "Five", ScopeMode = AlertLocationScopeMode.AnyTrackedCharacter, DistanceMode = AlertDistanceMode.MaxJumps, MaxJumps = 5 },
                new AlertRule { Id = "one-jump", Name = "One", ScopeMode = AlertLocationScopeMode.AnyTrackedCharacter, DistanceMode = AlertDistanceMode.MaxJumps, MaxJumps = 1 }
            ],
            SourceEvent = new AlertSourceEvent { EventType = AlertEventType.IntelReport, TimestampUtc = DateTime.UtcNow, SolarSystemId = 2 },
            Graph = graph,
            CharacterLocationsByCharacterId = new Dictionary<int, long> { [7] = 1 }
        };
    }

    private static MapGraph CreateChainGraph()
    {
        return new MapGraph
        {
            Nodes =
            [
                new MapNode { Id = 1, Name = "A", X = 0, Y = 0 },
                new MapNode { Id = 2, Name = "B", X = 1, Y = 0 },
                new MapNode { Id = 3, Name = "C", X = 2, Y = 0 }
            ],
            Links =
            [
                new MapLink { FromId = 1, ToId = 2 },
                new MapLink { FromId = 2, ToId = 3 }
            ]
        };
    }
}
