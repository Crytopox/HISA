using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Hisa.Core.Theming;

/// <summary>
/// XEP-0392 Consistent Color Generation: every compliant client (Gajim, Dino, Conversations…) derives the
/// same hue from a nickname or JID, so a person keeps one color everywhere. Saturation and lightness are
/// left to the client and are tuned per theme background, as section 7 of the XEP recommends.
/// </summary>
public static class ConsistentColor
{
    /// <summary>Hue angle in degrees: SHA-1 of the UTF-8 input, first two bytes read little-endian.</summary>
    public static double Hue(string input)
    {
        Span<byte> hash = stackalloc byte[20];
        SHA1.HashData(Encoding.UTF8.GetBytes(input), hash);
        return (hash[0] | hash[1] << 8) / 65536d * 360d;
    }

    /// <summary>The XEP-0392 color for <paramref name="input"/> as #RRGGBB, at the given HSLuv saturation and lightness.</summary>
    public static string Hex(string input, double saturation, double lightness) =>
        Hsluv(Hue(input), saturation, lightness);

    // HSLuv (www.hsluv.org) reference conversion, as required by XEP-0392 section 5.2.
    private static readonly double[][] M =
    [
        [3.240969941904521, -1.537383177570093, -0.498610760293],
        [-0.96924363628087, 1.87596750150772, 0.041555057407175],
        [0.055630079696993, -0.20397695888897, 1.056971514242878]
    ];
    private const double RefU = 0.19783000664283, RefV = 0.46831999493879;
    private const double Kappa = 903.2962962, Epsilon = 0.0088564516;

    public static string Hsluv(double hue, double saturation, double lightness)
    {
        if (lightness >= 99.9999999) return "#FFFFFF";
        if (lightness <= 1e-8) return "#000000";
        var chroma = MaxChroma(lightness, hue) / 100 * saturation;
        var h = hue * Math.PI / 180;
        var u = Math.Cos(h) * chroma;
        var v = Math.Sin(h) * chroma;
        var y = lightness <= 8 ? lightness / Kappa : Math.Pow((lightness + 16) / 116, 3);
        var varU = u / (13 * lightness) + RefU;
        var varV = v / (13 * lightness) + RefV;
        var x = -(9 * y * varU) / ((varU - 4) * varV - varU * varV);
        var z = (9 * y - 15 * varV * y - varV * x) / (3 * varV);
        var sb = new StringBuilder("#", 7);
        foreach (var row in M)
        {
            var c = row[0] * x + row[1] * y + row[2] * z;
            c = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
            sb.Append(((byte)Math.Round(Math.Clamp(c, 0, 1) * 255)).ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static double MaxChroma(double lightness, double hue)
    {
        var h = hue * Math.PI / 180;
        var sub1 = Math.Pow(lightness + 16, 3) / 1560896;
        var sub2 = sub1 > Epsilon ? sub1 : lightness / Kappa;
        var result = double.MaxValue;
        foreach (var row in M)
        {
            var (m1, m2, m3) = (row[0], row[1], row[2]);
            for (var t = 0; t <= 1; t++)
            {
                var top1 = (284517 * m1 - 94839 * m3) * sub2;
                var top2 = (838422 * m3 + 769860 * m2 + 731718 * m1) * lightness * sub2 - 769860 * t * lightness;
                var bottom = (632260 * m3 - 126452 * m2) * sub2 + 126452 * t;
                var length = top2 / bottom / (Math.Sin(h) - top1 / bottom * Math.Cos(h));
                if (length >= 0) result = Math.Min(result, length);
            }
        }
        return result;
    }
}

/// <summary>
/// Keeps a foreign color (a server or sender supplied one) readable on a theme background with the
/// smallest change: only OKLab lightness moves, hue and chroma stay, and nothing changes when it already passes.
/// </summary>
public static class ReadableColor
{
    public static string Ensure(string hex, string background, double minimum = 4.5)
    {
        if (ThemeCatalog.Contrast(hex, background) >= minimum) return hex;
        var (l, a, b) = ToOklab(hex);
        var up = Luminance(background) < 0.18;
        for (var step = 1; step <= 100; step++)
        {
            var candidate = FromOklab(Math.Clamp(l + (up ? step : -step) * 0.01, 0, 1), a, b);
            if (ThemeCatalog.Contrast(candidate, background) >= minimum) return candidate;
        }
        return up ? "#FFFFFF" : "#000000";
    }

    private static double Channel(string hex, int i)
    {
        var s = Convert.ToByte(hex.Substring(hex.Length - 6 + i * 2, 2), 16) / 255d;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static double Luminance(string hex) =>
        0.2126 * Channel(hex, 0) + 0.7152 * Channel(hex, 1) + 0.0722 * Channel(hex, 2);

    private static (double L, double A, double B) ToOklab(string hex)
    {
        var (r, g, b) = (Channel(hex, 0), Channel(hex, 1), Channel(hex, 2));
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
            1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
            0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    private static string FromOklab(double lightness, double a, double b)
    {
        var l = Math.Pow(lightness + 0.3963377774 * a + 0.2158037573 * b, 3);
        var m = Math.Pow(lightness - 0.1055613458 * a - 0.0638541728 * b, 3);
        var s = Math.Pow(lightness - 0.0894841775 * a - 1.2914855480 * b, 3);
        double[] rgb =
        [
            4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
            -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
            -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s
        ];
        var sb = new StringBuilder("#", 7);
        foreach (var linear in rgb)
        {
            var c = Math.Clamp(linear, 0, 1);
            c = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
            sb.Append(((byte)Math.Round(c * 255)).ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}
