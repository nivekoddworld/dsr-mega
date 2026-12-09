# Build Setup (fresh machine)

How to build the injector, the mod framework, the mod manager/CLI and the AutoLoad mod from a clean checkout of dsr-mega.

## Prerequisites

- .NET 10 SDK
- Visual Studio with the "Desktop development with C++" (MSVC) workload, for the injector
- A UXM-extracted Dark Souls Remastered install (the AutoLoad mod's offsets are for DSR 1.3.1)
- `dearxan.lib` in `framework/DS1Mod.Injector/`. It is checked in (verify with `git -C framework ls-files DS1Mod.Injector/dearxan.lib`). If it is missing, build it (needs Rust):

  ```powershell
  git clone https://github.com/tremwil/dearxan.git
  cd dearxan
  cargo build --release --features ffi
  ```

  Copy `target/release/dearxan.lib` into `framework/DS1Mod.Injector/`. See `framework/DS1Mod.Injector/ARXAN_SETUP.md`.

## Build steps (from the dsr-mega root)

1. Put the repos in place (see the root `README.md`):

   ```powershell
   powershell -File scripts/setup.ps1
   ```

2. Build the .NET projects: the framework libraries, the loader, the AutoLoad and Eval mods and the example mods:

   ```powershell
   dotnet build DS1Dev.slnx -c Release
   ```

3. Build the C++ injector (`dinput8.dll`). It is not part of `DS1Dev.slnx`:

   ```powershell
   MSBuild framework\DS1Mod.Injector\DS1Mod.Injector.vcxproj -p:Configuration=Release -p:Platform=x64
   ```

   The loader deploys the framework from a staged `framework/` folder (next to its exe, or `publish/framework/` up the tree; see `FrameworkDeployService.FindFrameworkSource`). The old `scripts/build.bat` produced that folder and was removed with the randomizer, so staging it is currently a manual step.

4. The loader finds the AutoLoad mod's output in `framework/mods/DS1Mod.AutoLoad/bin/Release/net10.0-windows` by walking up from its own exe.

## Run

```powershell
dotnet run --no-build --project loader -- --headless --auto-load-character 2 --revert-on-game-close
```

- `--auto-load-character <0-9>` picks the character slot. It skips the logos and menus and loads straight into the world, with no OS-level input.
- First use: add `--game-dir "<path to DSR>" --save-game-dir` to persist the game folder.
- Combine with `--save-load` for a fixed starting state. Full reference: `loader/CLI.md`.

## ARM Windows machines

DSR is x64 and runs under emulation on ARM Windows, so everything that runs inside the game must be x64:

- **Injector:** build for x64, and install the "MSVC x64/x86 build tools" component in the VS installer. Use the MSBuild command from step 3 above (it passes `-p:Platform=x64`).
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

- Nothing stages `framework/` for the loader any more (the old `scripts/build.bat` did). It needs a build script in the framework repo.
- The AutoLoad mod still has heavy diagnostic logging (`MonitorAfter()`), and the MenuProbe research mod is still in the example mods.
- AutoLoad uses hard-coded DSR 1.3.1 offsets and will not work on other exe versions.
