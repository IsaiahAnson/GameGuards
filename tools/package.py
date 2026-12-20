"""Builds the Thunderstore zip: manifest.json, icon.png, README.md, CHANGELOG.md, LICENSE and patchers/GameGuards.dll.
A mod manager installs that DLL under BepInEx/patchers/<Team>-GameGuards/.

Run after `dotnet build -c Release`:
    python -I tools/package.py          the upload zip (needs icon.png, a website_url and a dated CHANGELOG entry)
    python -I tools/package.py --test   a local test zip (no icon needed) for a mod manager's "import local mod"
Writes dist/<name>-<version>[-test].zip and its .sha256, and stops on anything Thunderstore would reject."""
import hashlib
import json
import re
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DLL = ROOT / "bin" / "Release" / "netstandard2.1" / "GameGuards.dll"
ICON = ROOT / "icon.png"
LICENSE = ROOT / "LICENSE"
test = "--test" in sys.argv[1:]


def stop(msg):
    sys.exit("package.py: " + msg)


manifest = json.loads((ROOT / "manifest.json").read_text(encoding="utf-8"))
name, version = manifest["name"], manifest["version_number"]
if not re.fullmatch(r"[A-Za-z0-9_]+", name):
    stop("the manifest name may only use letters, digits and _")
if not re.fullmatch(r"\d+\.\d+\.\d+", version):
    stop("version_number must look like 1.2.3")
if len(manifest["description"]) > 250:
    stop(f"the description is {len(manifest['description'])} characters; the limit is 250")
if not test and not manifest.get("website_url"):
    stop("manifest.json has no website_url; the README sends bug reports there (make the repo public first)")

changelog = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
if f"## {version} (" not in changelog:
    stop(f"CHANGELOG.md has no '## {version} (' entry")
if not test and f"## {version} (unreleased)" in changelog:
    stop("CHANGELOG.md still says (unreleased); put the release date there first")

if not LICENSE.exists():
    stop("LICENSE is missing; every package must carry it")
if not DLL.exists():
    stop("build first: dotnet build -c Release")
sources = list((ROOT / "src").glob("*.cs")) + list((ROOT / "shared").glob("*.cs")) + [ROOT / "GameGuards.csproj"]
if DLL.stat().st_mtime < max(p.stat().st_mtime for p in sources):
    stop("the DLL is older than the source; rebuild")

if not test:
    if not ICON.exists():
        stop("icon.png (256x256 PNG) is missing; use --test for a local test zip")
    head = ICON.read_bytes()[:24]
    if head[:8] != b"\x89PNG\r\n\x1a\n":
        stop("icon.png is not a PNG")
    size = (int.from_bytes(head[16:20], "big"), int.from_bytes(head[20:24], "big"))
    if size != (256, 256):
        stop(f"icon.png is {size[0]}x{size[1]}; Thunderstore needs 256x256")

out = ROOT / "dist" / f"{name}-{version}{'-test' if test else ''}.zip"
out.parent.mkdir(exist_ok=True)
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("manifest.json", json.dumps(manifest, indent=2))
    if ICON.exists():
        z.write(ICON, "icon.png")
    readme = (ROOT / "README.md").read_text(encoding="utf-8")
    if not test:
        readme = readme.replace('src="icon.png"', 'src="https://raw.githubusercontent.com/IsaiahAnson/GameGuards/main/icon.png"')
    z.writestr("README.md", readme.encode("utf-8"))
    z.write(ROOT / "CHANGELOG.md", "CHANGELOG.md")
    z.write(LICENSE, "LICENSE")
    z.write(DLL, "patchers/GameGuards.dll")

with zipfile.ZipFile(out) as z:
    print(out)
    for entry in z.infolist():
        print(f"  {entry.filename}  {entry.file_size} bytes")

digest = hashlib.sha256(out.read_bytes()).hexdigest()
out.with_name(out.name + ".sha256").write_text(f"{digest}  {out.name}\n", encoding="utf-8")
print(f"SHA-256 {digest}  (saved as {out.name}.sha256)")
