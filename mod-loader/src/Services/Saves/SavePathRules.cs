using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace DarkSoulsModLoader.Services.Saves;

/// <summary>
/// Path rules for profiles, folders and savestates. Everything here is deliberately strict:
/// names come from the command line and end up as file names, so no component may escape
/// the profile root or use a Windows-reserved name.
/// </summary>
public static class SavePathRules
{
    public const int DefaultBackupRetention = 10;
    public const int MaxBackupRetention = 1000;
    public const string SaveExtension = ".sl2";

    private static readonly Regex NameRegex =
        new(@"^[A-Za-z0-9][A-Za-z0-9 ._()\[\]-]{0,63}$", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string DefaultProfileRoot =>
        Path.Combine(ConfigService.ResolveDataDirectory(), "saves");

    /// <summary>Default backup area sits next to the profile root, so a --save-profile-root test stays isolated.</summary>
    public static string DefaultBackupRootFor(string profileRoot)
    {
        var full = Path.GetFullPath(profileRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(full);
        var leaf = Path.GetFileName(full);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(leaf))
            return Path.Combine(ConfigService.ResolveDataDirectory(), "save-backups");
        return Path.Combine(parent, leaf + "-backups");
    }

    public static string NormalizeDirectory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var expanded = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        return Path.GetFullPath(expanded);
    }

    public static string NormalizeDirectoryOrNull(string? value)
    {
        var path = NormalizeDirectory(value);
        return string.IsNullOrEmpty(path) ? null! : path;
    }

    public static string NormalizeProfileName(string? value)
    {
        var name = (value ?? "").Trim();
        if (name.Length == 0)
            throw new ArgumentException("A profile name is required.");
        ValidateComponent(name, "profile");
        return name;
    }

    public static string NormalizeStateName(string? value)
    {
        var name = (value ?? "").Trim();
        if (name.EndsWith(SaveExtension, StringComparison.OrdinalIgnoreCase))
            name = name[..^SaveExtension.Length];
        if (name.Length == 0)
            throw new ArgumentException("A savestate name is required.");
        ValidateComponent(name, "savestate");
        return name;
    }

    public static string NormalizeBackupId(string? value)
    {
        var id = (value ?? "").Trim();
        if (id.EndsWith(SaveExtension, StringComparison.OrdinalIgnoreCase))
            id = id[..^SaveExtension.Length];
        if (id.Length == 0)
            throw new ArgumentException("A backup id is required.");
        ValidateComponent(id, "backup");
        return id;
    }

    /// <summary>Folder is a relative path of safe components; "" means the profile root.</summary>
    public static string NormalizeFolder(string? value)
    {
        var raw = (value ?? "").Trim().Replace('\\', '/');
        if (raw.Length == 0) return "";
        if (raw.StartsWith('/') || Path.IsPathRooted(raw))
            throw new ArgumentException("--save-folder must be a relative path inside the profile.");
        if (raw.Contains(':'))
            throw new ArgumentException("--save-folder must not contain a drive or colon.");

        var parts = raw.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "";
        if (parts.Length > 16)
            throw new ArgumentException("--save-folder is nested too deeply (max 16 levels).");

        foreach (var part in parts)
        {
            if (part == "." || part == "..")
                throw new ArgumentException("--save-folder must not contain . or .. components.");
            ValidateComponent(part, "folder");
        }

        return string.Join('/', parts);
    }

    public static int NormalizeRetention(int value)
    {
        if (value < 1) return DefaultBackupRetention;
        return Math.Min(value, MaxBackupRetention);
    }

    public static string ProfileDirectory(string profileRoot, string profile) =>
        Path.Combine(profileRoot, NormalizeProfileName(profile));

    public static string FolderDirectory(string profileRoot, string profile, string folder)
    {
        var dir = ProfileDirectory(profileRoot, profile);
        var normal = NormalizeFolder(folder);
        if (normal.Length == 0) return dir;

        var combined = Path.GetFullPath(Path.Combine(dir, normal.Replace('/', Path.DirectorySeparatorChar)));
        EnsureUnder(dir, combined, "--save-folder");
        return combined;
    }

    public static string StatePath(string profileRoot, string profile, string folder, string name)
    {
        var normalized = NormalizeStateName(name);
        var dir = FolderDirectory(profileRoot, profile, folder);
        var path = Path.Combine(dir, normalized + SaveExtension);
        EnsureUnder(ProfileDirectory(profileRoot, profile), path, "savestate");
        return path;
    }

    public static string BackupPath(string backupRoot, string id) =>
        Path.Combine(backupRoot, NormalizeBackupId(id) + SaveExtension);

    public static string DefaultStateName(DateTime now) => "save-" + now.ToString("yyyy-MM-dd-HHmmss");

    public static bool IsSamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void ValidateComponent(string value, string kind)
    {
        if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"Invalid {kind} name: {value}");
        if (value.EndsWith('.') || value.EndsWith(' '))
            throw new ArgumentException($"The {kind} name must not end with a dot or space: {value}");
        if (ReservedNames.Contains(value))
            throw new ArgumentException($"The {kind} name is reserved by Windows: {value}");
        if (!NameRegex.IsMatch(value))
            throw new ArgumentException(
                $"Invalid {kind} name '{value}'. Use letters, digits, spaces, dots, underscores, dashes, parentheses or brackets (max 64).");
    }

    private static void EnsureUnder(string root, string candidate, string what)
    {
        var rootFull = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var candidateFull = Path.GetFullPath(candidate);
        if (!candidateFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"{what} escapes the profile directory: {candidate}");
    }
}
