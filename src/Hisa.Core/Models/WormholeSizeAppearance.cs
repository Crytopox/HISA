namespace Hisa.Core.Models;

public static class WormholeSizeAppearance
{
    public static (string Label, string TextRole, bool Emphasized) For(string? size) =>
        size?.Trim().ToUpperInvariant() switch
        {
            "SMALL" => ("S", "Status.Success", false),
            "MEDIUM" => ("M", "Status.Info", false),
            "LARGE" => ("L", "Status.Warning", true),
            "XLARGE" or "XL" or "EXTRA LARGE" or "EXTRA-LARGE" => ("XL", "Status.Critical", true),
            "CAPITAL" or "CAPITALS" => ("CAPITAL", "Status.Error", true),
            _ => ("?", "Text.Secondary", false)
        };
}
