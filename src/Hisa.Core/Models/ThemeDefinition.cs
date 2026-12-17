namespace Hisa.Core.Models;

public sealed record ThemeDefinition(int SchemaVersion, string Name, string BaseTheme,
    Dictionary<string, string> Overrides, string? Description = null)
{
    public ThemeDefinition Copy() => this with { Overrides = new(Overrides) };
}

public sealed record ThemeEntry(string Id, ThemeDefinition Definition, bool BuiltIn)
{
    public override string ToString() => (BuiltIn ? "◆  " : "    ") + Definition.Name;
}

public sealed record AppliedTheme(string Id, ThemeDefinition? Revision);

public enum TokenKind { Color, Font, Number, Weight }

public sealed record ThemeToken(string Key, string Dark, string Light, string Legacy,
    TokenKind Kind = TokenKind.Color, double Min = 0, double Max = 0, bool Simple = false)
{
    public string Group => Key.Split('.')[0];
}

public sealed record ResolvedTheme(bool Light, IReadOnlyDictionary<string, string> Values)
{
    public string this[string key] => Values[key];
    public double Number(string key) => double.Parse(this[key], System.Globalization.CultureInfo.InvariantCulture);
}
