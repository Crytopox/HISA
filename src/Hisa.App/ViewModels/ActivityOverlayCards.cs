namespace Hisa.App;

public sealed class IntelOverlayHostileCard : System.ComponentModel.INotifyPropertyChanged
{
    private string _name = string.Empty;
    private Avalonia.Media.Imaging.Bitmap? _portraitBitmap;
    private Avalonia.Media.Imaging.Bitmap? _corporationBitmap;
    private Avalonia.Media.Imaging.Bitmap? _allianceBitmap;
    private Avalonia.Media.Imaging.Bitmap? _shipBitmap;
    private int? _corporationId;
    private int? _allianceId;
    private string _corporationTicker = string.Empty;
    private string _allianceTicker = string.Empty;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private static readonly Avalonia.Media.IBrush PendingThreatBrush =
        new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Avalonia.Media.Color.Parse("#3A4558"));
    private string _threatChipText = string.Empty;
    private Avalonia.Media.IBrush _threatChipBrush = PendingThreatBrush;
    private string _threatChipTooltip = string.Empty;

    /// <summary>Reported hostile (not a killmail victim): gets a threat chip once the tracker knows them.</summary>
    public bool IsThreatTracked { get; init; }

    /// <summary>Compact score next to the portrait: number, "…" while profiling, ★ for watchlisted pilots.</summary>
    public string ThreatChipText => _threatChipText;
    public Avalonia.Media.IBrush ThreatChipBrush => _threatChipBrush;
    public string ThreatChipTooltip => _threatChipTooltip;
    public bool HasThreatChip => _threatChipText.Length > 0;

    public void SetThreatChip(string text, Avalonia.Media.IBrush? brush, string tooltip)
    {
        brush ??= PendingThreatBrush;
        if (_threatChipText == text && ReferenceEquals(_threatChipBrush, brush) && _threatChipTooltip == tooltip) return;
        _threatChipText = text;
        _threatChipBrush = brush;
        _threatChipTooltip = tooltip;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ThreatChipText)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ThreatChipBrush)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ThreatChipTooltip)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasThreatChip)));
    }

    public required string Name
    {
        get => _name;
        set
        {
            if (!string.Equals(_name, value, StringComparison.Ordinal))
            {
                _name = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Name)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PortraitFallbackText)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(TooltipText)));
            }
        }
    }
    public int? CharacterId { get; set; }
    public int? CorporationId
    {
        get => _corporationId;
        set
        {
            if (_corporationId != value)
            {
                _corporationId = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CorporationId)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasCorporation)));
            }
        }
    }
    public int? AllianceId
    {
        get => _allianceId;
        set
        {
            if (_allianceId != value)
            {
                _allianceId = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AllianceId)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasAlliance)));
            }
        }
    }
    public bool HasCorporation => CorporationId is not null && CorporationBitmap is not null;
    public bool HasAlliance => AllianceId is not null && AllianceBitmap is not null;
    public bool HasPortraitBitmap => PortraitBitmap is not null;
    public bool HasNoPortraitBitmap => PortraitBitmap is null;
    public string CorporationTicker
    {
        get => _corporationTicker;
        set
        {
            if (!string.Equals(_corporationTicker, value, StringComparison.Ordinal))
            {
                _corporationTicker = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CorporationTicker)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(MembershipTickerSummary)));
            }
        }
    }
    public string AllianceTicker
    {
        get => _allianceTicker;
        set
        {
            if (!string.Equals(_allianceTicker, value, StringComparison.Ordinal))
            {
                _allianceTicker = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AllianceTicker)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(MembershipTickerSummary)));
            }
        }
    }
    public string MembershipTickerSummary
    {
        get
        {
            var corporation = string.IsNullOrWhiteSpace(CorporationTicker) ? null : $"[{CorporationTicker}]";
            var alliance = string.IsNullOrWhiteSpace(AllianceTicker) ? null : $"[{AllianceTicker}]";
            return string.Join("  ", new[] { corporation, alliance }.Where(x => x is not null));
        }
    }
    public string PortraitFallbackText => string.IsNullOrWhiteSpace(Name)
        ? "?"
        : Name.Trim()[..1].ToUpperInvariant();
    public string TooltipText => string.IsNullOrWhiteSpace(ShipDisplayName) || ShipDisplayName == "Unknown"
        ? Name
        : $"{Name}\n{ShipDisplayName}";
    public Avalonia.Media.Imaging.Bitmap? PortraitBitmap
    {
        get => _portraitBitmap;
        set
        {
            if (!ReferenceEquals(_portraitBitmap, value))
            {
                _portraitBitmap = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PortraitBitmap)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasPortraitBitmap)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasNoPortraitBitmap)));
            }
        }
    }
    public Avalonia.Media.Imaging.Bitmap? CorporationBitmap
    {
        get => _corporationBitmap;
        set
        {
            if (!ReferenceEquals(_corporationBitmap, value))
            {
                _corporationBitmap = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CorporationBitmap)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasCorporation)));
            }
        }
    }
    public Avalonia.Media.Imaging.Bitmap? AllianceBitmap
    {
        get => _allianceBitmap;
        set
        {
            if (!ReferenceEquals(_allianceBitmap, value))
            {
                _allianceBitmap = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AllianceBitmap)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasAlliance)));
            }
        }
    }
    public int? ShipTypeId { get; set; }
    public bool HasKnownShip => !string.IsNullOrWhiteSpace(ShipDisplayName) &&
                                !string.Equals(ShipDisplayName, "Unknown", StringComparison.OrdinalIgnoreCase);
    public bool HasShipBitmap => ShipBitmap is not null;
    public bool HasNoShipBitmap => ShipBitmap is null;
    public Avalonia.Media.Imaging.Bitmap? ShipBitmap
    {
        get => _shipBitmap;
        set
        {
            if (!ReferenceEquals(_shipBitmap, value))
            {
                _shipBitmap = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ShipBitmap)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasShipBitmap)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasNoShipBitmap)));
            }
        }
    }
    public string ShipDisplayName { get; set; } = "Unknown";
    public string ShipIconKey { get; set; } = "crosshair";
}

public sealed class IntelOverlayShipSummaryCard : System.ComponentModel.INotifyPropertyChanged
{
    private Avalonia.Media.Imaging.Bitmap? _shipBitmap;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public required string ShipName { get; init; }
    public int Count { get; init; }
    public int ThreatTier { get; init; }
    public int? ShipTypeId { get; init; }
    public string ShipIconKey { get; init; } = "crosshair";
    public bool HasShipBitmap => ShipBitmap is not null;
    public bool HasNoShipBitmap => ShipBitmap is null;
    public Avalonia.Media.Imaging.Bitmap? ShipBitmap
    {
        get => _shipBitmap;
        set
        {
            if (!ReferenceEquals(_shipBitmap, value))
            {
                _shipBitmap = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ShipBitmap)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasShipBitmap)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasNoShipBitmap)));
            }
        }
    }
}

public sealed class WormholeOverlayCard
{
    public required long SolarSystemId { get; init; }
    public required string SystemName { get; init; }
    public required string RegionName { get; init; }
    public required string ConstellationName { get; init; }
    public required string HubSummary { get; init; }
    public required string HubLabelColorHex { get; init; }
    public required string ShipSizeSummary { get; init; }
    public required string SignatureSummary { get; init; }
    public required string ReportedUpdatedSummary { get; init; }
    public required string ExpirySummary { get; init; }
    public required string ExpiryColorHex { get; init; }
    public required int ConnectionCount { get; init; }
    public required string AccentHex { get; init; }
}

public sealed class IncursionOverlayCard
{
    public required long SolarSystemId { get; init; }
    public required string StagingSystemName { get; init; }
    public required string ConstellationName { get; init; }
    public required string RegionName { get; init; }
    public required string TypeLabel { get; init; }
    public required string StateLabel { get; init; }
    public required string StateColorHex { get; init; }
    public required string FactionLabel { get; init; }
    public required string BossLabel { get; init; }
    public required string InfluenceLabel { get; init; }
    public required string AffectedSystemsLabel { get; init; }
    public required string TypeColorHex { get; init; }
    public required string BossColorHex { get; init; }
    public required string AccentHex { get; init; }
}

public sealed class StormOverlayCard
{
    public required long SolarSystemId { get; init; }
    public required string CenterSystemName { get; init; }
    public required string ConstellationName { get; init; }
    public required string RegionName { get; init; }
    public required string StormTypeLabel { get; init; }
    public required string StormTypeColorHex { get; init; }
    public required string CoverageSummary { get; init; }
    public required string StrengthSummary { get; init; }
    public required string ReportedSummary { get; init; }
    public required string AccentHex { get; init; }
}

public sealed class IntelOverlayCard : System.ComponentModel.INotifyPropertyChanged
{
    private const int MaxVisibleShipSummaryCards = 8;
    private const int MaxPopupVisibleShipSummaryCards = 8;
    private string _ageSummary = string.Empty;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public required DateTime SortTimestampUtc { get; init; }
    public required DateTime LastUpdatedUtc { get; init; }
    public required long SolarSystemId { get; init; }
    public required string SystemName { get; init; }
    public required string ConstellationName { get; init; }
    public required string RegionName { get; init; }
    public int? ConstellationId { get; init; }
    public int? RegionId { get; init; }
    public required string ChannelName { get; init; }
    public required string ReporterName { get; init; }
    public required string AgeSummary
    {
        get => _ageSummary;
        set
        {
            if (!string.Equals(_ageSummary, value, StringComparison.Ordinal))
            {
                _ageSummary = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AgeSummary)));
            }
        }
    }
    public required string MessageText { get; init; }
    public required IReadOnlyList<IntelOverlayHostileCard> Hostiles { get; init; }
    public IReadOnlyList<IntelOverlayHostileCard> VisibleHostiles => Hostiles.Take(4).ToList();
    public int HiddenHostileCount => Math.Max(0, Hostiles.Count - VisibleHostiles.Count);
    public bool HasHiddenHostiles => HiddenHostileCount > 0;
    public string HiddenHostilesSummary => $"+{HiddenHostileCount}";
    public IReadOnlyList<IntelOverlayHostileCard> PopupVisibleHostiles => Hostiles.Take(3).ToList();
    public int PopupHiddenHostileCount => Math.Max(0, Hostiles.Count - PopupVisibleHostiles.Count);
    public bool PopupHasHiddenHostiles => PopupHiddenHostileCount > 0;
    public string PopupHiddenHostilesSummary => $"+{PopupHiddenHostileCount}";
    public required IReadOnlyList<IntelOverlayShipSummaryCard> ShipsSummary { get; init; }
    public IReadOnlyList<IntelOverlayShipSummaryCard> VisibleShipsSummary => ShipsSummary.Take(MaxVisibleShipSummaryCards).ToList();
    public int HiddenShipSummaryCount => Math.Max(0, ShipsSummary.Count - VisibleShipsSummary.Count);
    public bool HasHiddenShipSummary => HiddenShipSummaryCount > 0;
    public string HiddenShipSummaryLabel => $"+{HiddenShipSummaryCount} more";
    public IReadOnlyList<IntelOverlayShipSummaryCard> PopupVisibleShips => ShipsSummary.Take(MaxPopupVisibleShipSummaryCards).ToList();
    public int PopupHiddenShipSummaryCount => Math.Max(0, ShipsSummary.Count - PopupVisibleShips.Count);
    public bool PopupHasHiddenShipSummary => PopupHiddenShipSummaryCount > 0;
    public string PopupHiddenShipSummaryLabel => $"+{PopupHiddenShipSummaryCount} more";
    public IReadOnlyList<IntelOverlayShipSummaryCard> FriendlyShipsSummary { get; init; } = [];
    public bool HasFriendlyShips => FriendlyShipsSummary.Count > 0;
    public IReadOnlyList<IntelOverlayShipSummaryCard> VisibleFriendlyShipsSummary => FriendlyShipsSummary.Take(MaxVisibleShipSummaryCards).ToList();
    public int HiddenFriendlyShipSummaryCount => Math.Max(0, FriendlyShipsSummary.Count - VisibleFriendlyShipsSummary.Count);
    public bool HasHiddenFriendlyShipSummary => HiddenFriendlyShipSummaryCount > 0;
    public string HiddenFriendlyShipSummaryLabel => $"+{HiddenFriendlyShipSummaryCount} more";
    public IReadOnlyList<IntelOverlayShipSummaryCard> PopupVisibleFriendlyShips => FriendlyShipsSummary.Take(MaxPopupVisibleShipSummaryCards).ToList();
    public int PopupHiddenFriendlyShipSummaryCount => Math.Max(0, FriendlyShipsSummary.Count - PopupVisibleFriendlyShips.Count);
    public bool PopupHasHiddenFriendlyShipSummary => PopupHiddenFriendlyShipSummaryCount > 0;
    public string PopupHiddenFriendlyShipSummaryLabel => $"+{PopupHiddenFriendlyShipSummaryCount} more";
    public required string ShipClassSummary { get; init; }
    public required int HostileCount { get; init; }
    public required string ShipBadgeBackgroundHex { get; init; }
    public required string ShipBadgeBorderHex { get; init; }
    public required string HostileBadgeBackgroundHex { get; init; }
    public required string HostileBadgeBorderHex { get; init; }
    public required string AccentHex { get; init; }

    private string _threatHeaderText = string.Empty;
    private string _threatHeaderScore = string.Empty;
    private Avalonia.Media.IBrush? _threatHeaderBrush;

    /// <summary>Compact threat line for the system: what kind of threat, group size, camping.</summary>
    public string ThreatHeaderText => _threatHeaderText;
    public string ThreatHeaderScore => _threatHeaderScore;
    public Avalonia.Media.IBrush? ThreatHeaderBrush => _threatHeaderBrush;
    public bool HasThreatHeader => _threatHeaderScore.Length > 0;

    public void SetThreatHeader(string score, string text, Avalonia.Media.IBrush? brush)
    {
        if (_threatHeaderScore == score && _threatHeaderText == text && ReferenceEquals(_threatHeaderBrush, brush)) return;
        _threatHeaderScore = score;
        _threatHeaderText = text;
        _threatHeaderBrush = brush;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ThreatHeaderText)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ThreatHeaderScore)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ThreatHeaderBrush)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasThreatHeader)));
    }
}

public sealed class ZkillmailOverlayCard : System.ComponentModel.INotifyPropertyChanged
{
    private const int MaxVisibleShipSummaryCards = 8;
    private string _ageSummary = string.Empty;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public required DateTime TimestampUtc { get; init; }
    public long SolarSystemId { get; init; }
    public required string AgeSummary
    {
        get => _ageSummary;
        set
        {
            if (!string.Equals(_ageSummary, value, StringComparison.Ordinal))
            {
                _ageSummary = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AgeSummary)));
            }
        }
    }
    public required string KillmailUrl { get; init; }
    public required string SystemName { get; init; }
    public required string RegionName { get; init; }
    public required string ConstellationName { get; init; }
    public required string ShipSummary { get; init; }
    public required int HostileCount { get; init; }
    public required string MessageText { get; init; }
    public string IskLostLabel { get; init; } = string.Empty;
    public string IskLostBackgroundHex { get; init; } = "#1E4A2B";
    public string IskLostBorderHex { get; init; } = "#3DA35A";
    public required IntelOverlayHostileCard Victim { get; init; }
    public required IReadOnlyList<IntelOverlayHostileCard> VisibleAttackers { get; init; }
    public int HiddenAttackerCount { get; init; }
    public bool HasHiddenAttackers => HiddenAttackerCount > 0;
    public string HiddenAttackersSummary => $"+{HiddenAttackerCount}";
    public required IReadOnlyList<IntelOverlayShipSummaryCard> ShipsSummary { get; init; }
    public IReadOnlyList<IntelOverlayShipSummaryCard> VisibleShipsSummary => ShipsSummary.Take(MaxVisibleShipSummaryCards).ToList();
    public int HiddenShipSummaryCount => Math.Max(0, ShipsSummary.Count - VisibleShipsSummary.Count);
    public bool HasHiddenShipSummary => HiddenShipSummaryCount > 0;
    public string HiddenShipSummaryLabel => $"+{HiddenShipSummaryCount} more";
}

public sealed class SystemMarkOverlayCard
{
    public required long SolarSystemId { get; init; }
    public required string SystemName { get; init; }
    public required string RegionName { get; init; }
    public string? Label { get; init; }
    public required string ColorHex { get; init; }
    public Avalonia.Media.Geometry? IconGeometry { get; init; }
    public required bool ShowIcon { get; init; }
    public required bool ShowLabel { get; init; }
    public Hisa.Core.Models.SystemMarkIconKind? IconKind { get; init; }
    public bool HasIcon => IconGeometry is not null;
    public bool HasLabel => !string.IsNullOrWhiteSpace(Label);
}

public sealed class SovCampaignOverlayCard
{
    public required long CampaignId { get; init; }
    public required long SolarSystemId { get; init; }
    public required string SystemName { get; init; }
    public required string ConstellationName { get; init; }
    public required string RegionName { get; init; }
    public required string EventTypeLabel { get; init; }
    public required string EventTypeColorHex { get; init; }
    public required string DefenderLabel { get; init; }
    public required string DefenderScoreLabel { get; init; }
    public required string AttackersScoreLabel { get; init; }
    public required double DefenderScorePercent { get; init; }
    public required double AttackersScorePercent { get; init; }
    public required string TimingLabel { get; init; }
    public required string TimingColorHex { get; init; }
    public required string VulnerabilityLabel { get; init; }
    public required string AdmLabel { get; init; }
    public required string ParticipantsLabel { get; init; }
    public required bool IsFocused { get; init; }
    public string FocusButtonLabel => IsFocused ? "Clear focus" : "Focus";
    public required string AccentHex { get; init; }
    public long? DefenderAllianceId { get; init; }
}
