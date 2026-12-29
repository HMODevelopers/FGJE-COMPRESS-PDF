using System.IO;
using System.Text.Json;

namespace ComprimePDF;

public sealed record AppSettings
{
    public string Profile { get; init; } = "/printer";
    public string? OutputDirectory { get; init; }
    public string ProfileName => Profile switch { "/ebook" => "Equilibrada", "/screen" => "Fuerte", _ => "Conservadora" };
    public string DestinationLabel => OutputDirectory ?? "Junto al original";
}

public static class AppSettingsStore
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ComprimePDF", "settings.json");

    public static AppSettings Load(string path)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
            if (settings is null || settings.Profile is not ("/printer" or "/ebook" or "/screen")) return new();
            if (settings.OutputDirectory is not null && !Path.IsPathFullyQualified(settings.OutputDirectory)) return new();
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return new(); }
    }

    public static void Save(string path, AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
