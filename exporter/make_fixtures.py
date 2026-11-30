"""Run the unmodified, hash-pinned upstream XML generator, without importing its network client."""
import base64
from datetime import datetime, timezone
import hashlib
import importlib
import json
from pathlib import Path
import plistlib
import sys
import types
import zipfile
from xml.etree import ElementTree

wheel, destination = map(Path, sys.argv[1:])
assert hashlib.sha256(wheel.read_bytes()).hexdigest() == "36cabfb78682922ce5e400723df686dfe068b4fe4d01eccff405e981aba18630"
source = destination / "upstream"
with zipfile.ZipFile(wheel) as archive:
    archive.extractall(source)
sys.path.insert(0, str(source))
# Namespace-only loading skips unrelated HTTP client initializers. All XML,
# version and enum code below comes unchanged from the pinned release wheel.
for package in ("icloudpd", "pyicloud_ipd"):
    module = types.ModuleType(package)
    module.__path__ = [str(source / package)]
    sys.modules[package] = module
xmp = importlib.import_module("icloudpd.xmp_sidecar")
destination.mkdir(parents=True, exist_ok=True)
title = "=Cornice – café & \"edge\""
caption = "Kitchen ceiling\nGap above the window — photo taken before repair. 🏠"
fields = {
    "captionEnc": {"value": base64.b64encode(title.encode()).decode()},
    "extendedDescEnc": {"value": base64.b64encode(caption.encode()).decode()},
    "assetDate": {"value": 1532951050176},
    "locationEnc": {"value": base64.b64encode(plistlib.dumps({"lat": 12.3456, "lon": 65.4321})).decode()},
}
for name, record in (("caption.xmp", {"fields": fields}), ("blank.xmp", {"fields": {"assetDate": {"value": 1532951050176}}})):
    xml = xmp.generate_xml(xmp.build_metadata(record))
    (destination / name).write_bytes(ElementTree.tostring(xml, encoding="utf-8", xml_declaration=True))
(destination / "expected.json").write_text(json.dumps({"title": title, "caption": caption, "captureMetadata": datetime.fromtimestamp(fields["assetDate"]["value"]/1000, timezone.utc).strftime("%Y-%m-%dT%H:%M:%S%z")}, ensure_ascii=False), encoding="utf-8")
print("Pinned upstream generator produced caption and blank fixtures.")
