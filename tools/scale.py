"""Create a deterministic two-language release fixture. Timing is an explicit opt-in."""
import argparse
import hashlib
import json
from pathlib import Path
import platform
import re
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]
NAMESPACE = uuid.UUID("8b2d1ce0-986d-4ad3-8061-7dd5de04eb33")


def fingerprint(*fields):
    result = hashlib.sha256()
    for field in fields:
        raw = str(field).encode("utf-8")
        result.update(len(raw).to_bytes(4, "big"))
        result.update(raw)
    return result.hexdigest()[:16]


def write(path, obj):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes((json.dumps(obj, ensure_ascii=False, indent=2) + "\n").encode("utf-8"))


def templates(i):
    case = i % 20
    number = {"n": {"type": "int", "usage": "required"}}
    if case < 12:
        return f"遠征 {i}", f"Expedition {i}", {}
    if case < 14:
        return "残り{$n}個", "{$n} left", number
    if case < 16:
        return "{$name}さん", "Hello, {$name}", {"name": {"type": "string", "usage": "required"}}
    if case < 18:
        prefix = "{#game:icon name=confirm/} "
        return prefix + "購入", prefix + "Buy", {}
    if case == 18:
        source = "{$n}個"
        target = ".input {$n :integer} .match $n one {{{$n} item}} * {{{$n} items}}"
        return source, target, number
    args = {"side": {"type": "enum", "usage": "selector", "values": ["red", "blue"]},
            "n": {"type": "int", "usage": "selector"}}
    head = ".input {$side :string} .input {$n :integer} .match $side $n "
    return (head + "red 1 {{赤一}} red * {{赤}} * * {{他}}",
            head + "red 1 {{Red one}} red * {{Red}} * * {{Other}}", args)


def record(i, ns):
    key = f"entry_{i:05}"
    uid = str(uuid.uuid5(NAMESPACE, f"scale:{i}"))
    ja, en, args = templates(i)
    original = {"id": uid, "text": ja}
    if args:
        original["args"] = args
    fields = ["locc.ctx.v1", "", "", "", len(args)]
    for name, value in sorted(args.items()):
        symbols = sorted(value.get("values", []))
        fields.extend([name, value["type"], value["usage"], "", len(symbols), *symbols, 0])
    rev = fingerprint("locc.rev.v1", ja, "ja", 0)
    origin = "human:synthetic-fixture"
    seal = fingerprint("locc.seal.v1", uid, "en", rev, ja, en, "approved", origin, origin)
    slot = {"source": ja, "rev": rev, "text": en, "state": "approved", "origin": origin, "by": origin,
            "ctx": fingerprint(*fields, 0), "seal": seal}
    return key, original, uid, {"key": ns + "." + key, "current": slot}


def create(root, count):
    write(root / "loc.json", {
        "schemaVersion": 1, "locales": ["ja", "en"], "requiredLocales": ["ja", "en"], "sourceLocale": "ja",
        "messageFormat": {"syntax": "mf2", "profile": "game-v1", "cldr": "49"},
        "markup": {"game:icon": {"kind": "standalone", "sync": "required", "values": ["confirm"]}}
    })
    for first in range(0, count, 1000):
        ns = f"region{first // 1000:03}"
        messages, entries = {}, {}
        for i in range(first, min(count, first + 1000)):
            key, source, uid, translation = record(i, ns)
            messages[key] = source
            entries[uid] = translation
        write(root / f"messages/{ns}.json", {"schemaVersion": 1, "namespace": ns, "messages": messages})
        write(root / f"translations/en/{ns}.json",
              {"schemaVersion": 1, "namespace": ns, "locale": "en", "entries": entries})


def run(args, mode, output):
    project = ROOT / "tests/Locc.Benchmarks/bin" / args.configuration / "net10.0/Locc.Benchmarks.dll"
    command = ["dotnet", str(project), mode, str(args.work / "source"), str(output),
               str(args.count), str(args.iterations)]
    use_time = sys.platform == "darwin" and mode in ("compile", "runtime")
    if use_time:
        command = ["/usr/bin/time", "-l", *command]
    process = subprocess.run(command, text=True, capture_output=True)
    if process.returncode:
        raise SystemExit(f"{mode} failed: {process.stderr[:1200]} {process.stdout[:300]}")
    data = json.loads(process.stdout)
    if use_time:
        peak = re.search(r"(\d+)\s+maximum resident set size", process.stderr)
        if not peak:
            raise SystemExit("No maximum RSS recorded.")
        data["peakRssBytes"] = int(peak[1])
    return data


def hashes(folder):
    return {f.relative_to(folder).as_posix(): hashlib.sha256(f.read_bytes()).hexdigest()
            for f in folder.rglob("*") if f.is_file()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--work", type=Path, required=True, help="New or empty directory")
    parser.add_argument("--count", type=int, default=60000)
    parser.add_argument("--configuration", choices=["Debug", "Release"], default="Release")
    parser.add_argument("--runs", type=int, default=3)
    parser.add_argument("--iterations", type=int, default=200000)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--verify-only", action="store_true")
    mode.add_argument("--measure", action="store_true")
    args = parser.parse_args()
    if not 20 <= args.count <= 100000 or args.runs < 1 or args.iterations < 1:
        parser.error("Expected 20–100000 messages and positive run/iteration counts.")
    if args.work.exists() and (not args.work.is_dir() or any(args.work.iterdir())):
        parser.error("Use an empty workspace.")
    if args.measure and args.configuration != "Release":
        parser.error("Measure a Release build.")
    create(args.work / "source", args.count)
    generated = args.work / "generated"
    run(args, "build", generated)
    run(args, "build", args.work / "replay")
    if hashes(generated) != hashes(args.work / "replay"):
        raise SystemExit("Independent build output differs.")
    report = run(args, "verify", generated)
    report.update(count=args.count, reproducible=True)
    if args.measure:
        measurements = []
        for index in range(args.runs):
            measurements.append({
                "build": run(args, "compile", args.work / f"measured-{index}"),
                "runtime": run(args, "runtime", generated)
            })
        report.update(measurements=measurements, platform=platform.platform(), sdk=subprocess.check_output(
            ["dotnet", "--version"], text=True).strip(), iterations=args.iterations,
            sourceBytes=sum(p.stat().st_size for p in (args.work / "source/messages").glob("*.json")),
            translationBytes=sum(p.stat().st_size for p in (args.work / "source/translations/en").glob("*.json")),
            artifactBytes={name: (generated / name).stat().st_size for name in sorted(hashes(generated))})
    write(args.work / "result.json", report)
    print(json.dumps(report, ensure_ascii=False))


if __name__ == "__main__":
    main()
