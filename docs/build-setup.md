# Build Setup (fresh machine)

How to build the injector, the mod framework, the mod manager/CLI and the AutoLoad mod from a clean checkout.

## Prerequisites

- .NET 10 SDK
- Visual Studio with the "Desktop development with C++" (MSVC) workload, for the injector
- A UXM-extracted Dark Souls Remastered install (the AutoLoad mod's offsets are for DSR 1.3.1)
- `dearxan.lib` in `mod-framework/DS1Mod.Injector/`. It is checked in (verify with `git ls-files mod-framework/DS1Mod.Injector/dearxan.lib`). If it is missing, build it (needs Rust):

  ```powershell
  git clone https://github.com/tremwil/dearxan.git
  cd dearxan
  cargo build --release --features ffi
  ```

  Copy `target/release/dearxan.lib` into `mod-framework/DS1Mod.Injector/`. See `mod-framework/DS1Mod.Injector/ARXAN_SETUP.md`.

## Build steps (from the repo root)

1. Full production build: the injector `dinput8.dll`, the .NET framework libraries, and staging into `publish/` (including `publish/framework/`, which the loader deploys from):

   ```powershell
   scripts\build.bat
   ```

2. Build the AutoLoad mod. `build.bat` does not build or stage it yet:

   ```powershell
   dotnet build bundled-mods/DS1Mod.AutoLoad -c Release
   ```

   The loader finds the output in `bundled-mods/DS1Mod.AutoLoad/bin/Release/net10.0-windows` by walking up from its own exe.

3. Build the mod manager and CLI:

   ```powershell
   dotnet build mod-loader -c Debug
   ```

## Run

```powershell
dotnet run --no-build --project mod-loader -- --headless --auto-load-character 2 --revert-on-game-close
```

- `--auto-load-character <0-9>` picks the character slot. It skips the logos and menus and loads straight into the world, with no OS-level input.
- First use: add `--game-dir "<path to DSR>" --save-game-dir` to persist the game folder.
- Combine with `--save-load` for a fixed starting state. Full reference: `mod-loader/CLI.md`.

## ARM Windows machines

DSR is x64 and runs under emulation on ARM Windows, so everything that runs inside the game must be x64:

- **Injector:** build for x64, and install the "MSVC x64/x86 build tools" component in the VS installer.

  ```powershell
  MSBuild mod-framework\DS1Mod.Injector\DS1Mod.Injector.vcxproj -p:Configuration=Release -p:Platform=x64
  ```

  Check the project file name and whether `scripts/build.bat` passes a platform.
- **`dearxan.lib`:** the checked-in one is most likely x64. If you rebuild it:

  ```powershell
  rustup target add x86_64-pc-windows-msvc
  cargo build --release --features ffi --target x86_64-pc-windows-msvc
  ```

  The output is under `target/x86_64-pc-windows-msvc/release/`.
- **.NET runtime:** the framework loads .NET via hostfxr inside the x64 game process, so install the x64 .NET 10 runtime too.
- **Mod DLLs and loader:** AnyCPU, fine as ARM64 or x64.

Untested on ARM. dearxan's DRM neutering, function hooks and memory scanning may behave differently under emulation.

## Known gaps

- `scripts/build.bat` does not stage `DS1Mod.AutoLoad`.
- The AutoLoad mod still has heavy diagnostic logging (`MonitorAfter()`), and the MenuProbe research mod is still in the tree.
- AutoLoad uses hard-coded DSR 1.3.1 offsets and will not work on other exe versions.
