"""Run the locc sample probes on Apple Silicon, including the exported players."""
import argparse
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
UNITY = os.environ.get("UNITY_EDITOR", "/Applications/Unity/Hub/Editor/6000.3.23f1/Unity.app")
GODOT = os.environ.get("GODOT_BIN", "/Applications/Godot_mono.app/Contents/MacOS/Godot")
CLI = ROOT / "src/Locc.Cli/bin/Release/net10.0/locc.dll"


def run(*command, marker=None):
    result = subprocess.run(command, cwd=ROOT, text=True, stdout=subprocess.PIPE if marker else None)
    if marker:
        print(result.stdout, end="")
    result.check_returncode()
    if marker and marker not in result.stdout:
        raise SystemExit(f"Expected {marker} in the player output.")


def build(*args):
    run("dotnet", "build", *args, "-m:1", "-nodeReuse:false", "-p:UseSharedCompilation=false", "-v:q")


def native():
    build("tests/Locc.NativeSmoke/Locc.NativeSmoke.csproj", "-t:Publish", "-c", "Release", "-r", "osx-arm64",
          "--self-contained", "true", "-p:PublishDir=../../artifacts/native-host/")
    run("artifacts/native-host/Locc.NativeSmoke", "generated", marker="LOCC NATIVE PASS")


def unity(logs):
    run(sys.executable, "tools/prepare-samples.py", "unity", "--unity-contents", Path(UNITY) / "Contents")
    for mode, namespace in [("PlayMode", "Locc.Uni.Tests"), ("EditMode", "Locc.Uni.Samples")]:
        report = logs / f"{mode}.xml"
        run("unity", "test", "samples/UnitySample", "--mode", mode, "--filter", namespace,
            "--editor-path", UNITY, "--output", report, "--timeout", "900", "--no-accelerator", "--non-interactive")
        suite = ET.parse(report).getroot()
        cases = suite.findall(".//test-case")
        if not cases or any(case.get("result") != "Passed" for case in cases):
            raise SystemExit(f"Check {report} for missing, skipped or failed Unity tests.")
        if mode == "EditMode" and not any("MacPlayerTests" in case.get("fullname") for case in cases):
            raise SystemExit("The IL2CPP build and launch test was not discovered.")
        print(f"Unity {mode} passed {len(cases)} tests.")


def verify_player_files(pack):
    # Non-encrypted standalone PCK v4. Paths in project.binary and the UID map are not directory entries.
    magic, version = struct.unpack_from("<4sI", pack)
    assert (magic, version) == (b"GDPC", 4), "Check the target Godot pack format"
    base, offset = struct.unpack_from("<QQ", pack, 24)
    count, = struct.unpack_from("<I", pack, offset)
    offset += 4
    paths = []
    for _ in range(count):
        length, = struct.unpack_from("<I", pack, offset)
        start = offset + 4
        name = pack[start:start + length].rstrip(b"\0").decode()
        position, size = struct.unpack_from("<QQ", pack, start + length)
        # Godot .NET keeps a single LF as a script identity marker even when C# source export is disabled.
        stub = name.endswith(".cs") and size == 1 and pack[base + position:base + position + size] == b"\n"
        if not stub:
            paths.append(name)
        offset = start + length + 36  # file offset, size, MD5 and flags
    assert "project.binary" in paths
    private = ("LocalizationData/", "dotnet-tools.json", ".config/dotnet-tools.json",
               "addons/locc/Editor/", "addons/locc/plugin.cfg")
    leaks = [path for path in paths if path.startswith(private) or path.endswith((".nupkg", "Locc.Tooling.dll", "locc.dll"))]
    assert not leaks, f"Unexpected developer files in PCK: {leaks}"


def verify_pack(app, catalogs):
    pack = next(app.rglob("*.pck")).read_bytes()
    verify_player_files(pack)
    for language in ("en", "ja"):
        catalog = catalogs / language / "common.json"
        if pack.count(catalog.read_bytes()) != 1:
            raise SystemExit(f"Expected one unmodified copy of {catalog} in the sample PCK.")


def godot(logs):
    run(sys.executable, "tools/prepare-samples.py", "godot")
    build("samples/GodotSample/LoccGodot.csproj")
    os.environ["GODOT_BIN"] = GODOT
    run(sys.executable, "samples/GodotSample/check-editor.py")
    editor = [GODOT, "--headless", "--path", "samples/GodotSample"]
    run(*editor, "--log-file", logs / "source.log", "--quit-after", "180", marker="LOCC GODOT PASS")
    # A new destination prevents a failed export from launching an older app.
    with tempfile.TemporaryDirectory(dir=logs) as folder:
        app = Path(folder) / "LoccGodot.app"
        run(*editor, "--log-file", logs / "export.log", "--export-release", "macOS", app)
        verify_pack(app, ROOT / "samples/GodotSample/.godot/locc/dev/catalogs")
        run(app / "Contents/MacOS/LoccGodot", "--headless", "--log-file", logs / "player.log",
            "--quit-after", "180", marker="LOCC GODOT PASS")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("host", choices=["all", "native", "unity", "godot"], nargs="?", default="all")
    host = parser.parse_args().host
    (ROOT / "artifacts").mkdir(exist_ok=True)
    logs = Path(tempfile.mkdtemp(prefix="hosts-", dir=ROOT / "artifacts"))
    print(f"Host reports in {logs}", flush=True)
    build("-c", "Release")
    for command, args in [("check", []), ("build", ["--out", "generated"])]:
        run("dotnet", CLI, command, "--profile", "dev", "--project", "samples/LocalizationData", *args)
    try:
        if host in ("all", "native"):
            native()
        if host in ("all", "unity"):
            unity(logs)
        if host in ("all", "godot"):
            godot(logs)
    finally:
        # RID-specific publishing can add host-only dependencies to the shared lock file.
        if host != "unity":
            run("dotnet", "restore", "locc.slnx", "-v:q")


if __name__ == "__main__":
    main()
