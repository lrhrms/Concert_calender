using System.Text.Json;

namespace Kalender.Core;

/// <summary>Lokale Einstellungen dieses PCs (liegen in %APPDATA%, nicht im gemeinsamen Ordner).</summary>
public sealed class AppSettings
{
    public string? DataFolder { get; set; }
    public string? UserName { get; set; }
    public int AutoRefreshHours { get; set; } = 6;
    public bool ShowManual { get; set; } = true;
    public bool ShowLinks { get; set; } = true;
    public List<Guid> HiddenVenues { get; set; } = new();
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public bool WindowMaximized { get; set; }

    public static string SettingsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Veranstaltungskalender");
    static string SettingsPath => Path.Combine(SettingsDir, "einstellungen.json");
    public static string LocalFallbackFolder => Path.Combine(SettingsDir, "Daten");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), SyncStore.Json) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, SyncStore.Json));
        }
        catch { }
    }
}

public static class CloudFolder
{
    public const string AppFolderName = "Veranstaltungskalender";

    /// <summary>Sucht den Ordner "Meine Ablage" von Google Drive für Desktop.</summary>
    public static string? DetectGoogleDrive()
    {
        var names = new[] { "Meine Ablage", "My Drive", "Mi unidad", "Mon Drive", "Il mio Drive" };
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    foreach (var n in names)
                    {
                        var p = Path.Combine(d.RootDirectory.FullName, n);
                        if (Directory.Exists(p)) return p;
                    }
                }
                catch { }
            }
        }
        catch { }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var p in new[] { Path.Combine(home, "Google Drive", "Meine Ablage"), Path.Combine(home, "Google Drive", "My Drive"), Path.Combine(home, "Google Drive") })
            if (Directory.Exists(p)) return p;
        return null;
    }

    public static bool IsGoogleDrivePath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        return path.Contains("Meine Ablage", StringComparison.OrdinalIgnoreCase) || path.Contains("My Drive", StringComparison.OrdinalIgnoreCase)
            || path.Contains("Google Drive", StringComparison.OrdinalIgnoreCase) || path.Contains("Geteilte Ablagen", StringComparison.OrdinalIgnoreCase)
            || path.Contains("Shared drives", StringComparison.OrdinalIgnoreCase);
    }
}
