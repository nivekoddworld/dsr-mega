using System;
using System.IO;
using System.Text.Json;

namespace KilnEditor.Services;

/// <summary>
/// User preferences persisted as JSON under <c>%APPDATA%\KilnEditor\preferences.json</c>.
/// Missing or invalid files fall back to defaults; a broken file never blocks startup.
/// </summary>
public sealed class EditorPreferences
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Upper bound on viewport frames per second. 0 means uncapped.</summary>
    public int MaxFps { get; set; } = 60;

    /// <summary>Show the ground grid when the viewport starts.</summary>
    public bool ShowGrid { get; set; } = true;

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "KilnEditor",
        "preferences.json");

    public static EditorPreferences Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new EditorPreferences();

            var loaded = JsonSerializer.Deserialize<EditorPreferences>(File.ReadAllText(FilePath), JsonOptions);
            if (loaded is null)
                return new EditorPreferences();

            if (loaded.MaxFps < 0)
                loaded.MaxFps = 0;
            if (loaded.MaxFps > 500)
                loaded.MaxFps = 500;

            return loaded;
        }
        catch
        {
            return new EditorPreferences();
        }
    }

    public void Save()
    {
        try
        {
            var path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // Preferences are optional; persistence failures must not break the editor.
        }
    }

    /// <summary>Minimum milliseconds between rendered frames for the requested cap.</summary>
    public double FrameIntervalMs => MaxFps <= 0 ? 0 : 1000.0 / MaxFps;

    /// <summary>
    /// When true the viewport renders on its own thread instead of the UI dispatcher. The
    /// dispatcher is paced by Avalonia's own compositor and a 60 Hz timer there lands at ~30 fps;
    /// a dedicated thread reaches the full cap with a sub-millisecond render cost.
    /// </summary>
    public bool DedicatedRenderThread { get; set; } = true;
}
