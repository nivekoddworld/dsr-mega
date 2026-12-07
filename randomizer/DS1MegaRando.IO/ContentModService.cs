using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace DS1MegaRando.IO;

/// <summary>
/// Loose-file content mods. A content mod is a .zip OR a folder containing:
///   mod.json            — { "name", "version", "author", "description" }
///   files/…             — a tree mirroring the game directory (param/, msg/, map/, event/, …)
///
/// Install registers the package (stored under mods/content/&lt;id&gt;/ as package.zip or package/).
/// It is applied to the game directory by <see cref="ApplyAll"/> and reverted by <see cref="RevertAll"/>.
/// Applying saves each original under mods/content/&lt;id&gt;/backup/; reverting restores originals and
/// deletes files the mod added. Two content mods may not own the same file.
/// "Session" mods (installed from the CLI) are removed entirely on revert-and-cleanup.
/// State lives in mods/content/&lt;id&gt;/manifest.json.
/// </summary>
public sealed class ContentModService
{
    private const string PackageManifest = "mod.json";
    private const string PackageFilesDir = "files";
    private const string StateFile = "manifest.json";
    private const string StoredZip = "package.zip";
    private const string StoredDir = "package";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly string _gameDir;
    private readonly string _contentRoot;

    public ContentModService(string gameDirectory)
    {
        _gameDir = Path.GetFullPath(gameDirectory);
        _contentRoot = Path.Combine(_gameDir, "mods", "content");
    }

    // ── Models ────────────────────────────────────────────────────────────────

    public sealed class PackageInfo
    {
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string Author { get; set; } = "";
        public string Description { get; set; } = "";
    }

    public sealed class InstalledFile
    {
        public string Path { get; set; } = "";          // relative to game dir, '/' separated
        public bool HadOriginal { get; set; }           // true → original saved in backup/
        public string Sha256 { get; set; } = "";        // hash of the file as applied
    }

    public sealed class InstalledMod
    {
        public string Id { get; set; } = "";
        public PackageInfo Info { get; set; } = new();
        public DateTime InstalledUtc { get; set; }
        public bool Applied { get; set; }               // true while its files are live in the game dir
        public bool Session { get; set; }               // installed from the CLI for one session
        public List<InstalledFile> Files { get; set; } = new();
    }

    public sealed record InstallResult(bool Success, string? Error, InstalledMod? Mod, IReadOnlyList<string> Conflicts);
    public sealed record UninstallResult(bool Success, string? Error, IReadOnlyList<string> ModifiedSinceInstall);

    public sealed class ValidationReport
    {
        public bool Valid => Errors.Count == 0;
        public PackageInfo? Info { get; set; }
        public List<string> Errors { get; } = new();
        public List<string> Warnings { get; } = new();
        public List<string> NewFiles { get; } = new();         // files the mod adds
        public List<string> OverwrittenFiles { get; } = new(); // existing files the mod replaces
        public List<string> Conflicts { get; } = new();        // clashes with other installed content mods
    }

    // ── Package source (zip or folder) ────────────────────────────────────────

    private sealed class PackageSource : IDisposable
    {
        private readonly ZipArchive? _zip;
        private readonly string? _dir;

        private PackageSource(ZipArchive? zip, string? dir) { _zip = zip; _dir = dir; }

        public static PackageSource Open(string path)
        {
            if (Directory.Exists(path)) return new PackageSource(null, Path.GetFullPath(path));
            if (File.Exists(path)) return new PackageSource(ZipFile.OpenRead(path), null);
            throw new FileNotFoundException($"Content mod not found: {path}");
        }

        public PackageInfo? ReadInfo()
        {
            if (_zip != null)
            {
                var e = _zip.GetEntry(PackageManifest);
                if (e == null) return null;
                using var s = e.Open();
                return JsonSerializer.Deserialize<PackageInfo>(s, Json);
            }
            string p = Path.Combine(_dir!, PackageManifest);
            return File.Exists(p) ? JsonSerializer.Deserialize<PackageInfo>(File.ReadAllText(p), Json) : null;
        }

        /// <summary>Every payload file: its path relative to files/, and a way to write it out.</summary>
        public List<(string Rel, Action<string> ExtractTo)> Files()
        {
            var list = new List<(string, Action<string>)>();
            if (_zip != null)
            {
                string prefix = PackageFilesDir + "/";
                foreach (var e in _zip.Entries)
                {
                    string name = e.FullName.Replace('\\', '/');
                    if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || name.EndsWith('/')) continue;
                    var entry = e;
                    list.Add((name[prefix.Length..], dest => entry.ExtractToFile(dest, overwrite: true)));
                }
                return list;
            }

            string root = Path.Combine(_dir!, PackageFilesDir);
            if (!Directory.Exists(root)) return list;
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string src = f;
                list.Add((Path.GetRelativePath(root, f).Replace('\\', '/'), dest => File.Copy(src, dest, overwrite: true)));
            }
            return list;
        }

        /// <summary>Copies this package into modDir (as package.zip or package/) so it can be re-applied later.</summary>
        public void StoreInto(string modDir, string originalPath)
        {
            string zipDest = Path.Combine(modDir, StoredZip), dirDest = Path.Combine(modDir, StoredDir);
            if (File.Exists(zipDest)) File.Delete(zipDest);
            if (Directory.Exists(dirDest)) Directory.Delete(dirDest, true);

            if (_dir != null) CopyTree(_dir, dirDest);
            else File.Copy(originalPath, zipDest, overwrite: true);
        }

        public void Dispose() => _zip?.Dispose();
    }

    private static void CopyTree(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.EnumerateFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.EnumerateDirectories(src))
            CopyTree(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    private static string? StoredPackagePath(string modDir)
    {
        string d = Path.Combine(modDir, StoredDir), z = Path.Combine(modDir, StoredZip);
        return Directory.Exists(d) ? d : File.Exists(z) ? z : null;
    }

    // ── Query ─────────────────────────────────────────────────────────────────

    public IReadOnlyList<InstalledMod> GetInstalled()
    {
        var list = new List<InstalledMod>();
        if (!Directory.Exists(_contentRoot)) return list;

        foreach (string dir in Directory.EnumerateDirectories(_contentRoot))
        {
            var mod = ReadState(dir);
            if (mod != null) list.Add(mod);
        }
        return list.OrderBy(m => m.Info.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Reads mod.json from a package (zip or folder) without installing it.</summary>
    public static PackageInfo? ReadPackageInfo(string path)
    {
        using var src = PackageSource.Open(path);
        return src.ReadInfo();
    }

    // ── Validate (dry run) ────────────────────────────────────────────────────

    /// <summary>Checks a package without touching the game or the registry.</summary>
    public ValidationReport Validate(string path)
    {
        var r = new ValidationReport();
        try
        {
            using var src = PackageSource.Open(path);
            r.Info = src.ReadInfo();
            if (r.Info == null) r.Errors.Add($"Missing {PackageManifest}.");
            else if (string.IsNullOrWhiteSpace(r.Info.Name)) r.Errors.Add($"{PackageManifest} needs a non-empty \"name\".");

            var files = src.Files();
            if (files.Count == 0) r.Errors.Add($"No files under {PackageFilesDir}/.");

            string? ownId = r.Info == null || string.IsNullOrWhiteSpace(r.Info.Name) ? null : MakeId(r.Info.Name);
            var owned = GetInstalled()
                .Where(m => m.Id != ownId)
                .SelectMany(m => m.Files.Select(f => (f.Path, Owner: m.Info.Name)))
                .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Owner, StringComparer.OrdinalIgnoreCase);

            foreach (var (rel, _) in files)
            {
                if (!TryResolve(rel, out string full, out string? why))
                {
                    r.Errors.Add($"Unsafe or disallowed path: {PackageFilesDir}/{rel} ({why})");
                    continue;
                }
                string norm = Normalize(rel);
                if (owned.TryGetValue(norm, out var owner)) r.Conflicts.Add($"{norm} (owned by {owner})");

                if (File.Exists(full)) r.OverwrittenFiles.Add(norm); else r.NewFiles.Add(norm);
            }

            if (r.Conflicts.Count > 0) r.Errors.Add("Files conflict with other installed content mods.");
            foreach (var f in r.NewFiles.Where(f => f.EndsWith(".dcx", StringComparison.OrdinalIgnoreCase)))
                r.Warnings.Add($"{f} is a .dcx that does not exist in the game folder — check the path (e.g. msg/ENGLISH/…).");
        }
        catch (Exception ex)
        {
            r.Errors.Add(ex.Message);
        }
        return r;
    }

    // ── Install (register) ────────────────────────────────────────────────────

    /// <param name="path">A .zip or a folder.</param>
    /// <param name="session">Session mods are removed entirely on cleanup (CLI use).</param>
    public InstallResult Install(string path, bool session = false)
    {
        try
        {
            using var src = PackageSource.Open(path);

            var info = src.ReadInfo();
            if (info == null) return Fail($"Package has no {PackageManifest}.");
            if (string.IsNullOrWhiteSpace(info.Name)) return Fail($"{PackageManifest} must contain a non-empty \"name\".");

            var payload = src.Files();
            foreach (var (rel, _) in payload)
                if (!TryResolve(rel, out _, out string? why))
                    return Fail($"Unsafe or disallowed path in package: {PackageFilesDir}/{rel} ({why})");
            if (payload.Count == 0)
                return Fail($"Package has no files under {PackageFilesDir}/.");

            string id = MakeId(info.Name);
            var existing = GetInstalled();

            // Reinstall of the same mod: remove the old copy first (reverts it if applied).
            if (existing.Any(m => m.Id == id))
            {
                var un = Uninstall(id, force: true);
                if (!un.Success) return Fail($"Could not replace existing install: {un.Error}");
                existing = GetInstalled();
            }

            var owned = existing.SelectMany(m => m.Files.Select(f => (f.Path, Owner: m.Info.Name)))
                                .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                                .ToDictionary(g => g.Key, g => g.First().Owner, StringComparer.OrdinalIgnoreCase);
            var conflicts = payload
                .Select(p => Normalize(p.Rel))
                .Where(owned.ContainsKey)
                .Select(p => $"{p}  (owned by {owned[p]})")
                .ToList();
            if (conflicts.Count > 0)
                return new InstallResult(false, "Files conflict with another installed content mod. Uninstall it first.", null, conflicts);

            string modDir = Path.Combine(_contentRoot, id);
            Directory.CreateDirectory(modDir);
            src.StoreInto(modDir, path);

            var mod = new InstalledMod { Id = id, Info = info, InstalledUtc = DateTime.UtcNow, Applied = false, Session = session };
            foreach (var (rel, _) in payload)
                mod.Files.Add(new InstalledFile { Path = Normalize(rel) });
            WriteState(modDir, mod);

            return new InstallResult(true, null, mod, Array.Empty<string>());
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }

        static InstallResult Fail(string msg) => new(false, msg, null, Array.Empty<string>());
    }

    // ── Apply / revert ────────────────────────────────────────────────────────

    /// <summary>Applies installed content mods that are not already applied (all, or only <paramref name="ids"/>).</summary>
    public IReadOnlyList<string> ApplyAll(IEnumerable<string>? ids = null)
    {
        var filter = ids == null ? null : new HashSet<string>(ids);
        var errors = new List<string>();
        foreach (var m in GetInstalled().Where(m => !m.Applied && (filter == null || filter.Contains(m.Id))))
        {
            var err = Apply(m.Id);
            if (err != null) errors.Add($"{m.Info.Name}: {err}");
        }
        return errors;
    }

    /// <summary>Reverts applied content mods (all, or only <paramref name="ids"/>) — forced, used when the game closes.</summary>
    public IReadOnlyList<string> RevertAll(IEnumerable<string>? ids = null)
    {
        var filter = ids == null ? null : new HashSet<string>(ids);
        var errors = new List<string>();
        foreach (var m in GetInstalled().Where(m => m.Applied && (filter == null || filter.Contains(m.Id))))
        {
            var r = Revert(m.Id, force: true);
            if (!r.Success) errors.Add($"{m.Info.Name}: {r.Error}");
        }
        return errors;
    }

    /// <summary>Reverts, then fully uninstalls, every session (CLI-installed) mod. Returns errors.</summary>
    public IReadOnlyList<string> RemoveSessionMods()
    {
        var errors = new List<string>();
        foreach (var m in GetInstalled().Where(m => m.Session))
        {
            var r = Uninstall(m.Id, force: true);
            if (!r.Success) errors.Add($"{m.Info.Name}: {r.Error}");
        }
        return errors;
    }

    /// <summary>Writes the mod's files into the game dir, backing up originals. Null on success.</summary>
    public string? Apply(string id)
    {
        string modDir = Path.Combine(_contentRoot, id);
        var mod = ReadState(modDir);
        if (mod == null) return "Mod is not installed.";
        if (mod.Applied) return null;

        string? stored = StoredPackagePath(modDir);
        if (stored == null) return "Stored package is missing.";

        try
        {
            using var src = PackageSource.Open(stored);
            var payload = src.Files();
            foreach (var (rel, _) in payload)
                if (!TryResolve(rel, out _, out string? why)) return $"Unsafe path in package: {rel} ({why})";

            string backupDir = Path.Combine(modDir, "backup");
            Directory.CreateDirectory(backupDir);
            mod.Files.Clear();
            mod.Applied = true;          // set first so a mid-apply failure can be rolled back via Revert
            WriteState(modDir, mod);

            try
            {
                foreach (var (rel, extractTo) in payload)
                {
                    TryResolve(rel, out string dest, out _);
                    string norm = Normalize(rel);
                    var rec = new InstalledFile { Path = norm };

                    if (File.Exists(dest))
                    {
                        string bak = Path.Combine(backupDir, norm.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                        File.Copy(dest, bak, overwrite: true);
                        rec.HadOriginal = true;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    extractTo(dest);
                    rec.Sha256 = HashFile(dest);

                    mod.Files.Add(rec);
                    WriteState(modDir, mod);
                }
                return null;
            }
            catch (Exception ex)
            {
                var r = Revert(id, force: true);
                return $"Apply failed and was rolled back: {ex.Message}" +
                       (r.Success ? "" : $" (rollback incomplete: {r.Error})");
            }
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Restores originals and removes files the mod added; the package stays installed.
    /// If any file changed since it was applied and <paramref name="force"/> is false,
    /// nothing is touched and the changed files are returned.
    /// </summary>
    public UninstallResult Revert(string id, bool force = false)
    {
        string modDir = Path.Combine(_contentRoot, id);
        var mod = ReadState(modDir);
        if (mod == null)
            return new UninstallResult(false, "Mod is not installed.", Array.Empty<string>());
        if (!mod.Applied)
            return new UninstallResult(true, null, Array.Empty<string>());

        try
        {
            var modified = new List<string>();
            foreach (var f in mod.Files)
            {
                if (string.IsNullOrEmpty(f.Sha256)) continue;
                TryResolve(f.Path, out string full, out _);
                if (File.Exists(full) && !string.Equals(HashFile(full), f.Sha256, StringComparison.OrdinalIgnoreCase))
                    modified.Add(f.Path);
            }
            if (modified.Count > 0 && !force)
                return new UninstallResult(false, "Some files changed since they were applied.", modified);

            string backupDir = Path.Combine(modDir, "backup");
            foreach (var f in mod.Files)
            {
                TryResolve(f.Path, out string full, out _);
                string bak = Path.Combine(backupDir, f.Path.Replace('/', Path.DirectorySeparatorChar));

                if (f.HadOriginal)
                {
                    if (File.Exists(bak))
                        File.Copy(bak, full, overwrite: true);
                }
                else if (File.Exists(full))
                {
                    File.Delete(full);
                    PruneEmptyDirs(Path.GetDirectoryName(full)!);
                }
            }

            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, recursive: true);

            foreach (var f in mod.Files) { f.HadOriginal = false; f.Sha256 = ""; }
            mod.Applied = false;
            WriteState(modDir, mod);
            return new UninstallResult(true, null, modified);
        }
        catch (Exception ex)
        {
            return new UninstallResult(false, ex.Message, Array.Empty<string>());
        }
    }

    // ── Uninstall (remove entirely) ───────────────────────────────────────────

    public UninstallResult Uninstall(string id, bool force = false)
    {
        string modDir = Path.Combine(_contentRoot, id);
        if (ReadState(modDir) == null)
            return new UninstallResult(false, "Mod is not installed.", Array.Empty<string>());

        var r = Revert(id, force);
        if (!r.Success) return r;

        try
        {
            Directory.Delete(modDir, recursive: true);
            return r;
        }
        catch (Exception ex)
        {
            return new UninstallResult(false, ex.Message, Array.Empty<string>());
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    public static string MakeId(string name)
    {
        var chars = name.Trim().ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        string id = string.Join("-", new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return id.Length == 0 ? "mod" : id;
    }

    /// <summary>Resolves a package-relative path to a full path inside the game dir; rejects escapes.</summary>
    private bool TryResolve(string rel, out string full, out string? why)
    {
        full = ""; why = null;
        if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel)) { why = "absolute path"; return false; }

        string candidate = Path.GetFullPath(Path.Combine(_gameDir, rel.Replace('/', Path.DirectorySeparatorChar)));
        string root = _gameDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { why = "escapes the game folder"; return false; }

        // Content mods must not overwrite code mods, content-mod state, or the loader.
        string relNorm = Normalize(candidate[root.Length..]);
        if (relNorm.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)) { why = "inside mods/"; return false; }
        if (relNorm.Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase)) { why = "the mod loader dll"; return false; }

        full = candidate;
        return true;
    }

    private static string Normalize(string rel) => rel.Replace('\\', '/').TrimStart('/');

    private static string HashFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    private static InstalledMod? ReadState(string modDir)
    {
        string p = Path.Combine(modDir, StateFile);
        if (!File.Exists(p)) return null;
        try { return JsonSerializer.Deserialize<InstalledMod>(File.ReadAllText(p), Json); }
        catch { return null; }
    }

    private static void WriteState(string modDir, InstalledMod mod)
    {
        Directory.CreateDirectory(modDir);
        File.WriteAllText(Path.Combine(modDir, StateFile), JsonSerializer.Serialize(mod, Json));
    }

    private void PruneEmptyDirs(string dir)
    {
        string root = _gameDir.TrimEnd(Path.DirectorySeparatorChar);
        while (dir.Length > root.Length &&
               dir.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
               Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir)!;
        }
    }
}
