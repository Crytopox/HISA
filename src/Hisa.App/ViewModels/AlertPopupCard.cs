using Avalonia.Media.Imaging;

namespace Hisa.App.ViewModels;

public sealed class AlertPopupCard
{
    public required string TimestampLabel { get; init; }
    public required string Title { get; init; }
    public required string Details { get; init; }
    public Action? OpenConversation { get; init; }
    public bool Persistent => ExpiresAtUtc == DateTime.MaxValue;
    public bool HasConversation => OpenConversation is not null;
    public IntelOverlayCard? IntelCard { get; init; }
    public ZkillmailOverlayCard? ZkillmailCard { get; init; }
    public bool IsMiningSiteAlert { get; init; }
    public string MiningSiteSystemName { get; init; } = string.Empty;
    public string MiningSiteUpgradeLabel { get; init; } = string.Empty;
    public Bitmap? MiningSiteIcon { get; init; }
    public bool MiningSiteWasOverdue { get; init; }
    public string MiningSiteAccentRole => MiningSiteWasOverdue ? "Status.Warning" : "Status.Success";
    public string MiningSiteAccentBackgroundRole => MiningSiteWasOverdue ? "Status.WarningSurface" : "Status.SuccessSurface";
    public string MiningSiteLabel => MiningSiteWasOverdue ? "MINING SITE OVERDUE" : "MINING SITE READY";
    public bool HasIntelCard => IntelCard is not null;
    public bool HasZkillmailCard => ZkillmailCard is not null;
    public bool HasOverlayCard => HasIntelCard || HasZkillmailCard;
    public bool HasNoOverlayCard => !HasOverlayCard;
    public EnvironmentalAlertPopupCard? EnvironmentalCard { get; init; }
    public bool HasEnvironmentalCard => EnvironmentalCard is not null;
    public XmppFeedCardVm? FeedCard { get; init; }
    public bool HasFeedCard => FeedCard is not null;
    public bool HasGenericAlert => HasNoOverlayCard && !IsMiningSiteAlert && !HasEnvironmentalCard && !HasFeedCard;
    public int? JumpCount { get; init; }
    public bool HasJumpCount => JumpCount is not null;
    public string JumpCountLabel => JumpCount is int jumps ? $"{jumps}J" : string.Empty;
    public string JumpCountTooltip => JumpCount is int jumps
        ? jumps == 1 ? "1 jump" : $"{jumps} jumps"
        : string.Empty;
    public required DateTime ExpiresAtUtc { get; init; }
}

public sealed class EnvironmentalAlertPopupCard
{
    public required long SolarSystemId { get; init; }
    public required string SystemName { get; init; }
    public required string ConstellationName { get; init; }
    public required string RegionName { get; init; }
    public required string CategoryLabel { get; init; }
    public required string Headline { get; init; }
    public required string AccentRole { get; init; }
    public required string AccentBackgroundRole { get; init; }
    public required string DetailOne { get; init; }
    public required string DetailTwo { get; init; }
    public required string DetailThree { get; init; }
    public required string TimestampLabel { get; init; }
}
