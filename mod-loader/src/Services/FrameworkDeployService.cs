using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DarkSoulsModLoader.Services;

/// <summary>
/// Deploys the DS1Mod framework (dinput8.dll, DS1Mod.*.dll, tools/…) into the game folder for a
/// launch and removes it again afterwards. Only used when at least one code mod is enabled, so a
/// content-mod-only (or mod-free) launch leaves no framework files in the game folder.
///
/// Every file copied is recorded in mods/.framework-deployed.json. Files that already existed are
/// backed up to mods/.framework-backup/ and restored on removal.
/// </summary>
public class FrameworkDeployService
{
    private readonly string _gameDir;
    private readonly string _stateDir;
    private readonly string _stateFile;
    private readonly string _backupDir;

    public FrameworkDeployService(string gameDirectory)
    {
        _gameDir = gameDirectory;
        _stateDir = Path.Combine(gameDirectory, "mods");
        _stateFile = Path.Combine(_stateDir, ".framework-deployed.json");
        _backupDir = Path.Combine(_stateDir, ".framework-backup");
    }

    public bool IsDeployed => File.Exists(_stateFile);

    /// <summary>Finds the staged framework folder: next to the exe, or publish/framework up the tree.</summary>
    public static string? FindFrameworkSource()
    {
        string baseDir = AppContext.BaseDirectory;
        var direct = Path.Combine(baseDir, "framework");
        if (File.Exists(Path.Combine(direct, "dinput8.dll"))) return direct;

        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "publish", "framework");
            if (File.Exists(Path.Combine(candidate, "dinput8.dll"))) return candidate;
        }
        return null;
    }

    /// <summary>Copies the framework into the game folder. Returns an error string, or null on success.</summary>
    public string? Deploy()
    {
        var src = FindFrameworkSource();
        if (src == null)
            return "Mod framework not found (framework\\dinput8.dll). Run build.bat, or remove your code mods to launch without it.";

        try
        {
            Remove(); // clear any stale deployment first
            Directory.CreateDirectory(_stateDir);

            var deployed = new List<string>();
            foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(src, file);
                if (rel.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
                    rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;

                string dest = Path.Combine(_gameDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

                if (File.Exists(dest))
                {
                    string bak = Path.Combine(_backupDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                    File.Copy(dest, bak, overwrite: true);
                }
                File.Copy(file, dest, overwrite: true);
                deployed.Add(rel.Replace('\\', '/'));
                File.WriteAllText(_stateFile, JsonSerializer.Serialize(deployed)); // keep rollback info current
            }
            return null;
        }
        catch (Exception ex)
        {
            Remove();
            return $"Could not deploy mod framework: {ex.Message}";
        }
    }

    /// <summary>Removes what Deploy copied and restores anything it overwrote. Returns an error or null.</summary>
    public string? Remove()
    {
        if (!File.Exists(_stateFile)) return null;

        try
        {
            var deployed = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_stateFile)) ?? new();
            foreach (var rel in deployed)
            {
                string native = rel.Replace('/', Path.DirectorySeparatorChar);
                string dest = Path.Combine(_gameDir, native);
                string bak = Path.Combine(_backupDir, native);

                if (File.Exists(bak))
                    File.Copy(bak, dest, overwrite: true);
                else if (File.Exists(dest))
                    File.Delete(dest);

                PruneEmptyDirs(Path.GetDirectoryName(dest)!);
            }

            if (Directory.Exists(_backupDir)) Directory.Delete(_backupDir, recursive: true);
            File.Delete(_stateFile);
            return null;
        }
        catch (Exception ex)
        {
            return $"Could not remove mod framework: {ex.Message}";
        }
    }

    private void PruneEmptyDirs(string dir)
    {
        string root = _gameDir.TrimEnd(Path.DirectorySeparatorChar);
        while (dir.Length > root.Length && Directory.Exists(dir) &&
               !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir)!;
        }
    }
}
