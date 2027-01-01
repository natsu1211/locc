"""Stage local dev products for one or both sample hosts. Never downloads dependencies."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import tarfile

ROOT = Path(__file__).resolve().parents[1]
SAMPLES = ROOT / "samples"


def copy(source, target):
    target.parent.mkdir(parents=True, exist_ok=True)
    if not target.exists() or target.read_bytes() != source.read_bytes():
        shutil.copyfile(source, target)


def tmp_essentials(contents, project):
    # Use the resources supplied by this editor, including their font and sprite notices.
    resource = contents / "Resources/PackageManager/BuiltInPackages/com.unity.ugui/Package Resources"
    with tarfile.open(resource / "TMP Essential Resources.unitypackage", "r:gz") as package:
        assets = {member.name.strip("/"): member for member in package if member.isfile()}
        for entry, member in assets.items():
            if not entry.endswith("/pathname"):
                continue
            path = Path(package.extractfile(member).read().decode("utf-8"))
            if path.parts[:2] != ("Assets", "TextMesh Pro") or ".." in path.parts:
                raise ValueError(f"Unexpected Unity package entry {path}")
            base = entry.rsplit("/", 1)[0]
            for asset, suffix in [("asset", ""), ("asset.meta", ".meta")]:
                item = assets.get(f"{base}/{asset}")
                if item is None:
                    continue
                target = project / (str(path) + suffix)
                if not target.exists():
                    target.parent.mkdir(parents=True, exist_ok=True)
                    target.write_bytes(package.extractfile(item).read())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("host", choices=["unity", "godot", "both"])
    parser.add_argument("--unity-contents", type=Path, default=os.environ.get(
        "UNITY_CONTENTS", "/Applications/Unity/Hub/Editor/6000.3.23f1/Unity.app/Contents"))
    args = parser.parse_args()
    manifest = json.loads((ROOT / "generated/build-manifest.json").read_bytes())
    if manifest.get("generator") != "locc/2":
        raise ValueError("Regenerate sample artifacts with the current CLI.")
    for name in ("L.g.cs", "catalogs/en/common.json", "catalogs/ja/common.json"):
        if sha256((ROOT / "generated" / name).read_bytes()).hexdigest() != manifest["outputs"][name]:
            raise ValueError(f"Artifact differs from the build manifest: {name}")
    for lang in ["en", "ja"]:
        catalog = ROOT / "generated/catalogs" / lang / "common.json"
        if args.host != "godot":
            copy(catalog, SAMPLES / "UnitySample/Assets/LoccGenerated/Resources/Locc" / f"{lang}.bytes")
        if args.host != "unity":
            copy(catalog, SAMPLES / "GodotSample/catalogs" / lang / "common.json")
    if args.host != "unity":
        copy(ROOT / "generated/L.g.cs", SAMPLES / "GodotSample/Generated/L.g.cs")
        addon = ROOT / "godot/addons/locc"
        for file in addon.rglob("*"):
            if file.is_file() and file.name != ".DS_Store":
                copy(file, SAMPLES / "GodotSample/addons/locc" / file.relative_to(addon))
    if args.host != "godot":
        project = SAMPLES / "UnitySample"
        copy(ROOT / "src/Locc.Runtime/bin/Release/netstandard2.1/Locc.Runtime.dll",
             project / "Assets/LoccGenerated/Plugins/Locc.Runtime.dll")
        copy(SAMPLES / "Shared/CatalogProbe.cs", project / "Assets/Scripts/Generated/CatalogProbe.cs")
        copy(ROOT / "generated/L.g.cs", project / "Assets/Scripts/Generated/L.g.cs")
        tmp_essentials(args.unity_contents, project)
    print(f"Staged {args.host} sample inputs.")


if __name__ == "__main__":
    main()
