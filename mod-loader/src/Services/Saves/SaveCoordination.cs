using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace DarkSoulsModLoader.Services.Saves;

/// <summary>Raised when an owner exists but cannot safely be used; callers must not fall back to a second writer.</summary>
public sealed class SaveOwnerUnavailableException : Exception
{
    public SaveOwnerUnavailableException(string message) : base(message) { }
    public SaveOwnerUnavailableException(string message, Exception inner) : base(message, inner) { }
}

public static class SaveProcess
{
    public static bool IsGameRunning()
    {
        try { return Process.GetProcessesByName("DarkSoulsRemastered").Length > 0; }
        catch { return false; }
    }
}

/// <summary>
/// Cross-process lock used only when no owner is running. It serializes standalone CLI commands
/// (config read-modify-write plus save file mutation) so two agents cannot write at once.
/// </summary>
public static class SaveConfigLock
{
    public static async Task<FileStream?> AcquireAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var dir = ConfigService.ResolveDataDirectory();
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "save-config.lock");
        var deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                if (DateTime.UtcNow >= deadline) return null;
            }
            catch (UnauthorizedAccessException)
            {
                if (DateTime.UtcNow >= deadline) return null;
            }

            await Task.Delay(50, ct);
        }
    }
}

/// <summary>Lets the open Saves page refresh after a command, on the UI thread.</summary>
public static class SaveUiState
{
    private static int _commandRefreshCount;

    public static bool PageLoaded { get; set; }

    public static int CommandRefreshCount => Volatile.Read(ref _commandRefreshCount);

    public static event EventHandler? StateChanged;

    public static void RequestRefresh()
    {
        Interlocked.Increment(ref _commandRefreshCount);
        StateChanged?.Invoke(null, EventArgs.Empty);
    }
}

public static class SaveUiDispatcher
{
    public static Task InvokeAsync(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }
}

/// <summary>
/// The single GUI instance that owns save state. Starts an owner lock and named-pipe command
/// server at process start. A second GUI (or a CLI process) forwards commands here.
/// </summary>
public static class SaveOwnerHost
{
    private static readonly object Sync = new();
    private static FileStream? _ownerLock;
    private static CancellationTokenSource? _cts;
    private static Task? _serverTask;
    private static string? _pipeName;

    public static bool IsOwner
    {
        get { lock (Sync) return _ownerLock != null; }
    }

    public static string? PipeName
    {
        get { lock (Sync) return _pipeName; }
    }

    public static string OwnerLockPath =>
        Path.Combine(ConfigService.ResolveDataDirectory(), "save-owner.lock");

    public static string OwnerInfoPath =>
        Path.Combine(ConfigService.ResolveDataDirectory(), "save-owner.json");

    public static bool TryStart()
    {
        lock (Sync)
        {
            if (_ownerLock != null) return true;

            var dir = ConfigService.ResolveDataDirectory();
            Directory.CreateDirectory(dir);

            FileStream ownerLock;
            try
            {
                ownerLock = new FileStream(OwnerLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }

            // A standalone CLI may already be mid-write. Owner commands take the config lock per
            // command, so the owner can start immediately and will wait for that writer.
            _ownerLock = ownerLock;
            _pipeName = BuildPipeName(dir);

            var info = new SaveOwnerInfo
            {
                Pid = Environment.ProcessId,
                PipeName = _pipeName,
                DataDirectory = dir,
                StartedUtc = DateTime.UtcNow,
            };
            try
            {
                File.WriteAllText(OwnerInfoPath, SaveJson.WireSerialize(info));
            }
            catch
            {
                // The lock is what matters; a missing info file is handled by the client retry.
            }

            AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();

            _cts = new CancellationTokenSource();
            _serverTask = Task.Run(() => ServerLoopAsync(_pipeName, _cts.Token));
            return true;
        }
    }

    public static void Stop()
    {
        lock (Sync)
        {
            try { _cts?.Cancel(); } catch { }
            try { _ownerLock?.Dispose(); } catch { }
            _ownerLock = null;
            _pipeName = null;
            try { if (File.Exists(OwnerInfoPath)) File.Delete(OwnerInfoPath); } catch { }
        }
    }

    /// <summary>True when some process holds the owner lock. Info may be null for a moment while it starts.</summary>
    public static OwnerProbe ProbeOwner()
    {
        var dir = ConfigService.ResolveDataDirectory();
        Directory.CreateDirectory(dir);

        FileStream? probe = null;
        try
        {
            probe = new FileStream(OwnerLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            // Held by another process (or by us in another code path).
        }
        catch (UnauthorizedAccessException)
        {
            // Treat an inaccessible lock as an owner: refusing to write is safer than a second writer.
        }

        if (probe != null)
        {
            probe.Dispose();
            return new OwnerProbe { Exists = false };
        }

        SaveOwnerInfo? info = null;
        try
        {
            if (File.Exists(OwnerInfoPath))
                info = JsonSerializer.Deserialize<SaveOwnerInfo>(File.ReadAllText(OwnerInfoPath), SaveJson.Wire);
        }
        catch
        {
            // Retried by the client.
        }

        return new OwnerProbe { Exists = true, Info = info };
    }

    private static string BuildPipeName(string dataDirectory)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataDirectory.ToLowerInvariant())));
        var user = Environment.UserName;
        foreach (var c in Path.GetInvalidFileNameChars())
            user = user.Replace(c, '_');
        return $"DarkSoulsModLoader.SaveState.{user}.{hash[..12]}";
    }

    private static async Task ServerLoopAsync(string pipeName, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(
                    pipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            }
            catch
            {
                await DelaySafe(250, ct);
                continue;
            }

            try
            {
                await server.WaitForConnectionAsync(ct);
                _ = Task.Run(() => HandleClientAsync(server, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                server.Dispose();
                break;
            }
            catch
            {
                server.Dispose();
                await DelaySafe(100, ct);
            }
        }
    }

    private static async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        using (server)
        using (var reader = new StreamReader(server, Encoding.UTF8, false, 4096, leaveOpen: true))
        using (var writer = new StreamWriter(server, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true })
        {
            SaveResponse response;
            try
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) return;

                var request = JsonSerializer.Deserialize<SaveRequest>(line, SaveJson.Wire)
                              ?? throw new InvalidDataException("Empty save command.");
                response = await SaveCommandGateway.ExecuteLocalAsync(request, owner: true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                response = SaveCommandGateway.BuildErrorResponse(ex.Message, owner: true, clientPid: 0);
            }

            try
            {
                await writer.WriteLineAsync(SaveJson.WireSerialize(response));
                await writer.FlushAsync();
            }
            catch
            {
                // The client went away; nothing more to do.
            }
        }
    }

    private static async Task DelaySafe(int milliseconds, CancellationToken ct)
    {
        try { await Task.Delay(milliseconds, ct); }
        catch (OperationCanceledException) { }
    }
}

public static class SavePipeClient
{
    public static async Task<SaveResponse> ForwardAsync(
        SaveRequest request, TimeSpan timeout, CancellationToken ct = default)
    {
        var info = await WaitForOwnerInfoAsync(ct);
        if (info == null || string.IsNullOrWhiteSpace(info.PipeName))
            throw new SaveOwnerUnavailableException(
                "A DarkSoulsModLoader instance owns save state but its command pipe is not ready. " +
                "Wait for the window to finish opening, or close and reopen the app, then retry. " +
                "No standalone write was attempted.");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        try
        {
            using var pipe = new NamedPipeClientStream(
                ".", info.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

            await pipe.ConnectAsync(5000, cts.Token);

            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
            {
                AutoFlush = true,
            };

            await writer.WriteLineAsync(JsonSerializer.Serialize(request, SaveJson.Wire));
            await writer.FlushAsync();

            var line = await reader.ReadLineAsync(cts.Token);
            if (line == null)
                throw new SaveOwnerUnavailableException(
                    "The running DarkSoulsModLoader instance closed the command pipe before replying. " +
                    "No standalone write was attempted.");

            var response = JsonSerializer.Deserialize<SaveResponse>(line, SaveJson.Wire)
                           ?? throw new SaveOwnerUnavailableException(
                               "The running DarkSoulsModLoader instance returned an empty reply. " +
                               "No standalone write was attempted.");
            response.FromOwner = true;
            response.OwnerPid = info.Pid;
            return response;
        }
        catch (SaveOwnerUnavailableException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new SaveOwnerUnavailableException(
                "Timed out waiting for the running DarkSoulsModLoader instance to answer. " +
                "No standalone write was attempted.");
        }
        catch (Exception ex)
        {
            throw new SaveOwnerUnavailableException(
                "Could not talk to the running DarkSoulsModLoader instance: " + ex.Message +
                ". No standalone write was attempted.", ex);
        }
    }

    private static async Task<SaveOwnerInfo?> WaitForOwnerInfoAsync(CancellationToken ct)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            var probe = SaveOwnerHost.ProbeOwner();
            if (!probe.Exists) return null;
            if (probe.Info != null && !string.IsNullOrWhiteSpace(probe.Info.PipeName))
                return probe.Info;
            try { await Task.Delay(100, ct); }
            catch (OperationCanceledException) { return null; }
        }
        return SaveOwnerHost.ProbeOwner().Info;
    }
}

/// <summary>
/// One entry point for CLI and GUI save commands. Owner present: forward. No owner: run
/// standalone under the config lock. Owner present but broken: fail; never create a second writer.
/// </summary>
public static class SaveCommandGateway
{
    private static readonly SemaphoreSlim LocalGate = new(1, 1);

    public static async Task<SaveResponse> ExecuteAsync(
        SaveRequest request, TimeSpan? forwardTimeout = null, CancellationToken ct = default)
    {
        if (SaveOwnerHost.IsOwner)
            return await ExecuteLocalAsync(request, owner: true);

        var probe = SaveOwnerHost.ProbeOwner();
        if (probe.Exists)
            return await SavePipeClient.ForwardAsync(request, forwardTimeout ?? TimeSpan.FromMinutes(5), ct);

        var configLock = await SaveConfigLock.AcquireAsync(TimeSpan.FromMinutes(2), ct);
        if (configLock == null)
            throw new SaveOwnerUnavailableException(
                "Another process is writing save state (config lock held). Retry when it finishes.");

        try
        {
            // Re-check after acquiring: the GUI may have become the owner between probe and lock.
            probe = SaveOwnerHost.ProbeOwner();
            if (probe.Exists)
            {
                // Release before forwarding. The owner takes the same lock per command.
                configLock.Dispose();
                configLock = null;
                return await SavePipeClient.ForwardAsync(request, forwardTimeout ?? TimeSpan.FromMinutes(5), ct);
            }

            return await ExecuteLocalAsync(request, owner: false);
        }
        finally
        {
            configLock?.Dispose();
        }
    }

    public static async Task<SaveResponse> ExecuteLocalAsync(SaveRequest request, bool owner)
    {
        await LocalGate.WaitAsync();
        FileStream? configLock = null;
        try
        {
            if (owner)
            {
                // Serialize with a standalone CLI that was already mid-command when this owner started.
                configLock = await SaveConfigLock.AcquireAsync(TimeSpan.FromMinutes(2));
                if (configLock == null)
                    throw new SaveOwnerUnavailableException(
                        "Another process is writing save state (config lock held). Retry when it finishes.");
            }

            var context = new SaveExecutionContext
            {
                ServedBy = owner ? "owner" : "standalone",
                OwnerPid = owner ? Environment.ProcessId : null,
                ClientPid = request.ClientPid > 0 ? request.ClientPid : Environment.ProcessId,
                AppliedOnUiThread = owner,
            };

            SaveOutcome outcome;
            if (owner)
            {
                // Keep the 185 MB copy off the UI thread; page state is refreshed back on it.
                outcome = await Task.Run(() => new SaveCommandExecutor(new ConfigService(), request).ExecuteAsync());
                if (SaveRequest.IsMutation(request.Command))
                {
                    try { await SaveUiDispatcher.InvokeAsync(SaveUiState.RequestRefresh); }
                    catch { /* the completed command still stands */ }
                }
            }
            else
            {
                outcome = await new SaveCommandExecutor(new ConfigService(), request).ExecuteAsync();
            }

            return BuildResponse(outcome, context);
        }
        finally
        {
            configLock?.Dispose();
            LocalGate.Release();
        }
    }

    public static SaveResponse BuildErrorResponse(string message, bool owner, int clientPid) =>
        BuildResponse(
            SaveOutcome.Error(message),
            new SaveExecutionContext
            {
                ServedBy = owner ? "owner" : "standalone",
                OwnerPid = owner ? Environment.ProcessId : null,
                ClientPid = clientPid > 0 ? clientPid : Environment.ProcessId,
                AppliedOnUiThread = owner,
            });

    public static SaveResponse BuildResponse(SaveOutcome outcome, SaveExecutionContext context)
    {
        var payload = new Dictionary<string, object?>();
        foreach (var pair in outcome.Payload)
            payload[pair.Key] = pair.Value;

        payload["servedBy"] = context.ServedBy;
        payload["processId"] = Environment.ProcessId;
        if (context.OwnerPid != null) payload["ownerPid"] = context.OwnerPid;
        if (context.ClientPid > 0) payload["clientPid"] = context.ClientPid;
        payload["appliedOnUiThread"] = context.AppliedOnUiThread;

        if (context.ServedBy == "owner")
        {
            payload["savesPageLoaded"] = SaveUiState.PageLoaded;
            payload["savesPageRefreshes"] = SaveUiState.CommandRefreshCount;
        }

        return new SaveResponse
        {
            ExitCode = outcome.ExitCode,
            Json = SaveJson.PrettySerialize(payload),
            Human = outcome.Human,
            FromOwner = context.ServedBy == "owner",
            OwnerPid = context.OwnerPid ?? 0,
        };
    }
}
