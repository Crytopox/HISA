namespace Hisa.Core.Models;

public enum AlertPopupAnchor
{
    TopRight = 0,
    TopLeft = 1,
    BottomRight = 2,
    BottomLeft = 3
}

public sealed record AlertPopupSettings
{
    public bool Enabled { get; set; } = true;
    public int MaxCards { get; set; } = 8;
    public int AutoDismissSeconds { get; set; } = 18;
    public double Opacity { get; set; } = 0.95;
    public int Width { get; set; } = 250;
    public int Height { get; set; } = 320;
    public AlertPopupAnchor Anchor { get; set; } = AlertPopupAnchor.TopRight;
    public int OffsetX { get; set; } = 12;
    public int OffsetY { get; set; } = 56;
    public AlertPopupMonitorPlacement? MonitorPlacement { get; init; }
}

public sealed record AlertPopupMonitorPlacement(
    string? DisplayName, int WorkAreaX, int WorkAreaY, int WorkAreaWidth, int WorkAreaHeight,
    double OffsetX, double OffsetY);
