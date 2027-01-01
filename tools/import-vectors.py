"""Import the locked Unicode MessageFormat data from a local ICU clone or extracted test directory."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess

ROOT = Path(__file__).resolve().parents[1]
LOCK = ROOT / "spec/vectors/unicode.lock.json"


def encode(raw):
    # Ignore transport whitespace and JSON object order. Never normalize strings or reorder arrays.
    data = json.loads(raw)
    return (json.dumps(data, ensure_ascii=True, sort_keys=True, separators=(",", ":")) + "\n").encode("ascii")


def destination(name):
    base = LOCK.parent if name.startswith("supplement/") else LOCK.parent / "icu-79.1"
    return base / name


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--checkout", type=Path, help="Local unicode-org/icu Git repository")
    source.add_argument("--files", type=Path, help="Extracted cldr/messageFormat/tests directory")
    parser.add_argument("--time-file", type=Path, help="Optional independent CLDR mirror time.json")
    args = parser.parse_args()
    lock = json.loads(LOCK.read_text(encoding="utf-8"))
    inputs = {}
    for name, expected in lock["files"].items():
        if not args.files and not args.checkout and not args.time_file:
            raw = destination(name).read_bytes()
        elif "blob" in expected:
            if not args.time_file:
                continue
            raw = args.time_file.read_bytes()
            blob = hashlib.sha1(f"blob {len(raw)}\0".encode("ascii") + raw).hexdigest()
            if blob != expected["blob"]:
                raise SystemExit("Wrong supplemental CLDR time.json blob. No files imported.")
        elif args.checkout:
            blob = f"{lock['commit']}:{lock['root']}/{name}"
            raw = subprocess.check_output(["git", "-C", args.checkout, "show", blob])
        elif args.files:
            raw = (args.files / name).read_bytes()
        else:
            raw = destination(name).read_bytes()
        data = encode(raw)
        if hashlib.sha256(data).hexdigest() != expected["sha256"]:
            raise SystemExit(f"Digest mismatch for {name}. No files imported.")
        if hashlib.sha256(raw).hexdigest() != expected["rawSha256"]:
            raise SystemExit(f"Raw byte mismatch for {name}. No files imported.")
        inputs[name] = raw
    for name, data in inputs.items():
        dest = destination(name)
        if not dest.exists() or dest.read_bytes() != data:
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.write_bytes(data)
    print(f"Verified {len(inputs)} files against {LOCK.name}.")


if __name__ == "__main__":
    main()
