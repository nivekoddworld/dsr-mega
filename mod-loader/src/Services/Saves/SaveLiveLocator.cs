using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DarkSoulsModLoader.Services.Saves;

/// <summary>
/// Finds DRAKS0005.sl2. DSR normally writes it under
/// Documents\NBGI\DARK SOULS REMASTERED\&lt;steam id&gt;\, which may be redirected to OneDrive.
/// An explicit --save-live override wins and may name the file or its folder.
/// </summary>
public static class SaveLiveLocator
{
    public const string SaveFileName = "DRAKS0005.sl2";

    public static LiveSaveInfo Locate(string? overridePath)
    {
        var searched = new List<string>();

        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            var full = SavePathRules.NormalizeDirectory(overridePath);
            if (File.Exists(full))
                return new LiveSaveInfo { Path = full, Exists = true, OverrideUsed = true, SearchedPaths = searched };

            if (Directory.Exists(full))
            {
                var found = FindNewest(full);
                if (found != null)
                    return new LiveSaveInfo { Path = found, Exists = true, OverrideUsed = true, SearchedPaths = searched };
                searched.Add(full);
                return new LiveSaveInfo
                {
                    Path = Path.Combine(full, SaveFileName),
                    Exists = false,
                    OverrideUsed = true,
                    SearchedPaths = searched,
                };
            }

            // A missing override is treated as the expected file unless it clearly names a folder.
            searched.Add(full);
            var looksLikeFile =
                full.EndsWith(".sl2", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(full), SaveFileName, StringComparison.OrdinalIgnoreCase);
            return new LiveSaveInfo
            {
                Path = looksLikeFile ? full : Path.Combine(full, SaveFileName),
                Exists = false,
                OverrideUsed = true,
                SearchedPaths = searched,
            };
        }

        foreach (var baseDir in CandidateBases())
        {
            searched.Add(baseDir);
            if (!Directory.Exists(baseDir)) continue;
            var found = FindNewest(baseDir);
            if (found != null)
                return new LiveSaveInfo { Path = found, Exists = true, OverrideUsed = false, SearchedPaths = searched };
        }

        var firstExisting = searched.FirstOrDefault(Directory.Exists);
        return new LiveSaveInfo
        {
            Path = firstExisting == null ? null : Path.Combine(firstExisting, SaveFileName),
            Exists = false,
            OverrideUsed = false,
            SearchedPaths = searched,
        };
    }

    private static IEnumerable<string> CandidateBases()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full;
            try { full = Path.GetFullPath(path); }
            catch { return; }
            if (seen.Add(full)) result.Add(full);
        }

        string DsrUnder(string root) => Path.Combine(root, "NBGI", "DARK SOULS REMASTERED");

        try
        {
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            Add(DsrUnder(documents));
        }
        catch { }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
        {
            Add(DsrUnder(Path.Combine(userProfile, "Documents")));

            foreach (var variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            {
                var oneDrive = Environment.GetEnvironmentVariable(variable);
                if (!string.IsNullOrWhiteSpace(oneDrive))
                    Add(DsrUnder(Path.Combine(oneDrive, "Documents")));
            }

            // Custom OneDrive folder names ("OneDrive - Contoso").
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(userProfile, "OneDrive*", SearchOption.TopDirectoryOnly))
                    Add(DsrUnder(Path.Combine(dir, "Documents")));
            }
            catch { }
        }

        return result;
    }

    /// <summary>Depth 2 covers both &lt;base&gt;\DRAKS0005.sl2 and &lt;base&gt;\&lt;steam id&gt;\DRAKS0005.sl2.</summary>
    private static string? FindNewest(string directory)
    {
        var candidates = new List<string>();

        void Visit(string dir, int depth)
        {
            try
            {
                var direct = Path.Combine(dir, SaveFileName);
                if (File.Exists(direct)) candidates.Add(direct);
                if (depth <= 0) return;
                foreach (var sub in Directory.EnumerateDirectories(dir))
                    Visit(sub, depth - 1);
            }
            catch
            {
                // Ignore unreadable folders; detection is best effort.
            }
        }

        Visit(directory, 2);
        return candidates
            .OrderByDescending(GetLastWriteUtcSafe)
            .FirstOrDefault();
    }

    private static DateTime GetLastWriteUtcSafe(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch { return DateTime.MinValue; }
    }
}
