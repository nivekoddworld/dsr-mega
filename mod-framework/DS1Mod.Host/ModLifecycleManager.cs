using System.Reflection;
using DS1Mod.Core;
using DS1Mod.Core.Memory;
using DS1Mod.Core.Native;
using DS1Mod.Modding;
using DS1Mod.Rendering;
using SoulsFormats;

namespace DS1Mod.Host;

internal sealed class ModLifecycleManager : IDisposable
{
    private sealed record LoadedMod(
        IGameMod Mod,
        ModAssemblyLoadContext Alc,
        string DllPath);

    private readonly List<LoadedMod> _mods   = new();
    private readonly SnapshotList<IGameMod> _modList = new();   // what the event pump iterates
    private readonly SnapshotList<IGuiMod>  _guiList = new();   // what the ImGui renderer iterates
    private ModContext? _modCtx;
    private bool _hotReload;
    private FileSystemWatcher? _watcher;
    private readonly Dictionary<string, Timer> _debounce = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _reloadGate = new();
    private readonly GameHooks       _hooks  = new();
    private readonly GameReader      _reader = new();
    private readonly GameWriter      _writer = new();
    private          EventPump?      _pump;
    private          ImGuiRenderer?  _renderer;

    // Host/SDK assemblies that may end up beside mods but are never themselves
    // mods — skip them so we don't spin up a load context for each.
    private static readonly HashSet<string> FrameworkDlls = new(StringComparer.OrdinalIgnoreCase)
    {
        "DS1Mod.Core.dll", "DS1Mod.SDK.dll", "DS1Mod.Host.dll", "DS1Mod.Rendering.dll",
    };

    public void LoadMods(string gameDir, string modsDir)
    {
        // Set console to UTF-8 to properly display em dashes and other Unicode characters
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        Console.WriteLine($"[DS1Mod.Host] Game dir: {gameDir}");
        Console.WriteLine($"[DS1Mod.Host] Mods dir: {modsDir}");

        if (!Directory.Exists(modsDir))
        {
            Console.WriteLine(
                $"[DS1Mod.Host] Mods directory does not exist — nothing to load. " +
                $"Create '{modsDir}' and put mod DLLs in it.");
            return;
        }

        var dllPaths = Directory.EnumerateFiles(modsDir, "*.dll")
            .Where(p => !FrameworkDlls.Contains(Path.GetFileName(p)))
            .ToList();

        Console.WriteLine($"[DS1Mod.Host] Found {dllPaths.Count} candidate DLL(s) in mods dir.");

        // ── Phase 1: load assemblies, instantiate mods ────────────────
        var modCtx = new ModContext(_hooks, _reader, _writer, modsDir);
        _modCtx = modCtx;
        // Hot reload: opt-in via mods/.hotreload (written by the loader's --hot-reload) or DS1MOD_HOTRELOAD=1.
        _hotReload = File.Exists(Path.Combine(modsDir, ".hotreload")) || Environment.GetEnvironmentVariable("DS1MOD_HOTRELOAD") == "1";
        var patchCtx = new PatchContext(gameDir, modsDir);

        foreach (string dll in dllPaths)
        {
            try { InstantiateMod(dll); }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[DS1Mod.Host] Failed to instantiate {Path.GetFileName(dll)}: {ex}");
            }
        }

        Console.WriteLine($"[DS1Mod.Host] Instantiated {_mods.Count} mod(s).");
        if (_mods.Count == 0)
        {
            Console.WriteLine(
                "[DS1Mod.Host] No mods loaded. Check that your mod class is public, " +
                "non-abstract, has a parameterless constructor, implements IGameMod " +
                "(e.g. via ModBase), and references the deployed DS1Mod.SDK.");
        }

        // ── Phase 2: Load bonfire ESD + run patchers ──────────────────
        LoadSharedBonfireEsd(patchCtx, gameDir);

        foreach (var lm in _mods)
        {
            var mod = lm.Mod;
            if (mod is not IGamePatcher patcher) continue;
            try
            {
                Console.WriteLine($"[DS1Mod.Host] Patching: {mod.Name}");
                patchCtx.SetCurrentMod(mod.Name);
                patcher.Patch(patchCtx);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[DS1Mod.Host] Patch failed for {mod.Name}: {ex.Message}");
            }
        }

        WriteSharedBonfireEsd(patchCtx, gameDir);

        // ── Phase 3: OnLoad ───────────────────────────────────────────
        foreach (var lm in _mods)
        {
            var mod = lm.Mod;
            try
            {
                mod.OnLoad(modCtx);
                Console.WriteLine($"[DS1Mod.Host] Loaded: {mod.Name} v{mod.Version} by {mod.Author}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[DS1Mod.Host] OnLoad failed for {mod.Name}: {ex.Message}");
            }
        }

        foreach (var lm in _mods) { _modList.Add(lm.Mod); if (lm.Mod is IGuiMod g) _guiList.Add(g); RegisterTicks(lm.Mod); }
        _pump = new EventPump(_hooks, _modList);
        Console.WriteLine("[DS1Mod.Host] Event pump started — listening for game events.");

        // ── Phase 4: ImGui overlay ────────────────────────────────────
        if (_guiList.Count > 0 || _hotReload)
        {
            _renderer = new ImGuiRenderer(_guiList);
            Console.WriteLine($"[DS1Mod.Host] ImGui renderer started ({_guiList.Count} overlay mod(s)).");
        }

        if (_hotReload) StartWatcher(modsDir);
    }

    private void InstantiateMod(string dllPath)
    {
        var lm = CreateMod(dllPath);
        if (lm != null) _mods.Add(lm);
    }

    /// <summary>Loads a mod DLL into its own context and constructs it. Does not register or call OnLoad.</summary>
    private LoadedMod? CreateMod(string dllPath)
    {
        string file = Path.GetFileName(dllPath);
        Console.WriteLine($"[DS1Mod.Host] Inspecting {file}...");

        var alc = new ModAssemblyLoadContext(dllPath);

        Assembly asm;
        try
        {
            // Hot reload loads from bytes so the file on disk is never locked (a rebuild can overwrite it).
            asm = _hotReload ? alc.LoadFromStream(new MemoryStream(File.ReadAllBytes(dllPath))) : alc.LoadFromAssemblyPath(dllPath);
        }
        catch (Exception ex)
        {
            // BadImageFormatException = native / non-.NET DLL; that's fine to skip.
            Console.Error.WriteLine($"[DS1Mod.Host]   {file}: could not load as a .NET assembly: {ex.Message}");
            alc.Unload();
            return null;
        }

        Type[] types;
        try
        {
            types = asm.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            // A dependency of one of the mod's public types failed to load. The
            // LoaderExceptions are the actual reason — surface them so the author
            // knows what's missing (usually an un-deployed dependency DLL).
            Console.Error.WriteLine($"[DS1Mod.Host]   {file}: some types failed to load:");
            foreach (var le in ex.LoaderExceptions)
                if (le is not null) Console.Error.WriteLine($"[DS1Mod.Host]     - {le.Message}");
            types = ex.Types.Where(t => t is not null).ToArray()!;
        }

        IGameMod? mod = null;
        foreach (var type in types)
        {
            if (type.IsAbstract || !typeof(IGameMod).IsAssignableFrom(type)) continue;
            try
            {
                mod = (IGameMod)Activator.CreateInstance(type)!;
                break;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[DS1Mod.Host]   {file}: '{type.FullName}' implements IGameMod but could not be " +
                    $"constructed (needs a public parameterless constructor): {ex.Message}");
            }
        }

        if (mod is null)
        {
            // Silently skip — this is normal for dependency DLLs (e.g. DiscordRPC.dll)
            // that get copied next to the mod but are not mods themselves.
            alc.Unload();
            return null;
        }

        Console.WriteLine($"[DS1Mod.Host]   {file}: found mod '{mod.Name}'.");
        return new LoadedMod(mod, alc, dllPath);
    }

    // ── hot reload ────────────────────────────────────────────────────────────

    private void StartWatcher(string modsDir)
    {
        try
        {
            _watcher = new FileSystemWatcher(modsDir, "*.dll") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size, EnableRaisingEvents = true };
            FileSystemEventHandler h = (_, e) => QueueReload(e.FullPath);
            _watcher.Changed += h; _watcher.Created += h;
            _watcher.Renamed += (_, e) => QueueReload(e.FullPath);
            Console.WriteLine("[DS1Mod.Host] Hot reload ON - watching mods/*.dll for changes.");
        }
        catch (Exception ex) { Console.Error.WriteLine($"[DS1Mod.Host] Hot reload watcher failed: {ex.Message}"); }
    }

    // A single build writes the file several times; wait for the writes to settle before reloading.
    private void QueueReload(string path)
    {
        if (FrameworkDlls.Contains(Path.GetFileName(path))) return;
        lock (_debounce)
        {
            if (_debounce.TryGetValue(path, out var t)) t.Dispose();
            _debounce[path] = new Timer(_ => { lock (_debounce) _debounce.Remove(path); ReloadMod(path); }, null, 600, Timeout.Infinite);
        }
    }

    /// <summary>
    /// Unloads the running copy of the mod at <paramref name="path"/> and returns a weak reference to its load context (null when none ran).
    /// Kept in its own non-inlined method so no local of the caller can keep the old mod alive while we wait for it to be collected.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private WeakReference? UnloadExisting(string path)
    {
        var old = _mods.FirstOrDefault(m => string.Equals(m.DllPath, path, StringComparison.OrdinalIgnoreCase));
        if (old == null) return null;
        Console.WriteLine($"[DS1Mod.Host] Hot reload: unloading {old.Mod.Name} v{old.Mod.Version}...");
        _modList.Remove(old.Mod);
        if (old.Mod is IGuiMod og) _guiList.Remove(og);
        TickDispatcher.Unsubscribe(old.Mod); // no more ticks into a mod that is unloading
        try { old.Mod.OnUnload(); } catch (Exception ex) { Console.Error.WriteLine($"[DS1Mod.Host]   OnUnload threw: {ex.Message}"); }
        ReleaseNative(old.Mod); // safety net: hooks and patches the mod forgot to undo
        _mods.Remove(old);
        var alcRef = new WeakReference(old.Alc);
        old.Alc.Unload();
        return alcRef;
    }

    private void ReloadMod(string path)
    {
        lock (_reloadGate)
        {
            string file = Path.GetFileName(path);
            if (_modCtx is null) return;
            LoadedMod? fresh = null;
            for (int attempt = 0; attempt < 10 && fresh is null; attempt++)
            {
                try { fresh = CreateMod(path); break; }
                catch (IOException) { Thread.Sleep(300); }              // still being written
                catch (Exception ex) { Console.Error.WriteLine($"[DS1Mod.Host] Hot reload: {file} failed to load, keeping the old version: {ex.Message}"); return; }
            }
            if (fresh is null) { Console.WriteLine($"[DS1Mod.Host] Hot reload: {file} is not a mod (or could not be read) - ignored."); return; }

            WeakReference? oldAlcRef = UnloadExisting(path);

            try
            {
                fresh.Mod.OnLoad(_modCtx);
                _mods.Add(fresh);
                _modList.Add(fresh.Mod);
                RegisterTicks(fresh.Mod);
                if (fresh.Mod is IGuiMod g)
                {
                    _guiList.Add(g);
                    _renderer ??= new ImGuiRenderer(_guiList);
                }
                if (fresh.Mod is IGamePatcher) Console.WriteLine($"[DS1Mod.Host]   note: {fresh.Mod.Name} is a game patcher; patches are NOT re-applied on hot reload.");
                Console.WriteLine($"[DS1Mod.Host] Hot reload: {fresh.Mod.Name} v{fresh.Mod.Version} loaded.");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[DS1Mod.Host] Hot reload: OnLoad failed for {fresh.Mod.Name}: {ex.Message}");
                fresh.Alc.Unload();
            }

            if (oldAlcRef != null)
            {
                for (int i = 0; i < 20 && oldAlcRef.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(150); }
                Console.WriteLine(oldAlcRef.IsAlive
                    ? "[DS1Mod.Host]   old version is still referenced (a hook/thread/timer was not cleaned up in OnUnload) - it will leak until restart."
                    : "[DS1Mod.Host]   old version fully unloaded.");
            }
        }
    }

    private void LoadSharedBonfireEsd(PatchContext patchCtx, string gameDir)
    {
        try
        {
            string talkDir = Path.Combine(gameDir, @"script\talk");
            string[] bndPaths = Directory.GetFiles(talkDir, "*.talkesdbnd.dcx");

            // Detect the bonfire ESD size: all 74 bonfire scripts are byte-for-byte
            // identical, so they share a size that appears far more often than any
            // other entry size. Works on both vanilla (23012) and already-patched files.
            var sizeCounts = new Dictionary<int, int>();
            foreach (string p in bndPaths)
            {
                BND3 b = BND3.Read(DCX.Decompress(p, out _));
                foreach (var f in b.Files)
                    sizeCounts[f.Bytes.Length] = sizeCounts.GetValueOrDefault(f.Bytes.Length) + 1;
            }
            if (sizeCounts.Count == 0) { Console.WriteLine("[DS1Mod.Host] Warning: no talkesdbnd entries found."); return; }

            var (bonfireSize, count) = sizeCounts.OrderByDescending(kv => kv.Value).First();
            if (count < 5) { Console.WriteLine("[DS1Mod.Host] Warning: bonfire ESD not found — bonfire modifications skipped."); return; }

            patchCtx.BonfireEsdSize = bonfireSize;

            // Load one instance, strip any custom slots from a previous run, hand to mods.
            foreach (string p in bndPaths)
            {
                BND3 b = BND3.Read(DCX.Decompress(p, out _));
                var entry = b.Files.FirstOrDefault(f => f.Bytes.Length == bonfireSize);
                if (entry == null) continue;

                var editor = new EsdEditor(ESD.Read(entry.Bytes));
                editor.ResetCustomBonfireSlots();
                patchCtx.BonfireEsd = editor;
                Console.WriteLine($"[DS1Mod.Host] Loaded bonfire ESD template ({bonfireSize} bytes, {count} instances)");
                return;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[DS1Mod.Host] Error loading bonfire ESD: {ex.Message}");
        }
    }

    private void WriteSharedBonfireEsd(PatchContext patchCtx, string gameDir)
    {
        if (patchCtx.BonfireEsd == null) return;

        try
        {
            string talkDir = Path.Combine(gameDir, @"script\talk");
            byte[] modifiedEsdBytes = patchCtx.BonfireEsd.Esd.Write();
            int bonfireSize = patchCtx.BonfireEsdSize;

            int filesModified = 0;
            foreach (string bndPath in Directory.GetFiles(talkDir, "*.talkesdbnd.dcx"))
            {
                byte[] dec = DCX.Decompress(bndPath, out DCX.Type type);
                BND3 bnd = BND3.Read(dec);

                bool changed = false;
                foreach (BinderFile file in bnd.Files)
                {
                    if (file.Bytes.Length != bonfireSize) continue;
                    file.Bytes = modifiedEsdBytes;
                    changed = true;
                }

                if (changed)
                {
                    File.WriteAllBytes(bndPath, DCX.Compress(bnd.Write(), type));
                    filesModified++;
                }
            }

            if (filesModified > 0)
                Console.WriteLine($"[DS1Mod.Host] Wrote bonfire ESD to {filesModified} file(s)");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[DS1Mod.Host] Error writing bonfire ESD: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _renderer?.Dispose();
        _pump?.Dispose();

        foreach (var lm in _mods)
        {
            TickDispatcher.Unsubscribe(lm.Mod);
            try { lm.Mod.OnUnload(); } catch { }
            ReleaseNative(lm.Mod);
            lm.Alc.Unload();
        }

        _mods.Clear();
    }

    /// <summary>Subscribe a mod to the per-frame loops it overrides (game thread and/or render thread).</summary>
    private static void RegisterTicks(IGameMod mod)
    {
        if (mod is not ITickMod t || !(t.WantsGameTick || t.WantsRenderTick)) return;
        try { TickDispatcher.Register(mod, t); Console.WriteLine($"[DS1Mod.Host]   {mod.Name}: ticks game={t.WantsGameTick} render={t.WantsRenderTick}"); }
        catch (Exception ex) { Console.Error.WriteLine($"[DS1Mod.Host]   tick registration failed for {mod.Name}: {ex.Message}"); }
    }

    /// <summary>Remove any hook, byte patch or tick subscription a mod still owns.</summary>
    private static void ReleaseNative(IGameMod mod)
    {
        try { HookRegistry.ReleaseOwner(mod); BytePatches.ReleaseOwner(mod); TickDispatcher.Unsubscribe(mod); }
        catch (Exception ex) { Console.Error.WriteLine($"[DS1Mod.Host]   releasing native resources of {mod.Name} failed: {ex.Message}"); }
    }
}
