using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DarkSoulsModLoader.Services.Saves;

/// <summary>
/// A save-manager command as it travels from a CLI process (or a GUI page) to the owner
/// process over the named pipe. Path overrides are per-command; only the profile/folder
/// selection is persisted in config.
/// </summary>
public sealed class SaveRequest
{
    public string Command { get; set; } = "";

    // Per-command overrides (never persisted unless the command is "configure").
    public string? ProfileRoot { get; set; }
    public string? BackupRoot { get; set; }
    public int? BackupRetention { get; set; }
    public string? LivePath { get; set; }

    // Selection (persisted by the owner when supplied).
    public string? Profile { get; set; }
    public string? Folder { get; set; }

    // State selectors.
    public string? Name { get; set; }
    public string? NewName { get; set; }
    public string? Backup { get; set; }

    public int ClientPid { get; set; }

    /// <summary>Commands that change save state or selection; these trigger a Saves-page refresh.</summary>
    public static bool IsMutation(string command) =>
        command is "import" or "load" or "rename" or "delete" or
            "create-profile" or "select" or "configure";
}

/// <summary>One JSON line returned by the owner's pipe server.</summary>
public sealed class SaveResponse
{
    public int ExitCode { get; set; }
    public string Json { get; set; } = "";
    public string Human { get; set; } = "";
    public bool FromOwner { get; set; }
    public int OwnerPid { get; set; }
}

/// <summary>Data collected while the repository runs; JSON formatting is added later.</summary>
public sealed class SaveOutcome
{
    public int ExitCode { get; init; }
    public Dictionary<string, object?> Payload { get; init; } = new();
    public string Human { get; init; } = "";

    public static SaveOutcome Ok(Dictionary<string, object?> payload, string human) =>
        new() { ExitCode = 0, Payload = payload, Human = human };

    public static SaveOutcome Error(string message) =>
        new()
        {
            ExitCode = 1,
            Payload = new Dictionary<string, object?> { ["success"] = false, ["error"] = message },
            Human = "error: " + message,
        };
}

/// <summary>Who executed a command and where its page refresh happened.</summary>
public sealed class SaveExecutionContext
{
    public string ServedBy { get; init; } = "standalone";
    public int? OwnerPid { get; init; }
    public int ClientPid { get; init; }
    public bool AppliedOnUiThread { get; init; }
}

public sealed class SaveOwnerInfo
{
    public int Pid { get; set; }
    public string PipeName { get; set; } = "";
    public string DataDirectory { get; set; } = "";
    public DateTime StartedUtc { get; set; }
}

public sealed class OwnerProbe
{
    public bool Exists { get; init; }
    public SaveOwnerInfo? Info { get; init; }
}

public sealed class SaveStateRecord
{
    public string Name { get; init; } = "";
    public string Profile { get; init; } = "";
    public string Folder { get; init; } = "";
    public string RelativePath { get; init; } = "";
    public string FilePath { get; init; } = "";
    public long Size { get; init; }
    public DateTime LastWriteUtc { get; init; }
}

public sealed class SaveBackupRecord
{
    public string Id { get; init; } = "";
    public string FilePath { get; init; } = "";
    public long Size { get; init; }
    public DateTime CreatedUtc { get; init; }
}

public sealed class LiveSaveInfo
{
    public string? Path { get; init; }
    public bool Exists { get; init; }
    public bool OverrideUsed { get; init; }
    public IReadOnlyList<string> SearchedPaths { get; init; } = Array.Empty<string>();
}

public sealed class LoadResult
{
    public SaveBackupRecord? Backup { get; init; }
    public int BackupsPruned { get; init; }
}

public static class SaveJson
{
    public static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    /// <summary>Wire format for the pipe (one line).</summary>
    public static readonly JsonSerializerOptions Wire = new();

    public static string PrettySerialize(object value) => JsonSerializer.Serialize(value, Pretty);

    public static string WireSerialize(object value) => JsonSerializer.Serialize(value, Wire);
}
