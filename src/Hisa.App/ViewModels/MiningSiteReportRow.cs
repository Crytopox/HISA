using Hisa.Core.Models;

namespace Hisa.App.ViewModels;

public sealed class MiningSiteReportRow
{
    public required int SolarSystemId { get; init; }
    public required string SystemName { get; init; }
    public required string UpgradeName { get; init; }
    public required int Tier { get; init; }
    public required MiningSiteStatus Status { get; init; }
    public DateTime? AvailableAtUtc { get; init; }
    public Avalonia.Media.Imaging.Bitmap? Icon { get; init; }
    public string StatusText => Status == MiningSiteStatus.Available ? "Available" : Status == MiningSiteStatus.Cleared ? "Cleared / respawning" : "Missing / remind";
    public Avalonia.Media.IBrush StatusColor => Status switch
    {
        MiningSiteStatus.Available => ThemeResources.Brush("Status.Success"),
        MiningSiteStatus.Cleared => ThemeResources.Brush("Status.Warning"),
        _ => ThemeResources.Brush("Status.Error")
    };
    public string DueText => AvailableAtUtc is null ? "No timer" : $"{AvailableAtUtc:yyyy-MM-dd HH:mm} UTC";
}
