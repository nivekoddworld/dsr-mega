using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DS1Mod.Core;
using DS1Mod.Core.Native;
using Iced.Intel;

namespace DS1Mod.SDK;

/// <summary>
/// Base class for DS1 mods. Inherit this instead of implementing
/// <see cref="IGameMod"/> directly — all lifecycle methods are virtual
/// no-ops so you only override what you need.
///
/// To patch game files before any map loads, also implement
/// <see cref="IGamePatcher"/> and override <see cref="Patch"/>:
///
///   public class MyMod : ModBase, IGamePatcher {
///       public override string Name    => "My Mod";
///       public override string Version => "1.0.0";
///       public override string Author  => "YourName";
///
///       public void Patch(IPatchContext ctx) {
///           // modify files in ctx.GameDir here
///       }
///
///       public override void OnLoad(IModContext ctx) {
///           ctx.Hooks.BossKilled += kill => Console.WriteLine($"Killed {kill.BossName}!");
///       }
///   }
/// </summary>
public abstract class ModBase : IGameMod, ITickMod
{
    /// <summary>
    /// The mod's configuration. Access after calling LoadConfigAsync.
    /// </summary>
    protected ModConfig? Config { get; set; }

    public abstract string Name    { get; }
    public abstract string Version { get; }
    public abstract string Author  { get; }

    public virtual void OnLoad  (IModContext ctx) { }
    public virtual void OnUnload()                { }
    public virtual void OnTick  ()                { }

    // ── Per-frame loops ────────────────────────────────────────────────────
    // Override either one and the host subscribes the mod to that loop (and unsubscribes it on unload / hot-reload).

    /// <summary>
    /// Main simulation thread, once per player update, before the game's own player movement code runs. Use it for race-free
    /// input, movement and state changes. Only runs while a player character exists (not on menus or loading screens).
    /// </summary>
    public virtual void OnGameTick() { }

    /// <summary>Render thread, once per presented frame, before the ImGui overlays are drawn.</summary>
    public virtual void OnRenderTick() { }

    bool ITickMod.WantsGameTick   => Overrides(nameof(OnGameTick));
    bool ITickMod.WantsRenderTick => Overrides(nameof(OnRenderTick));
    private bool Overrides(string method) => GetType().GetMethod(method)!.DeclaringType != typeof(ModBase);

    // ── Native helpers (owned by this mod, released automatically on unload) ─

    /// <summary>
    /// Install a chainable code hook at <c>exe + rva</c>. <paramref name="emit"/> assembles your code with Iced; it must preserve
    /// the registers and flags the game relies on (use <see cref="CodeGen.EmitSafeCall"/> to call managed code).
    /// </summary>
    protected HookHandle InstallHook(long rva, Action<Assembler> emit, HookPoint point = HookPoint.Before)
        => HookRegistry.Install(this, rva, emit, point);

    /// <summary>Patch <c>exe + rva</c> in place. With <paramref name="expected"/> set, a mismatching build refuses the patch (returns false).</summary>
    protected bool PatchBytes(long rva, byte[] bytes, byte[]? expected = null) => BytePatches.Apply(this, rva, bytes, expected);

    /// <summary>Undo this mod's patch at <paramref name="rva"/>.</summary>
    protected void UnpatchBytes(long rva) => BytePatches.Remove(this, rva);

    /// <summary>Allocate RWX memory within +-2 GB of the exe (shared pool; never freed).</summary>
    protected static nint AllocCave(int size) => CaveAllocator.Allocate(size);

    /// <summary>Remove every hook, byte patch and tick subscription this mod owns. The host calls this on unload; mods may call it early.</summary>
    public void ReleaseNative()
    {
        HookRegistry.ReleaseOwner(this);
        BytePatches.ReleaseOwner(this);
        TickDispatcher.Unsubscribe(this);
    }

    /// <summary>
    /// Called by the mod loader to initialize the mod's configuration schema.
    /// Override this to set up default config values and schema.
    /// </summary>
    public virtual void InitializeConfig(ModConfig config) { }

    /// <summary>
    /// Load the mod's configuration from the config file.
    /// Call this from OnLoad or during initialization.
    /// </summary>
    protected async Task LoadConfigAsync(string gameDir)
    {
        var configDir = Path.Combine(gameDir, "mods", "config");
        var configPath = Path.Combine(configDir, $"{Name}.json");

        Directory.CreateDirectory(configDir);

        Config = await ModConfig.LoadAsync(Name, configPath);
        InitializeConfig(Config);
        await Config.SaveAsync();
    }

    /// <summary>
    /// Save the mod's configuration to the config file.
    /// Call this after making changes to Config.
    /// </summary>
    protected async Task SaveConfigAsync()
    {
        if (Config != null)
            await Config.SaveAsync();
    }
}
