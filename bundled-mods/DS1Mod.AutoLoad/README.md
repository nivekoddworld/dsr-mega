# Auto Load

Boots straight into a chosen character: skips the title prompt, opens Load Game, loads the configured row. Config: mods/autoload.json

Build: `dotnet build -c Release` -> copy `bin/Release/net10.0*/DS1Mod.AutoLoad.dll` into `<game>/mods/`
(or load it with `DarkSoulsModLoader --headless --code-mod <dll> --revert-on-game-close`).
