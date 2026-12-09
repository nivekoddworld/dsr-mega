#!/usr/bin/env python3
"""Create an empty DS1Mod code mod (a C# class library loaded inside the DSR process).

Usage:
    python tools/make_code_mod.py "My Mod"                       # -> example-mods/DS1Mod.MyMod/
    python tools/make_code_mod.py "My Mod" --author me --description "Does X"
    python tools/make_code_mod.py "My Mod" --out D:/somewhere    # -> D:/somewhere/DS1Mod.MyMod/
    python tools/make_code_mod.py "My Mod" --gui --patcher       # add IGuiMod / IGamePatcher stubs
    python tools/make_code_mod.py "My Mod" --json                # machine-readable result

Inside example-mods/ the project is also added to example-mods/DS1Mod.Mods.slnx and DS1Dev.slnx.
With --out elsewhere, a Directory.Build.props is written there (if none exists above) so the mod finds the
framework via DS1_FRAMEWORK_DIR or a sibling FirstFlame-Modding-Framework / framework folder. Next step: see docs/how-to-make-a-code-mod.md.
Standard library only; exit 0 = ok, 1 = failure, 2 = bad usage.
"""
import argparse, json, os, re, sys

REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
FRAMEWORK = os.path.join(REPO, "framework")
SDK = os.path.join(FRAMEWORK, "DS1Mod.SDK", "DS1Mod.SDK.csproj")
BUNDLED = os.path.join(REPO, "example-mods")

# Written next to mods created outside the example-mods repo, so $(FrameworkDir) resolves
FRAMEWORK_PROPS = """<Project>
  <PropertyGroup>
    <!-- Where the framework (DS1Mod.Core/SDK/Modding) lives: DS1_FRAMEWORK_DIR, else a sibling folder -->
    <FrameworkDir Condition="'$(DS1_FRAMEWORK_DIR)' != ''">$([MSBuild]::EnsureTrailingSlash('$(DS1_FRAMEWORK_DIR)'))</FrameworkDir>
    <FrameworkDir Condition="'$(FrameworkDir)' == '' and Exists('$(MSBuildThisFileDirectory)..\\FirstFlame-Modding-Framework\\DS1Mod.Core')">$(MSBuildThisFileDirectory)..\\FirstFlame-Modding-Framework\\</FrameworkDir>
    <FrameworkDir Condition="'$(FrameworkDir)' == '' and Exists('$(MSBuildThisFileDirectory)..\\framework\\DS1Mod.Core')">$(MSBuildThisFileDirectory)..\\framework\\</FrameworkDir>
  </PropertyGroup>
</Project>
"""


def has_props_above(folder):
    d = os.path.abspath(folder)
    while True:
        if os.path.exists(os.path.join(d, "Directory.Build.props")):
            return True
        up = os.path.dirname(d)
        if up == d:
            return False
        d = up


def pascal(name):
    words = re.findall(r"[A-Za-z0-9]+", name)
    return "".join(w[:1].upper() + w[1:] for w in words)


def rel(frm_dir, target):
    return os.path.relpath(target, frm_dir).replace("/", "\\")


def add_to_slnx(path, project_rel, root_style):
    """Insert a <Project Path=.../> line before the closing tag of the right group."""
    if not os.path.exists(path):
        return False
    text = open(path, encoding="utf-8-sig").read()
    if project_rel in text:
        return False
    line = '    <Project Path="%s" />\n' % project_rel if root_style else '  <Project Path="%s" />\n' % project_rel
    if root_style:
        marker = '<Folder Name="/example-mods/">'
        i = text.find(marker)
        if i < 0:
            return False
        j = text.find("</Folder>", i)
        text = text[:j] + line + "  " + text[j:]
    else:
        j = text.rfind("</Solution>")
        text = text[:j] + line + text[j:]
    open(path, "w", encoding="utf-8", newline="\n").write(text)
    return True


def main():
    ap = argparse.ArgumentParser(description="Create an empty DS1Mod code mod.")
    ap.add_argument("name", help='Human name, e.g. "Big Head Mode"')
    ap.add_argument("--out", help="parent folder (default: <repo>/example-mods)")
    ap.add_argument("--author", default="Unknown")
    ap.add_argument("--description", default="")
    ap.add_argument("--version", default="1.0.0")
    ap.add_argument("--gui", action="store_true", help="also implement IGuiMod (ImGui overlay, OnGui())")
    ap.add_argument("--patcher", action="store_true", help="also implement IGamePatcher (edit game files at load, needs DS1Mod.Modding)")
    ap.add_argument("--force", action="store_true", help="overwrite an existing folder")
    ap.add_argument("--json", action="store_true")
    a = ap.parse_args()

    ident = pascal(a.name)
    if not ident or ident[0].isdigit():
        print("error: name must contain letters and not start with a digit", file=sys.stderr)
        return 2
    project = "DS1Mod." + ident
    parent = os.path.abspath(a.out or BUNDLED)
    folder = os.path.join(parent, project)
    if os.path.exists(folder) and not a.force:
        print("error: %s already exists (use --force)" % folder, file=sys.stderr)
        return 1
    if not os.path.exists(SDK):
        print("error: SDK project not found at %s" % SDK, file=sys.stderr)
        return 1
    os.makedirs(folder, exist_ok=True)

    refs = ['    <ProjectReference Include="$(FrameworkDir)DS1Mod.SDK\\DS1Mod.SDK.csproj" />']
    if a.patcher:
        refs.append('    <ProjectReference Include="$(FrameworkDir)DS1Mod.Modding\\DS1Mod.Modding.csproj" />')
    csproj = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0%s</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>%s</AssemblyName>
    <RootNamespace>%s</RootNamespace>
  </PropertyGroup>

  <ItemGroup>
%s
  </ItemGroup>
</Project>
""" % ("-windows" if a.gui else "", project, project, "\n".join(refs))

    ifaces = ["ModBase"] + (["IGuiMod"] if a.gui else []) + (["IGamePatcher"] if a.patcher else [])
    usings = "using DS1Mod.Core;\nusing DS1Mod.SDK;\n" + ("using DS1Mod.Modding;\n" if a.patcher else "")
    extra = ""
    if a.gui:
        extra += "\n    // Called every frame on the render thread. Keep it fast and never throw.\n    public void OnGui()\n    {\n    }\n"
    if a.patcher:
        extra += "\n    // Runs once at load, before the game reads its files. Edit params/events/text here.\n    public void Patch(IPatchContext ctx)\n    {\n    }\n"
    cs = """%s
namespace %s;

public sealed class %sMod : %s
{
    public override string Name    => "%s";
    public override string Version => "%s";
    public override string Author  => "%s";

    private IModContext? _ctx;

    public override void OnLoad(IModContext ctx)
    {
        _ctx = ctx;
        // Subscribe to hooks here, e.g. ctx.Hooks.FogGateEntered += ...
    }

    // Called about every 500 ms while the game runs.
    public override void OnTick()
    {
    }

    public override void OnUnload()
    {
    }
%s}
""" % (usings, project, ident, ", ".join(ifaces), a.name.replace('"', ""), a.version, a.author.replace('"', ""), extra)

    readme = "# %s\n\n%s\n\nBuild: `dotnet build -c Release` -> copy `bin/Release/net10.0*/%s.dll` into `<game>/mods/`\n(or load it with `DarkSoulsModLoader --headless --code-mod <dll> --revert-on-game-close`).\n" % (a.name, a.description or "TODO: describe this mod.", project)

    files = {project + ".csproj": csproj, ident + "Mod.cs": cs, "README.md": readme}
    for n, c in files.items():
        open(os.path.join(folder, n), "w", encoding="utf-8", newline="\n").write(c)

    registered = []
    if not has_props_above(folder):
        open(os.path.join(parent, "Directory.Build.props"), "w", encoding="utf-8", newline="\n").write(FRAMEWORK_PROPS)
        registered.append(os.path.join(parent, "Directory.Build.props"))
    if os.path.normcase(parent) == os.path.normcase(BUNDLED):
        pr = "%s\\%s.csproj" % (project, project)
        if add_to_slnx(os.path.join(BUNDLED, "DS1Mod.Mods.slnx"), pr, False):
            registered.append("example-mods/DS1Mod.Mods.slnx")
        if add_to_slnx(os.path.join(REPO, "DS1Dev.slnx"), "example-mods/%s/%s.csproj" % (project, project), True):
            registered.append("DS1Dev.slnx")

    result = {"success": True, "folder": folder, "project": os.path.join(folder, project + ".csproj"),
              "source": os.path.join(folder, ident + "Mod.cs"), "registered_in": registered,
              "build": 'dotnet build "%s" -c Release' % os.path.join(folder, project + ".csproj"),
              "next": "docs/how-to-make-a-code-mod.md"}
    if a.json:
        print(json.dumps(result, indent=2))
    else:
        print("Created code mod %s" % folder)
        for n in files: print("  " + n)
        if registered: print("Added to: " + ", ".join(registered))
        print("Build: " + result["build"])
        print("Next:  docs/how-to-make-a-code-mod.md")
    return 0


if __name__ == "__main__":
    sys.exit(main())
