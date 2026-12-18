using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.Theming;

namespace Hisa.Services.Theming;

public sealed class ThemeRepository(ISettingsService settings, string? themeDirectory = null)
{
    private const string Selection = "Appearance.AppliedTheme";
    private readonly string DirectoryPath = themeDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HISA", "Themes");

    private string FileFor(string id) => Path.Combine(DirectoryPath, Guid.ParseExact(id, "N").ToString("N") + ".json");

    public static async Task<ThemeDefinition> ReadAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        var block = new byte[8192];
        int length;
        while ((length = await stream.ReadAsync(block)) > 0)
        {
            if (buffer.Length + length > ThemeCatalog.MaxBytes) throw new InvalidDataException("Theme exceeds 256 KiB.");
            buffer.Write(block, 0, length);
        }
        return ThemeCatalog.Parse(buffer.ToArray());
    }

    private async Task<ThemeDefinition> LoadAsync(string id)
    {
        await using var stream = File.OpenRead(FileFor(id));
        return await ReadAsync(stream);
    }

    public async Task<AppliedTheme> CurrentAsync()
    {
        var saved = await settings.GetAsync<AppliedTheme>(Selection);
        if (saved is null) return new(ThemeCatalog.Dark, null);
        if (ThemeCatalog.Bases.Contains(saved.Id)) return new(saved.Id, null);
        // Verify the library entry still exists, but only activate the last explicitly applied revision.
        var current = await LoadAsync(saved.Id);
        ThemeCatalog.Validate(saved.Revision ?? current);
        return saved with { Revision = saved.Revision ?? current };
    }

    public async Task<List<ThemeEntry>> ListAsync()
    {
        var entries = ThemeCatalog.Bases.Select(id => new ThemeEntry(id, ThemeCatalog.BuiltIn(id), true)).ToList();
        if (!Directory.Exists(DirectoryPath)) return entries;
        foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            try { entries.Add(new(id, await LoadAsync(id), false)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                // One broken file must not disable recovery through the library.
                System.Diagnostics.Trace.TraceWarning("Ignoring theme {0}: {1}", id, ex.Message);
            }
        }
        return entries;
    }

    public async Task SaveAsync(ThemeEntry entry)
    {
        if (entry.BuiltIn) throw new InvalidOperationException("Duplicate this built-in theme first.");
        var path = FileFor(entry.Id);
        var bytes = ThemeCatalog.Export(entry.Definition);
        Directory.CreateDirectory(DirectoryPath);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes);
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    public Task SelectAsync(ThemeEntry entry) => settings.SetAsync(Selection,
        new AppliedTheme(entry.Id, entry.BuiltIn ? null : entry.Definition));

    public void Delete(string id) => File.Delete(FileFor(id));
}
