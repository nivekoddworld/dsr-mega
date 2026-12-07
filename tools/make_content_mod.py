#!/usr/bin/env python3
"""Create an empty DS1 content mod (loose game files overlaid on the DSR folder).

Usage:
    python tools/make_content_mod.py "My Mod"                          # -> examples/my-mod/
    python tools/make_content_mod.py "My Mod" --author me --description "Recolors X"
    python tools/make_content_mod.py "My Mod" --out D:/mods            # -> D:/mods/my-mod/
    python tools/make_content_mod.py "My Mod" --copy-from-game chr/c2509.chrbnd.dcx
    python tools/make_content_mod.py "My Mod" --zip                    # also write my-mod.zip

Layout produced:
    my-mod/mod.json     {"name","version","author","description"}
    my-mod/files/       mirrors the game folder (files/chr/c2509.chrbnd.dcx -> <game>/chr/c2509.chrbnd.dcx)

--copy-from-game <rel path> (repeatable) copies the vanilla file from the game folder into files/ so
you have something to edit. Game folder: --game-dir, else the saved DarkSoulsModLoader setting.
Next step: see docs/how-to-make-a-content-mod.md. Standard library only; exit 0 ok, 1 failure, 2 usage.
"""
import argparse, json, os, re, shutil, sys, zipfile

REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))


def slug(name):
    s = re.sub(r"[^a-z0-9]+", "-", name.lower()).strip("-")
    return s


def find_game_dir(explicit):
    if explicit:
        return explicit
    cfg = os.path.join(os.environ.get("APPDATA", ""), "DarkSoulsModLoader", "config.json")
    try:
        d = json.load(open(cfg, encoding="utf-8-sig"))
        for k, v in d.items():
            if "game" in k.lower() and "dir" in k.lower() and isinstance(v, str) and v:
                return v
    except Exception:
        pass
    return None


def main():
    ap = argparse.ArgumentParser(description="Create an empty DS1 content mod.")
    ap.add_argument("name")
    ap.add_argument("--out", help="parent folder (default: <repo>/examples)")
    ap.add_argument("--author", default="Unknown")
    ap.add_argument("--description", default="")
    ap.add_argument("--version", default="1.0")
    ap.add_argument("--copy-from-game", action="append", default=[], metavar="REL_PATH")
    ap.add_argument("--game-dir")
    ap.add_argument("--zip", action="store_true", help="also create <folder>.zip")
    ap.add_argument("--force", action="store_true")
    ap.add_argument("--json", action="store_true")
    a = ap.parse_args()

    sl = slug(a.name)
    if not sl:
        print("error: name must contain letters or digits", file=sys.stderr)
        return 2
    parent = os.path.abspath(a.out or os.path.join(REPO, "examples"))
    folder = os.path.join(parent, sl)
    if os.path.exists(folder) and not a.force:
        print("error: %s already exists (use --force)" % folder, file=sys.stderr)
        return 1
    os.makedirs(os.path.join(folder, "files"), exist_ok=True)
    json.dump({"name": a.name, "version": a.version, "author": a.author, "description": a.description},
              open(os.path.join(folder, "mod.json"), "w", encoding="utf-8", newline="\n"), indent=2)

    copied, problems = [], []
    if a.copy_from_game:
        game = find_game_dir(a.game_dir)
        if not game or not os.path.isdir(game):
            problems.append("game folder not found; pass --game-dir")
        else:
            for rel in a.copy_from_game:
                rel = rel.replace("\\", "/").lstrip("/")
                if ".." in rel.split("/") or os.path.isabs(rel):
                    problems.append("rejected path: " + rel)
                    continue
                src = os.path.join(game, *rel.split("/"))
                if not os.path.isfile(src):
                    problems.append("not in game folder: " + rel)
                    continue
                dst = os.path.join(folder, "files", *rel.split("/"))
                os.makedirs(os.path.dirname(dst), exist_ok=True)
                shutil.copyfile(src, dst)
                copied.append(rel)

    zpath = None
    if a.zip:
        zpath = folder + ".zip"
        with zipfile.ZipFile(zpath, "w", zipfile.ZIP_DEFLATED) as z:
            for r, _, fs in os.walk(folder):
                for f in fs:
                    full = os.path.join(r, f)
                    z.write(full, os.path.relpath(full, folder).replace("\\", "/"))

    result = {"success": not problems, "folder": folder, "mod_json": os.path.join(folder, "mod.json"),
              "files_dir": os.path.join(folder, "files"), "copied": copied, "zip": zpath, "problems": problems,
              "validate": 'DarkSoulsModLoader --headless --validate --content-mod "%s"' % folder,
              "next": "docs/how-to-make-a-content-mod.md"}
    if a.json:
        print(json.dumps(result, indent=2))
    else:
        print("Created content mod " + folder)
        for c in copied: print("  copied vanilla " + c)
        for p in problems: print("  warning: " + p)
        if zpath: print("Zip: " + zpath)
        print("Put edited files under files/ mirroring the game folder.")
        print("Validate: " + result["validate"])
        print("Next:     docs/how-to-make-a-content-mod.md")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
