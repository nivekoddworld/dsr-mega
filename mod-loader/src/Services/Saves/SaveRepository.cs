using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DarkSoulsModLoader.Services.Saves;

/// <summary>
/// Opaque whole-file savestate storage. No decryption or parsing of DRAKS0005.sl2: a savestate
/// is a byte-for-byte copy. Loads are always preceded by a timestamped backup of the live save.
/// </summary>
public sealed class SaveRepository
{
    public IReadOnlyList<string> ListProfiles(string profileRoot, string? backupRoot = null)
    {
        if (!Directory.Exists(profileRoot)) return Array.Empty<string>();
        var backupFull = string.IsNullOrWhiteSpace(backupRoot) ? null : Path.GetFullPath(backupRoot);
        return Directory.EnumerateDirectories(profileRoot)
            .Where(d => backupFull == null ||
                        !string.Equals(Path.GetFullPath(d), backupFull, StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n) && !n!.StartsWith('.'))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<SaveStateRecord> ListStates(string profileRoot, string profile)
    {
        var dir = SavePathRules.ProfileDirectory(profileRoot, profile);
        if (!Directory.Exists(dir)) return Array.Empty<SaveStateRecord>();

        var records = new List<SaveStateRecord>();
        foreach (var file in Directory.EnumerateFiles(dir, "*" + SavePathRules.SaveExtension, SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(dir, file).Replace('\\', '/');
            var folder = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
            records.Add(new SaveStateRecord
            {
                Name = Path.GetFileNameWithoutExtension(file),
                Profile = profile,
                Folder = folder,
                RelativePath = relative,
                FilePath = file,
                Size = GetLengthSafe(file),
                LastWriteUtc = GetLastWriteUtcSafe(file),
            });
        }

        return records
            .OrderBy(r => r.Folder, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public int CountStates(string profileRoot, string profile) =>
        ListStates(profileRoot, profile).Count;

    public void EnsureProfile(string profileRoot, string profile)
    {
        Directory.CreateDirectory(SavePathRules.ProfileDirectory(profileRoot, profile));
    }

    public SaveStateRecord Import(string liveSavePath, string profileRoot, string profile, string folder, string? requestedName)
    {
        if (!File.Exists(liveSavePath))
            throw new FileNotFoundException($"Live save not found: {liveSavePath}", liveSavePath);

        var dir = SavePathRules.FolderDirectory(profileRoot, profile, folder);
        Directory.CreateDirectory(dir);

        var now = DateTime.Now;
        var name = requestedName == null
            ? MakeUniqueName(dir, SavePathRules.DefaultStateName(now))
            : SavePathRules.NormalizeStateName(requestedName);
        var target = SavePathRules.StatePath(profileRoot, profile, folder, name);

        if (SavePathRules.IsSamePath(liveSavePath, target))
            throw new InvalidOperationException("The live save and the import target are the same file.");

        if (File.Exists(target))
            throw new IOException($"A savestate named '{name}' already exists in '{DisplayFolder(folder)}'.");

        var temp = TempPathFor(target);
        try
        {
            File.Copy(liveSavePath, temp, overwrite: true);
            File.Move(temp, target);
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
        }
        finally
        {
            TryDelete(temp);
        }

        return ToRecord(profileRoot, profile, target);
    }

    public LoadResult Load(string sourcePath, string liveSavePath, string backupRoot, int retention)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException($"Savestate not found: {sourcePath}", sourcePath);

        var liveDir = Path.GetDirectoryName(Path.GetFullPath(liveSavePath));
        if (string.IsNullOrEmpty(liveDir))
            throw new InvalidOperationException("The live save path has no parent directory.");
        Directory.CreateDirectory(liveDir);

        // Copy the source first: this keeps a backup load working even when retention prunes it later.
        var temp = Path.Combine(liveDir, "." + Path.GetFileName(liveSavePath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        SaveBackupRecord? backup = null;
        try
        {
            File.Copy(sourcePath, temp, overwrite: true);

            if (File.Exists(liveSavePath))
                backup = CreateBackup(liveSavePath, backupRoot);

            File.Move(temp, liveSavePath, overwrite: true);
            File.SetLastWriteTimeUtc(liveSavePath, DateTime.UtcNow);
        }
        finally
        {
            TryDelete(temp);
        }

        var pruned = PruneBackups(backupRoot, retention, backup?.FilePath);
        return new LoadResult { Backup = backup, BackupsPruned = pruned };
    }

    public SaveStateRecord Rename(string profileRoot, string profile, string folder, string name, string newName)
    {
        var source = SavePathRules.StatePath(profileRoot, profile, folder, name);
        if (!File.Exists(source))
            throw new FileNotFoundException($"Savestate not found: {DisplayFolder(folder)}/{name}{SavePathRules.SaveExtension}", source);

        var target = SavePathRules.StatePath(profileRoot, profile, folder, newName);
        if (File.Exists(target))
            throw new IOException($"A savestate named '{newName}' already exists in '{DisplayFolder(folder)}'.");
        if (SavePathRules.IsSamePath(source, target))
            throw new InvalidOperationException("The new name is the same as the current name.");

        File.Move(source, target);
        return ToRecord(profileRoot, profile, target);
    }

    public SaveStateRecord Delete(string profileRoot, string profile, string folder, string name)
    {
        var path = SavePathRules.StatePath(profileRoot, profile, folder, name);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Savestate not found: {DisplayFolder(folder)}/{name}{SavePathRules.SaveExtension}", path);

        var record = ToRecord(profileRoot, profile, path);
        File.Delete(path);
        return record;
    }

    public IReadOnlyList<SaveBackupRecord> ListBackups(string backupRoot)
    {
        if (!Directory.Exists(backupRoot)) return Array.Empty<SaveBackupRecord>();
        return Directory.EnumerateFiles(backupRoot, "*" + SavePathRules.SaveExtension, SearchOption.TopDirectoryOnly)
            .Select(file => new SaveBackupRecord
            {
                Id = Path.GetFileNameWithoutExtension(file),
                FilePath = file,
                Size = GetLengthSafe(file),
                CreatedUtc = GetLastWriteUtcSafe(file),
            })
            .OrderByDescending(b => b.CreatedUtc)
            .ThenByDescending(b => b.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public SaveBackupRecord? FindBackup(string backupRoot, string id)
    {
        var path = SavePathRules.BackupPath(backupRoot, id);
        if (!File.Exists(path)) return null;
        return new SaveBackupRecord
        {
            Id = Path.GetFileNameWithoutExtension(path),
            FilePath = path,
            Size = GetLengthSafe(path),
            CreatedUtc = GetLastWriteUtcSafe(path),
        };
    }

    private SaveBackupRecord CreateBackup(string liveSavePath, string backupRoot)
    {
        Directory.CreateDirectory(backupRoot);

        var stamp = DateTime.Now;
        var id = stamp.ToString("yyyyMMdd-HHmmss-fff");
        var target = Path.Combine(backupRoot, id + SavePathRules.SaveExtension);
        for (int n = 2; File.Exists(target); n++)
        {
            id = stamp.ToString("yyyyMMdd-HHmmss-fff") + "-" + n;
            target = Path.Combine(backupRoot, id + SavePathRules.SaveExtension);
        }

        var temp = TempPathFor(target);
        try
        {
            File.Copy(liveSavePath, temp, overwrite: true);
            File.Move(temp, target);
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
        }
        finally
        {
            TryDelete(temp);
        }

        return new SaveBackupRecord
        {
            Id = id,
            FilePath = target,
            Size = GetLengthSafe(target),
            CreatedUtc = GetLastWriteUtcSafe(target),
        };
    }

    private int PruneBackups(string backupRoot, int retention, string? keepPath)
    {
        retention = SavePathRules.NormalizeRetention(retention);
        var ordered = ListBackups(backupRoot)
            .OrderBy(b => b.CreatedUtc)
            .ThenBy(b => b.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ordered.Count <= retention) return 0;

        int remaining = ordered.Count;
        int pruned = 0;
        foreach (var backup in ordered)
        {
            if (remaining <= retention) break;
            if (keepPath != null && SavePathRules.IsSamePath(backup.FilePath, keepPath)) continue;
            try
            {
                File.Delete(backup.FilePath);
                remaining--;
                pruned++;
            }
            catch
            {
                // A backup we cannot delete must not break the load that already succeeded.
            }
        }
        return pruned;
    }

    private static SaveStateRecord ToRecord(string profileRoot, string profile, string path)
    {
        var dir = SavePathRules.ProfileDirectory(profileRoot, profile);
        var relative = Path.GetRelativePath(dir, path).Replace('\\', '/');
        var folder = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
        return new SaveStateRecord
        {
            Name = Path.GetFileNameWithoutExtension(path),
            Profile = profile,
            Folder = folder,
            RelativePath = relative,
            FilePath = path,
            Size = GetLengthSafe(path),
            LastWriteUtc = GetLastWriteUtcSafe(path),
        };
    }

    private static string MakeUniqueName(string directory, string baseName)
    {
        var name = baseName;
        for (int n = 2; File.Exists(Path.Combine(directory, name + SavePathRules.SaveExtension)); n++)
            name = baseName + "-" + n;
        return name;
    }

    private static string TempPathFor(string target) =>
        Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");

    private static string DisplayFolder(string folder) => string.IsNullOrEmpty(folder) ? "(root)" : folder;

    private static long GetLengthSafe(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }

    private static DateTime GetLastWriteUtcSafe(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch { return DateTime.MinValue; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }
}
