using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Hisa.Core.Models;
using Hisa.Core.Theming;

namespace Hisa.Rendering.Controls;

public sealed partial class MapControl
{
    public static readonly StyledProperty<MapRenderTheme?> AppearanceProperty =
        AvaloniaProperty.Register<MapControl, MapRenderTheme?>(nameof(Appearance));

    private MapRenderTheme _appearance = MapRenderTheme.Default;
    public MapRenderTheme Appearance
    {
        get => _appearance;
        set => SetValue(AppearanceProperty, value);
    }

    private void RefreshAppearance()
    {
        _appearance = GetValue(AppearanceProperty) ?? MapRenderTheme.Default;
        _universeSceneRevision++;
        DisposeStaticLayer();
        DisposeUniverseFrameLayer();
        _universeLinkDrawing = null;
        _territoryLabelCache.Clear();
        _universeSecurityIndex = null;
        _universeIndicatorLabelSizes.Clear();
        _nodeLabelCache.Clear();
        _nodeSecondaryLabelCache.Clear();
        _regionLabelCache.Clear();
        _indicatorOverlapCache.Clear();
        _overlayOverlapCache.Clear();
        _mapTextCache.Clear();
        _mapTextCache.Family = Appearance.Family;
        _brushCache.Clear();
        _penCache.Clear();
        _worldPenCache.Clear();
        _highlightBuiltGraph = null;
        _cachedJumpRouteNodeIds = null;
        if (UseUniverseFastPath()) ScheduleUniverseIdleBake(resetDeadline: true);
        InvalidateMap();
    }

    public sealed class MapRenderTheme
    {
        // Avalonia pens belong to their creating dispatcher. Standalone controls may be
        // hosted on different UI threads. Never create drawing resources in a static initializer.
        [ThreadStatic] private static MapRenderTheme? _default;
        internal static MapRenderTheme Default => _default ??= new(ThemeCatalog.Resolve(ThemeCatalog.BuiltIn(ThemeCatalog.Legacy)));
        private readonly Dictionary<string, ImmutableSolidColorBrush> _brushes;
        internal IBrush B(string key) => _brushes[key];
        internal Color C(string key) => _brushes[key].Color;
        // Zones 1 to 4 have their own color; zone 5 covers 20 LY and beyond, like AnsiblexZones.ColorHex.
        internal Color AnsiblexZone(int zone) => C($"Ansiblex.Zone{(zone is >= 1 and <= 4 ? zone : 5)}");
        private readonly Dictionary<Color, Color> _readable = [];
        internal Color Readable(Color color)
        {
            if (_readable.TryGetValue(color, out var result)) return result;
            if (_readable.Count >= 1024) _readable.Clear();
            return _readable[color] = MapTypography.ReadableColor(color, C("Labels.Background"));
        }
        internal readonly FontFamily Family;
        internal readonly double LabelSize, SecondarySize, TooltipSize, FillOpacity, LineScale;
        internal readonly bool Light, ClassicRoute;
        internal readonly IBrush Primary, Secondary, Region, ProbeSelection;
        internal readonly IBrush BackgroundBrush;
        internal readonly Pen LinksPen;
        internal readonly Pen SameConstellationPen;
        internal readonly Pen SameRegionPen;
        internal readonly Pen CrossRegionPen;
        internal readonly Pen HighlightedDefaultPen;
        internal readonly Pen HighlightedSameConstellationPen;
        internal readonly Pen HighlightedSameRegionPen;
        internal readonly Pen HighlightedCrossRegionPen;
        internal readonly Color SelectionAccent;
        internal readonly Pen HighlightedConstellationPen;
        internal readonly Pen RegionEmphasisDefaultPen;
        internal readonly Pen RegionEmphasisSameConstellationPen;
        internal readonly Pen RegionEmphasisSameRegionPen;
        internal readonly Pen RegionEmphasisCrossRegionPen;
        internal readonly IBrush SelectedBrush;
        internal readonly IBrush HoveredBrush;
        internal readonly IBrush RegionSelectedBrush;
        internal readonly IBrush EditorMissingConnectionBrush;
        internal readonly Pen MissingConnectionRingPen;
        internal readonly Pen JumpRangeInRangeRingPen;
        internal readonly Pen JumpRangeOriginOutlinePen;
        internal readonly Pen JumpRangeOriginRingPen;
        internal readonly Pen LyCoverageCoveredRingPen;
        internal readonly Pen LyCoverageUncoveredRingPen;
        internal readonly Pen JumpRoutePathPen;
        internal readonly Pen JumpRouteStopRingPen;
        internal readonly Pen JumpRouteSkippedRingPen;
        internal readonly Pen IntelRingPen;
        internal readonly Pen AnsiblexLinkPen;
        internal readonly Pen AnsiblexHighlightedLinkPen;
        internal readonly Pen[] AnsiblexZonePens;
        internal readonly Pen[] AnsiblexZoneHighlightPens;
        internal readonly Pen AnsiblexCapitalRingPen;
        internal readonly Color AnimatedSameConstellationColor;
        internal readonly Color AnimatedSameRegionColor;
        internal readonly Color AnimatedCrossRegionColor;
        internal readonly Color AnimatedDefaultLinkColor;
        internal readonly Color AnimatedAnsiblexColor;
        internal readonly IBrush JumpRouteNumberFillBrush;
        internal readonly IBrush JumpRouteNumberTextBrush;
        internal readonly IBrush EditorCrossRegionConnectorBrush;
        internal readonly IBrush NodeHoleBrush;
        internal readonly IBrush NodeLabelBackgroundBrush;
        internal readonly IBrush TooltipBackgroundBrush;
        internal readonly IBrush HoverOverlayBackgroundBrush;
        internal readonly Pen NodeOutlinePen;
        internal readonly IBrush VoronoiBorderBrush;
        internal readonly Pen TooltipBorderPen;
        internal readonly Pen HoverOverlayBorderPen;
        internal readonly IBrush EmptyTextBrush;
        internal readonly Color SovCampaignDefenderColor;
        internal readonly Color FriendlyIntelColor;
        internal readonly Color SovCampaignAttackerColor;
        internal readonly Color SovCampaignNeutralColor;
        internal readonly IBrush AnsiblexDirectionArrowBrush;
        internal readonly Pen AnsiblexDirectionArrowPen;
        internal readonly Color ThreatTrailColor;
        internal readonly Color ThreatTrailCasingColor;
        internal readonly IBrush OverlayTextBrush;
        internal readonly IBrush OverlayAgeBrush;
        internal readonly IBrush OverlayMutedBrush;

        public MapRenderTheme(ResolvedTheme theme)
        {
            _brushes = theme.Values.Where(p => p.Value.StartsWith('#')).ToDictionary(p => p.Key,
                p => new ImmutableSolidColorBrush(Color.Parse(p.Value)));
            Light = theme.Light;
            ClassicRoute = theme["Connections.Route"] == ThemeCatalog.Tokens["Connections.Route"].Legacy;
            Family = theme["Labels.Family"] == "Inter" ? MapTypography.Family : new FontFamily(theme["Labels.Family"]);
            LabelSize = theme.Number("Labels.Size");
            SecondarySize = theme.Number("Labels.SecondarySize");
            TooltipSize = theme.Number("Labels.TooltipSize");
            FillOpacity = theme.Number("Map.FillOpacity");
            ProbeSelection = B("Map.SelectionFill");
            Primary = B("Labels.Primary");
            Secondary = B("Labels.Secondary");
            Region = B("Labels.Region");
            var scale = LineScale = theme.Number("Connections.Scale");
            BackgroundBrush = B("Map.Canvas");
            LinksPen = new(B("Connections.Default"), 1 * scale);
            SameConstellationPen = new(B("Connections.Constellation"), 1.1 * scale);
            SameRegionPen = new(B("Connections.Region"), 1.1 * scale);
            CrossRegionPen = new(B("Connections.CrossRegion"), 1.1 * scale);
            HighlightedDefaultPen = new(B("Connections.Highlight"), 1.6 * scale);
            HighlightedSameConstellationPen = new(B("Connections.HighlightConstellation"), 1.6 * scale);
            HighlightedSameRegionPen = new(B("Connections.HighlightRegion"), 1.6 * scale);
            HighlightedCrossRegionPen = new(B("Connections.HighlightCrossRegion"), 1.6 * scale);
            SelectionAccent = C("Map.Selected");
            HighlightedConstellationPen = new(new ImmutableSolidColorBrush(SelectionAccent), 1.7 * scale);
            RegionEmphasisDefaultPen = new(B("Connections.Highlight"), 1.8 * scale);
            RegionEmphasisSameConstellationPen = new(B("Connections.HighlightConstellation"), 1.8 * scale);
            RegionEmphasisSameRegionPen = new(B("Connections.HighlightRegion"), 1.8 * scale);
            RegionEmphasisCrossRegionPen = new(B("Connections.HighlightCrossRegion"), 1.8 * scale);
            SelectedBrush = new ImmutableSolidColorBrush(SelectionAccent);
            HoveredBrush = B("Map.Hover");
            RegionSelectedBrush = B("Map.RegionSelected");
            EditorMissingConnectionBrush = B("Status.Error");
            MissingConnectionRingPen = new(
                B("Connections.Missing"),
                1.8,
                dashStyle: new DashStyle([1.2, 2.4], 0));
            JumpRangeInRangeRingPen = new(
                B("Connections.Range"),
                1.9,
                dashStyle: new DashStyle([2.2, 2.6], 0));
            JumpRangeOriginOutlinePen = new(B("Map.Canvas"), 4.5);
            JumpRangeOriginRingPen = new(
                B("Connections.Origin"),
                2.7,
                dashStyle: new DashStyle([2.4, 1.5], 0));
            LyCoverageCoveredRingPen = new(
                B("Connections.Covered"),
                2.0,
                dashStyle: new DashStyle([2.0, 2.2], 0));
            LyCoverageUncoveredRingPen = new(
                B("Connections.Skipped"),
                2.0,
                dashStyle: new DashStyle([1.6, 1.6], 0));
            JumpRoutePathPen = new(B("Connections.Route"), 2.2 * scale);
            JumpRouteStopRingPen = new(
                B("Connections.Route"),
                1.8,
                dashStyle: new DashStyle([2.0, 2.0], 0));
            JumpRouteSkippedRingPen = new(B("Connections.Skipped"), 2.1);
            IntelRingPen = new(
                B("Status.Warning"),
                2.2,
                dashStyle: new DashStyle([2.2, 1.8], 0));
            AnsiblexLinkPen = new(
            B("Connections.Ansiblex"), 1.5 * scale,
                dashStyle: new DashStyle([4.2, 2.8], 0));
            AnsiblexHighlightedLinkPen = new(
            B("Connections.AnsiblexActive"), 2.0 * scale,
                dashStyle: new DashStyle([4.2, 2.8], 0));
            AnsiblexZonePens = CreateAnsiblexZonePens(this, 1.5 * scale, 0);
            AnsiblexZoneHighlightPens = CreateAnsiblexZonePens(this, 2.0 * scale, 0.35);
            AnsiblexCapitalRingPen = new(
            B("Connections.Origin"), 1.8 * scale,
                dashStyle: new DashStyle([2.0, 1.6], 0));
            AnimatedSameConstellationColor = C("Connections.HighlightConstellation");
            AnimatedSameRegionColor = C("Connections.HighlightRegion");
            AnimatedCrossRegionColor = C("Connections.HighlightCrossRegion");
            AnimatedDefaultLinkColor = C("Connections.Highlight");
            AnimatedAnsiblexColor = C("Connections.AnsiblexActive");
            JumpRouteNumberFillBrush = B("Connections.Route");
            JumpRouteNumberTextBrush = B("Connections.RouteText");
            EditorCrossRegionConnectorBrush = B("Connections.CrossRegion");
            NodeHoleBrush = B("Map.Canvas");
            NodeLabelBackgroundBrush = B("Labels.Background");
            TooltipBackgroundBrush = B("Labels.Tooltip");
            HoverOverlayBackgroundBrush = B("Labels.Overlay");
            NodeOutlinePen = new(B("Map.Outline"), 1.1);
            VoronoiBorderBrush = B("Map.Canvas");
            TooltipBorderPen = new(B("Labels.Border"), 1);
            HoverOverlayBorderPen = new(B("Labels.OverlayBorder"), 1);
            EmptyTextBrush = B("Labels.Secondary");
            SovCampaignDefenderColor = C("Overlay.Defender");
            FriendlyIntelColor = C("Status.Friendly");
            SovCampaignAttackerColor = C("Overlay.Attacker");
            SovCampaignNeutralColor = C("Overlay.Neutral");
            AnsiblexDirectionArrowBrush = B("Labels.Primary");
            AnsiblexDirectionArrowPen = new(B("Map.Canvas"), 1.15 * scale);
            ThreatTrailColor = C("Threat.Trail");
            ThreatTrailCasingColor = C("Map.Canvas");
            OverlayTextBrush = B("Labels.Primary");
            OverlayAgeBrush = B("Labels.Secondary");
            OverlayMutedBrush = B("Labels.Secondary");
        }
    }
}
