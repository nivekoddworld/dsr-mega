using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DarkSoulsModLoader.Services;

/// <summary>
/// Temporary code mods for one launch (CLI --code-mod). A path is a .dll file or a folder of mod files.
/// Files are copied into &lt;game&gt;/mods/ (anything overwritten is backed up) and, when isolating, every
/// other enabled code mod is paused by renaming X.dll → X.dll.paused. <see cref="End"/> undoes both.
/// State is persisted in mods/.code-session.json so a crashed session can be recovered.
/// </summary>
public class CodeModSessionService
{
    private sealed class State
    {
        public List<string> Added { get; set; } = new();   // relative to mods/, '/' separated
        public List<string> Paused { get; set; } = new();  // original file names (X.dll) renamed to X.dll.paused
    }

    private readonly string _modsDir;
    private readonly string _stateFile;
    private readonly string _backupDir;
    private readonly HashSet<string> _frameworkNames;

    public CodeModSessionService(string gameDirectory, IEnumerable<string> frameworkDllNames)
    {
        _modsDir = Path.Combine(gameDirectory, "mods");
        _stateFile = Path.Combine(_modsDir, ".code-session.json");
        _backupDir = Path.Combine(_modsDir, ".code-session-backup");
        _frameworkNames = new HashSet<string>(frameworkDllNames, StringComparer.OrdinalIgnoreCase);
    }

    public bool IsActive => File.Exists(_stateFile);

    /// <summary>Validates a code-mod path (dll or folder with at least one dll). Null when OK.</summary>
    public static string? ValidatePath(string path)
    {
        if (File.Exists(path))
            return path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? null : $"Not a .dll: {path}";
        if (Directory.Exists(path))
            return Directory.EnumerateFiles(path, "*.dll", SearchOption.TopDirectoryOnly).Any() ? null : $"Folder has no .dll files: {path}";
        return $"Code mod not found: {path}";
    }

    /// <summary>Adds the given code mods; if <paramref name="isolate"/>, pauses all other enabled code mods.</summary>
    public string? Begin(IEnumerable<string> paths, bool isolate, int? autoLoadRow = null, bool hotReload = false)
    {
        try
        {
            End(); // clear stale state
            Directory.CreateDirectory(_modsDir);
            var state = new State();
            Save(state);

            foreach (var raw in paths)
            {
                string path = Path.GetFullPath(raw);
                var err = ValidatePath(path);
                if (err != null) { End(); return err; }

                if (File.Exists(path)) CopyIn(path, Path.GetFileName(path), state);
                else
                    foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    {
                        string rel = Path.GetRelativePath(path, f);
                        if (rel.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                        CopyIn(f, rel, state);
                    }
            }

            if (autoLoadRow != null)
            {
                string tmp = Path.Combine(Path.GetTempPath(), "autoload-" + Guid.NewGuid().ToString("N") + ".json");
                File.WriteAllText(tmp, "{ \"row\": " + autoLoadRow + " }");
                try { CopyIn(tmp, "autoload.json", state); } finally { File.Delete(tmp); }
            }

            if (hotReload)
            {
                string tmp = Path.Combine(Path.GetTempPath(), "hotreload-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(tmp, "1");
                try { CopyIn(tmp, ".hotreload", state); } finally { File.Delete(tmp); }
            }

            if (isolate)
            {
                var addedDlls = new HashSet<string>(state.Added.Where(a => !a.Contains('/')), StringComparer.OrdinalIgnoreCase);
                foreach (var dll in Directory.EnumerateFiles(_modsDir, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(dll);
                    if (addedDlls.Contains(name)) continue;
                    if (_frameworkNames.Contains(Path.GetFileNameWithoutExtension(name))) continue;

                    File.Move(dll, dll + ".paused", overwrite: true);
                    state.Paused.Add(name);
                    Save(state);
                }
            }
            return null;
        }
        catch (Exception ex)
        {
            var endErr = End();
            return $"Could not set up code mods: {ex.Message}" + (endErr != null ? $" ({endErr})" : "");
        }
    }

    /// <summary>Removes added files (restoring anything overwritten) and un-pauses paused mods.</summary>
    public string? End()
    {
        if (!File.Exists(_stateFile)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(_stateFile)) ?? new State();

            foreach (var rel in state.Added)
            {
                string native = rel.Replace('/', Path.DirectorySeparatorChar);
                string dest = Path.Combine(_modsDir, native), bak = Path.Combine(_backupDir, native);
                if (File.Exists(bak)) File.Copy(bak, dest, overwrite: true);
                else if (File.Exists(dest)) File.Delete(dest);
                PruneEmptyDirs(Path.GetDirectoryName(dest)!);
            }

            foreach (var name in state.Paused)
            {
                string orig = Path.Combine(_modsDir, name), paused = orig + ".paused";
                if (File.Exists(paused)) File.Move(paused, orig, overwrite: true);
            }

            if (Directory.Exists(_backupDir)) Directory.Delete(_backupDir, true);
            File.Delete(_stateFile);
            return null;
        }
        catch (Exception ex)
        {
            return $"Could not clean up code mods: {ex.Message}";
        }
    }

    private void CopyIn(string src, string rel, State state)
    {
        string norm = rel.Replace('\\', '/');
        string native = norm.Replace('/', Path.DirectorySeparatorChar);
        string dest = Path.Combine(_modsDir, native);

        if (File.Exists(dest))
        {
            string bak = Path.Combine(_backupDir, native);
            Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
            File.Copy(dest, bak, overwrite: true);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(src, dest, overwrite: true);
        state.Added.Add(norm);
        Save(state);
    }

    private void Save(State s) => File.WriteAllText(_stateFile, JsonSerializer.Serialize(s));

    private void PruneEmptyDirs(string dir)
    {
        string root = _modsDir.TrimEnd(Path.DirectorySeparatorChar);
        while (dir.Length > root.Length && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir)!;
        }
    }
}
