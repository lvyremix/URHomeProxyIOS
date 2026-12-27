"""Update only the Lite app from a stable GitHub Release with an attached IPA."""
import json
import os
import plistlib
import sys
import urllib.request
import zipfile
from hashlib import sha256
from io import BytesIO
from pathlib import Path

release = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))
asset = next((a for a in release["assets"] if a["name"] == "URHomeProxy-iOS-LC-Lite.ipa"), None)
if not asset or release["draft"] or release["prerelease"]:
    print("No stable Lite IPA. Keeping existing source.")
    sys.exit(0)

url = asset["browser_download_url"]
if not url.startswith("https://github.com/" + os.environ["GITHUB_REPOSITORY"] + "/releases/download/"):
    raise ValueError("Unexpected release asset URL")
with urllib.request.urlopen(url, timeout=60) as response:
    ipa = response.read()
if len(ipa) != asset["size"] or (asset.get("digest") and asset["digest"] != "sha256:" + sha256(ipa).hexdigest()):
    raise ValueError("Release asset integrity check failed")
with zipfile.ZipFile(BytesIO(ipa)) as archive:
    info, = [p for p in archive.namelist() if p.startswith("Payload/") and p.endswith(".app/Info.plist") and p.count("/") == 2]
    meta = plistlib.loads(archive.read(info))
path = Path("apps.json")
source = json.loads(path.read_text(encoding="utf-8"))
app = source["apps"][0]
if meta["CFBundleIdentifier"] != app["bundleIdentifier"]:
    raise ValueError("Unexpected bundle ID")
version = meta["CFBundleShortVersionString"]
entry = dict(version=version, buildVersion=meta["CFBundleVersion"], date=release["published_at"],
             localizedDescription=release.get("name") or release["tag_name"], downloadURL=url,
             size=len(ipa), minOSVersion=meta["MinimumOSVersion"])
app.update(version=version, versionDate=entry["date"], versionDescription=entry["localizedDescription"],
           downloadURL=url, size=len(ipa))
app["versions"] = [entry] + [v for v in app["versions"] if v["version"] != version][:9]
path.write_text(json.dumps(source, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
