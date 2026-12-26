#!/usr/bin/env python3
"""Build Music Center packages: python package.py [rid ...]   (default: osx-arm64 osx-x64 linux-x64 linux-arm64)
Works from Windows, macOS or Linux; needs the .NET 10 SDK. Results go to ../dist."""
import os, shutil, stat, subprocess, sys, tarfile, zipfile, io, pathlib
from concurrent.futures import ThreadPoolExecutor
HERE = pathlib.Path(__file__).resolve().parent; ROOT = HERE.parent; DIST = ROOT / "dist"
def resolve_ver():
    v = os.environ.get("APP_VERSION", "").strip().lstrip("vV")
    if v: return v
    try:
        t = subprocess.check_output(["git", "describe", "--tags", "--abbrev=0"], cwd=ROOT, text=True, stderr=subprocess.DEVNULL).strip().lstrip("vV")
        if t: return t
    except Exception: pass
    return "1.0.0"
VER = resolve_ver()
DOTNET_VER = VER if len(VER.split(".")) >= 3 else (VER + ".0" if "." in VER else VER + ".0.0")
EXTS = "mp3 m4a mp4 aac flac wav aif aiff aifc wma dsf dff m3u m3u8".split()
PLIST = f"""<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleName</key><string>Music Center</string><key>CFBundleDisplayName</key><string>Music Center</string>
<key>CFBundleIdentifier</key><string>io.github.musiccenter-native</string><key>CFBundleExecutable</key><string>MusicCenter</string>
<key>CFBundleIconFile</key><string>icon</string><key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>{VER}</string><key>CFBundleVersion</key><string>{VER}</string>
<key>LSMinimumSystemVersion</key><string>MINOS</string><key>LSApplicationCategoryType</key><string>public.app-category.music</string>
<key>NSHighResolutionCapable</key><true/><key>NSPrincipalClass</key><string>NSApplication</string>
<key>NSRemovableVolumesUsageDescription</key><string>Music Center reads and copies music on your Walkman.</string>
<key>CFBundleLocalizations</key><array><string>zh-Hant</string><string>en</string><string>ja</string></array>
<key>CFBundleDocumentTypes</key><array><dict><key>CFBundleTypeName</key><string>Audio</string><key>CFBundleTypeRole</key><string>Viewer</string>
<key>LSHandlerRank</key><string>Alternate</string><key>CFBundleTypeExtensions</key><array>{''.join(f'<string>{e}</string>' for e in EXTS)}</array></dict>
<dict><key>CFBundleTypeName</key><string>Folder</string><key>CFBundleTypeRole</key><string>Viewer</string><key>LSHandlerRank</key><string>None</string><key>LSItemContentTypes</key><array><string>public.folder</string></array></dict></array>
</dict></plist>
"""
DESKTOP = """[Desktop Entry]
Type=Application
Name=Music Center
Comment=Music library, player and Walkman transfer
Exec=musiccenter %F
Icon=musiccenter
Categories=AudioVideo;Audio;Player;
MimeType=audio/mpeg;audio/mp4;audio/flac;audio/x-wav;audio/x-aiff;audio/x-ms-wma;inode/directory;
"""
INSTALL = """#!/bin/sh
# Installs for the current user only. Remove with: ./install.sh --remove
set -e
D="${XDG_DATA_HOME:-$HOME/.local/share}"; B="$HOME/.local/bin"; A="$D/musiccenter-app"
if [ "$1" = "--remove" ]; then rm -rf "$A" "$B/musiccenter" "$D/applications/musiccenter.desktop" "$D/icons/hicolor/256x256/apps/musiccenter.png"; echo Removed.; exit 0; fi
S="$(cd "$(dirname "$0")" && pwd)"; mkdir -p "$B" "$D/applications" "$D/icons/hicolor/256x256/apps"
rm -rf "$A"; cp -R "$S/app" "$A"; ln -sf "$A/MusicCenter" "$B/musiccenter"
cp "$S/musiccenter.png" "$D/icons/hicolor/256x256/apps/"; sed "s|Exec=musiccenter|Exec=\\"$A/MusicCenter\\"|" "$S/musiccenter.desktop" > "$D/applications/musiccenter.desktop"
echo "Installed. Run: $B/musiccenter"
"""
def publish(rid):
    out = ROOT / "build" / rid
    shutil.rmtree(out, ignore_errors=True)
    art = ROOT / "build" / ("obj-" + rid)   # separate intermediates, so platforms can build at the same time
    r = subprocess.run(["dotnet", "publish", str(ROOT / "src/MusicCenter.App"), "-c", "Release", "-r", rid, "--self-contained", "-o", str(out), "--artifacts-path", str(art),
        f"-p:Version={DOTNET_VER}", "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:PublishTrimmed=true", "-p:TrimMode=partial", "-p:PublishReadyToRun=true", "-p:DebugType=none", "-p:SatelliteResourceLanguages=en", "-v", "q", "--nologo"], capture_output=True, text=True, encoding="utf8", errors="replace")
    if r.returncode: raise SystemExit(f"{rid}: publish failed\n{r.stdout[-3000:]}{r.stderr[-1000:]}")
    for p in list(out.rglob("*.pdb")) + list(out.rglob("*.dbg")): p.unlink()
    return out
def files(d): return sorted(p for p in d.rglob("*") if p.is_file())
def executable(p):
    with open(p, "rb") as f: return f.read(4) in (b"\x7fELF", b"\xcf\xfa\xed\xfe", b"\xca\xfe\xba\xbe") or p.suffix == ".sh"
def mac(rid, src):
    dst = DIST / f"MusicCenter-{VER}-{rid}.zip"
    with zipfile.ZipFile(dst, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        def put(name, data, x=False):
            i = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0)); i.create_system = 3; i.compress_type = zipfile.ZIP_DEFLATED
            i.external_attr = (stat.S_IFREG | (0o755 if x else 0o644)) << 16; z.writestr(i, data)
        c = "Music Center.app/Contents/"
        put(c + "Info.plist", PLIST.replace("MINOS", "14.0")); put(c + "PkgInfo", "APPL????"); put(c + "Resources/icon.icns", (HERE / "icon.icns").read_bytes())
        for p in files(src): put(c + "MacOS/" + p.relative_to(src).as_posix(), p.read_bytes(), executable(p))
        put("README.txt", (HERE / "README-mac.txt").read_text("utf8"))
    return dst
def linux(rid, src):
    dst = DIST / f"MusicCenter-{VER}-{rid}.tar.gz"
    with tarfile.open(dst, "w:gz", compresslevel=9) as t:
        def put(name, data, x=False):
            if isinstance(data, str): data = data.replace("\r\n", "\n").encode()
            i = tarfile.TarInfo("MusicCenter/" + name); i.size = len(data); i.mode = 0o755 if x else 0o644; i.mtime = 1767225600; t.addfile(i, io.BytesIO(data))
        for p in files(src): put("app/" + p.relative_to(src).as_posix(), p.read_bytes(), executable(p))
        put("musiccenter.desktop", DESKTOP); put("install.sh", INSTALL, True); put("musiccenter.png", (ROOT / "src/MusicCenter.App/Assets/icon.png").read_bytes())
        put("README.txt", (HERE / "README-linux.txt").read_text("utf8"))
    return dst
def one(rid):
    src = publish(rid); size = sum(p.stat().st_size for p in files(src)) / 1e6
    r = mac(rid, src) if rid.startswith("osx") else linux(rid, src) if rid.startswith("linux") else src
    return f"{rid}: {size:.0f} MB -> {r}" + (f" ({r.stat().st_size / 1e6:.0f} MB)" if r != src else "")
if __name__ == "__main__":
    DIST.mkdir(exist_ok=True); rids = sys.argv[1:] or ["osx-arm64", "osx-x64", "linux-x64", "linux-arm64"]
    with ThreadPoolExecutor(2) as ex:
        for line in ex.map(one, rids): print(line, flush=True)
