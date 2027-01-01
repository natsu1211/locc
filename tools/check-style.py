"""Check authored C# across the solution and both engine hosts without opening an editor."""
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
SOURCES = (
    "src", "tests", "unity/com.locc.unity", "godot/addons/locc",
    "samples/Shared",
    "samples/UnitySample/Assets/Editor", "samples/UnitySample/Assets/Scripts",
    "samples/UnitySample/Assets/Tests",
)


def files():
    yield from sorted((ROOT / "samples/GodotSample").glob("*.cs"))
    for folder in SOURCES:
        for path in sorted((ROOT / folder).rglob("*.cs")):
            if not {"bin", "obj", "Generated"}.intersection(path.relative_to(ROOT).parts):
                yield path


def main():
    subprocess.run([sys.executable, ROOT / "tools/editor-labels.py", "--check"], cwd=ROOT, check=True)
    subprocess.run([sys.executable, ROOT / "tools/editor-shared.py", "--check"], cwd=ROOT, check=True)
    paths = list(files())
    invalid = []
    missing = []
    for path in paths:
        relative = path.relative_to(ROOT)
        data = path.read_bytes()
        if not data.startswith(b"\xef\xbb\xbf") or not data.endswith(b"\n") or b"\r" in data:
            invalid.append(relative)
        if {"godot", "GodotSample"}.intersection(relative.parts):
            metadata = relative.with_suffix(".cs.uid")
        elif {"unity", "UnitySample"}.intersection(relative.parts):
            metadata = relative.with_suffix(".cs.meta")
        else:
            continue
        if not (ROOT / metadata).is_file():
            missing.append(metadata)
    if missing:
        print("Missing engine script metadata:", *missing, sep="\n", file=sys.stderr)
    if invalid:
        print("Expected UTF-8 BOM, LF and a final newline:", *invalid, sep="\n", file=sys.stderr)
    if missing or invalid:
        return 1
    check = subprocess.run(["dotnet", "format", "whitespace", ".", "--folder", "--verify-no-changes",
                            "--include", *(str(path.relative_to(ROOT)) for path in paths)], cwd=ROOT)
    if check.returncode == 0:
        print(f"Checked {len(paths)} authored and generated C# files.")
    return check.returncode


if __name__ == "__main__":
    sys.exit(main())
