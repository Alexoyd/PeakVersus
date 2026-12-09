"""Publishes a PEAK Versus update for the launcher: only the files that changed are uploaded.

The launcher reads one manifest.json (the feed). For every file of the mod it gives the path in the game folder,
the SHA-256 and the URL of the version that last changed it, so a player downloads only what differs from what
they have. The manifest also carries the launcher itself (when its version goes up), the optional modules
(tools/update_packages.json, downloaded from their own pages) and the changelog shown in the launcher.

  python tools/publish_update.py                  build, then publish to GitHub (release vX.Y.Z + release "feed")
  python tools/publish_update.py --dry-run        build and write artifacts/feed/manifest.json, upload nothing
  python tools/publish_update.py --out DIR --base-url URL
                                                  for another server (a VPS): writes manifest.json and the
                                                  changed files into DIR, with URLs under URL; copy DIR there
                                                  and put URL/manifest.json in %LOCALAPPDATA%\\PeakVersus\\feed.txt
  --no-build                                      use the current artifacts

GitHub uploads use the Alexoyd account of the gh CLI (`gh auth token --user Alexoyd`).
"""
import argparse
import datetime
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
REPO = "Alexoyd/PeakVersus"
FEED_TAG = "feed"
GITHUB_FEED = f"https://github.com/{REPO}/releases/download/{FEED_TAG}/manifest.json"
MOD_DLL = ROOT / "artifacts/bin/PvPEAK/release/com.github.Alexoyd.PeakVersus.dll"
LAUNCHER = ROOT / "artifacts/bin/PeakVersusInstaller/release/PeakVersus-Launcher.exe"
FILES = [(MOD_DLL, "BepInEx/plugins/PeakVersus/com.github.Alexoyd.PeakVersus.dll")]
BEPINEX = {"name": "BepInExPack PEAK 5.4.75301", "url": "https://thunderstore.io/package/download/BepInEx/BepInExPack_PEAK/5.4.75301/", "map": []}


def csproj_version(path):
    return re.search(r"<Version>([^<]+)</Version>", path.read_text(encoding="utf-8")).group(1).strip()


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def changelog(limit=8):
    """Versioned sections of CHANGELOG.md: [{version, intro, notes}], newest first."""
    text = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    sections = re.split(r"\n(?=PEAK Versus [^\n]+\n=+)", "\n" + text)
    out, unreleased = [], False
    for sec in sections:
        m = re.match(r"\s*PEAK Versus ([^\n]+)\n=+\n(.*)", sec, re.S)
        if not m:
            continue
        version = m.group(1).strip()
        if not re.match(r"\d+\.\d+", version):
            unreleased = True
            continue
        intro, notes = [], []
        for line in m.group(2).splitlines():
            line = line.strip()
            if line.startswith("- "):
                notes.append(line[2:].strip())
            elif line:
                intro.append(line)
        out.append({"version": version, "intro": " ".join(intro), "notes": notes})
    return out[:limit], unreleased


def fetch_previous(url):
    try:
        with urllib.request.urlopen(url + "?t=" + str(datetime.datetime.now().timestamp()), timeout=20) as r:
            return json.loads(r.read().decode("utf-8"))
    except Exception as e:
        print(f"no previous manifest ({e}): every file counts as new")
        return None


def gh(*args, check=True):
    env = dict(os.environ)
    env["GH_TOKEN"] = subprocess.run(["gh", "auth", "token", "--user", "Alexoyd"], capture_output=True, text=True, check=True).stdout.strip()
    return subprocess.run(["gh", *args, "--repo", REPO], capture_output=True, text=True, env=env, check=check)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--no-build", action="store_true")
    ap.add_argument("--out")
    ap.add_argument("--base-url")
    ap.add_argument("--allow-unreleased", action="store_true", help="publish although CHANGELOG has a '(prochaine version)' section")
    args = ap.parse_args()
    custom = args.out is not None
    if custom and not args.base_url:
        sys.exit("--out needs --base-url")

    mod_version = csproj_version(ROOT / "src/PvPEAK/PvPEAK.csproj")
    launcher_version = csproj_version(ROOT / "src/PeakVersusInstaller/PeakVersusInstaller.csproj")
    notes, unreleased = changelog()
    if unreleased and not args.allow_unreleased and not args.dry_run and not custom:
        sys.exit("CHANGELOG.md still has a '(prochaine version)' section: rename it to the version first.")
    if not args.no_build:
        subprocess.run(["dotnet", "build", str(ROOT / "PvPEAK.sln"), "-c", "Release"], check=True, stdout=subprocess.DEVNULL)

    base = args.base_url.rstrip("/") if custom else f"https://github.com/{REPO}/releases/download/v{mod_version}"
    feed_url = base + "/manifest.json" if custom else GITHUB_FEED
    previous = fetch_previous(feed_url) or {}
    prev_files = {f["path"]: f for f in previous.get("files", [])}

    uploads, files = [], []
    for local, path in FILES:
        digest, size = sha256(local), local.stat().st_size
        old = prev_files.get(path)
        if old and old.get("sha256") == digest:
            files.append(old)
            continue
        name = local.name
        files.append({"path": path, "url": f"{base}/{name}", "sha256": digest, "size": size, "version": mod_version})
        uploads.append(local)

    prev_launcher = previous.get("launcher")
    launcher_digest = sha256(LAUNCHER)
    if prev_launcher and prev_launcher.get("version") == launcher_version:
        launcher = prev_launcher  # same launcher version: players keep theirs (its embedded mod is only an offline fallback)
    else:
        launcher = {"path": "", "url": f"{base}/{LAUNCHER.name}", "sha256": launcher_digest, "size": LAUNCHER.stat().st_size, "version": launcher_version}
    uploads.append(LAUNCHER)  # every release carries the launcher, for a first download

    manifest = {
        "version": mod_version,
        "published": datetime.date.today().strftime("%d/%m/%Y"),
        "launcher": launcher,
        "bepinex": BEPINEX,
        "files": files,
        "packages": json.loads((ROOT / "tools/update_packages.json").read_text(encoding="utf-8")),
        "changelog": notes,
    }
    out_dir = Path(args.out) if custom else ROOT / "artifacts/feed"
    out_dir.mkdir(parents=True, exist_ok=True)
    manifest_path = out_dir / "manifest.json"
    manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=1), encoding="utf-8")
    changed = [u.name for u in uploads if u != LAUNCHER]
    print(f"mod {mod_version}, launcher {launcher_version}; changed: {', '.join(changed) or 'nothing'}")
    print(f"manifest: {manifest_path}")

    if custom:
        for u in uploads:
            shutil.copy2(u, out_dir / u.name)
        print(f"copy {out_dir} to the server; feed URL: {feed_url}")
        return
    if args.dry_run:
        return

    # GitHub: the version's release holds the changed files, the "feed" release holds the manifest.
    tag = f"v{mod_version}"
    body = next((n for n in notes if n["version"] == mod_version), None)
    text = "\n".join(["Pré-version de test.", "", *([body["intro"], ""] if body and body["intro"] else []),
                      *(f"- {n}" for n in (body["notes"] if body else []))])
    text += "\n\nInstallation : télécharge PeakVersus-Launcher.exe et lance-le. Il se met ensuite à jour tout seul."
    notes_file = out_dir / "release_notes.md"
    notes_file.write_text(text, encoding="utf-8")
    if gh("release", "view", tag, check=False).returncode != 0:
        gh("release", "create", tag, *map(str, uploads), "--prerelease", "--title", f"PEAK Versus {mod_version} (pré-version de test)",
           "--notes-file", str(notes_file), "--target", "main")
    else:
        gh("release", "upload", tag, *map(str, uploads), "--clobber")
    if gh("release", "view", FEED_TAG, check=False).returncode != 0:
        gh("release", "create", FEED_TAG, "--prerelease", "--title", "Flux de mise à jour du lanceur",
           "--notes", "Utilisé par le lanceur PEAK Versus pour savoir quoi mettre à jour. Rien à télécharger ici à la main.", "--target", "main")
    gh("release", "upload", FEED_TAG, str(manifest_path), "--clobber")
    desktop = ROOT.parent / LAUNCHER.name
    shutil.copy2(LAUNCHER, desktop)
    print(f"published {tag}; launcher copied to {desktop}")


if __name__ == "__main__":
    main()
