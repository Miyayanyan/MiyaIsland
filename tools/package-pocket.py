"""Build the portable ZIP from a clean Release build. Run from the repository root."""
import hashlib
import json
from pathlib import Path
import re
import zipfile
from xml.etree import ElementTree

version = ElementTree.parse("MiyaIsland.csproj").findtext(".//Version").split("-")[0]
if not re.fullmatch(r"\d+\.\d+\.\d+", version):
    raise ValueError("Invalid version")
base = Path("bin/Release/net48")
output = Path("bin") / f"MiyaIsland-{version}-Pocket.zip"
files = {name: (base / name).read_bytes() for name in ("MiyaIsland.exe", "MiyaIsland.exe.config")}
files.update({"lib/" + f.name: f.read_bytes() for f in sorted(base.glob("*.dll"))})
if b'privatePath="lib"' not in files["MiyaIsland.exe.config"]:
    raise ValueError("Missing lib probing path")
for dll in ("EmbedIO", "NAudio.Wasapi", "QRCoder", "Swan.Lite", "System.Text.Json"):
    if not files.get("lib/" + dll + ".dll"):
        raise FileNotFoundError(dll)
# A Pocket without the restart handshake must never run as an installer.
files["Notices/PocketUpdate.txt"] = b"miya-pocket-v1\n"
for f in [Path("LICENSE"), Path("Assets/Fonts/OFL.txt"), *sorted(Path("THIRD-PARTY").glob("*.txt"))]:
    files["Notices/" + f.name] = f.read_bytes()

assets = json.loads(Path("obj/project.assets.json").read_text(encoding="utf-8-sig"))
notices = set()
for lib in assets["libraries"].values():
    if lib["type"] != "package":
        continue
    for root in assets["packageFolders"]:
        doc = Path(root) / lib["path"] / "THIRD-PARTY-NOTICES.TXT"
        if doc.is_file():
            notices.add(doc.read_bytes())
            break
if not notices:
    raise FileNotFoundError("Missing .NET notices")
files["Notices/DotNet-ThirdParty.txt"] = b"\r\n".join(sorted(notices))
guide = Path("先看这里.txt").read_text(encoding="utf-8-sig")
if version not in guide.splitlines()[0]:
    raise ValueError("Update the Pocket guide version")
files["先看这里.txt"] = guide.replace("\n", "\r\n").encode("utf-8-sig")
# Include every shipped file so uninstall can preserve edited or unrelated files.
hashes = [f"{hashlib.sha256(data).hexdigest()}  {name}" for name, data in files.items()]
files["Notices/SHA256.txt"] = ("\n".join(hashes) + "\n").encode()
with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
    for name, data in files.items():
        archive.writestr("MiyaIsland/" + name, data)
with zipfile.ZipFile(output) as archive:
    for name, data in files.items():
        if archive.read("MiyaIsland/" + name) != data:
            raise ValueError(name)
print(output, output.stat().st_size, hashlib.sha256(output.read_bytes()).hexdigest())
