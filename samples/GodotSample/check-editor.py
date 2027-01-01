"""Exercise the real editor and a renamed PackedScene in a disposable Godot project."""
import json
import os
from pathlib import Path
import re
import shutil
import socket
import subprocess
import tempfile

SAMPLE = Path(__file__).resolve().parent
ROOT = SAMPLE.parents[1]
CLI = ROOT / "src/Locc.Cli/bin/Release/net10.0/locc.dll"


def large_index(directory):
    """Every namespace has one row. The last row is the only exact match."""
    directory.mkdir()
    with (directory / "index.json").open("w") as stream:
        stream.write('{"schemaVersion":1,"messages":[')
        for i in range(60000):
            if i:
                stream.write(",")
            group = "" if i == 59999 else f"n{i:05d}."
            source = "開始" + group
            if i == 59998:
                source += "\n".join(["{$item :string}"] * 100) + "末尾"
            stream.write(json.dumps({
                "id": f"e98da103-d660-4ca5-8412-{i:012d}",
                "key": group + "menu.play",
                "text": source,
                "desc": "选择画面" + group,
                "sourceLocale": "ja",
                "args": [],
            }, ensure_ascii=False))
        stream.write("]}")


def prepare_host(host):
    data = host / ".loc/Data"
    output = host / ".loc/Generated"
    shutil.copytree(SAMPLE, host, dirs_exist_ok=True, ignore=shutil.ignore_patterns(".godot", ".loc"))
    shutil.copytree(SAMPLE.parent / "LocalizationData", data, ignore=shutil.ignore_patterns(".loc"))
    project = host / "LoccGodot.csproj"
    project.write_text(project.read_text().replace("../Shared/", "../../samples/Shared/"))
    subprocess.run(["dotnet", "build", project, "-m:1", "-nodeReuse:false"], check=True)

    return data, output


def check_sources(host):
    data, _ = prepare_host(host)
    project = host / "LoccGodot.csproj"
    failure = """  <Target Name="RejectTestBuild" BeforeTargets="CoreCompile" Condition="Exists('.loc/fail-build')">
    <Error Text="Expected temporary compile failure" />
  </Target>
"""
    project.write_text(project.read_text().replace("</Project>", failure + "</Project>"))
    live = host / ".godot/mono/temp/bin/Debug/LoccGodot.dll"
    assembly = live.read_bytes()
    # Keep source writes and their compiled scripts separate from the export gate fixtures.
    shutil.copytree(ROOT / "generated", host / ".godot/locc/dev")
    settings = host / "project.godot"
    settings.write_text(settings.read_text().replace("res://../LocalizationData", "res://.loc/Data")
                        .replace("res://../../generated", "res://.godot/locc/dev"))
    scene = (host / "Main.tscn").read_bytes()
    translations = {p: p.read_bytes() for p in (data / "translations").rglob("*.json")}
    result = subprocess.run([os.environ["GODOT_BIN"], "--headless", "--editor", "--path", host,
                             "--quit-after", "9000", "res://Main.tscn", "--", "--locc-editor", "--locc-source"],
                            capture_output=True, text=True, timeout=140)
    print(result.stdout, result.stderr)
    result.check_returncode()
    if "LOCC GODOT SOURCE PASS" not in result.stdout or "ERROR:" in result.stderr:
        raise RuntimeError("Godot source editing failed.")
    if (host / "Main.tscn").read_bytes() != scene:
        raise RuntimeError("Source editing changed a scene.")
    if translations != {p: p.read_bytes() for p in (data / "translations").rglob("*.json")}:
        raise RuntimeError("Source editing changed translations.")
    if live.read_bytes() != assembly:
        raise RuntimeError("Source editing replaced the running editor assembly.")


def check_editor(host):
    data, output = prepare_host(host)

    def locc(*args):
        subprocess.run(["dotnet", CLI, *args, "--project", data], check=True)

    locc("message", "move", "menu.play", "menu.start")
    locc("message", "add", "menu.play", "--text", "別")
    locc("translation", "edit", "menu.play", "--locale", "en", "--text", "Other", "--by", "Sample")
    locc("message", "add", "menu.nested", "--text", "「{$child}」", "--args", '{"child":{"type":"message"}}')
    locc("translation", "edit", "menu.nested", "--locale", "en", "--text", "「{$child}」", "--by", "Sample")
    locc("build", "--profile", "dev", "--out", output)
    shutil.copytree(output / "catalogs", host / "catalogs", dirs_exist_ok=True)
    large_index(host / ".loc/Large")
    settings = host / "project.godot"
    settings.write_text(settings.read_text().replace("res://../LocalizationData", "res://.loc/Data"))

    def run(expected, *args):
        result = subprocess.run([os.environ["GODOT_BIN"], "--headless", "--path", host, "--quit-after",
                                 "1200", *args], capture_output=True, text=True, timeout=80)
        if re.search(r"(?:#|[?&]token=)[0-9a-f]{64}", result.stdout + result.stderr, re.I):
            raise RuntimeError("The editor disclosed a Studio session.")
        print(result.stdout, result.stderr)
        result.check_returncode()
        if expected not in result.stdout or "ERROR:" in result.stderr:
            raise RuntimeError(f"Failed to verify {expected}")

    original = (host / "Main.tscn").read_bytes()
    run("LOCC GODOT RENAME PASS", "--", "--locc-rename")
    run("LOCC GODOT EDITOR PASS", "--editor", "res://Main.tscn", "--", "--locc-editor")
    if (host / "Main.tscn").read_bytes() != original:
        raise RuntimeError("Editor rewrote the scene.")

    catalog = host / "catalogs/en/common.json"
    before = catalog.read_bytes()
    invalid = host / ".loc/Invalid.pck"

    def blocked(reason, asset=None):
        result = subprocess.run([os.environ["GODOT_BIN"], "--headless", "--path", host,
                                 "--export-pack", "macOS", invalid],
                                capture_output=True, text=True, timeout=120)
        if result.returncode != 1 or reason not in result.stderr + result.stdout:
            print(result.stdout, result.stderr)
            raise RuntimeError(f"Expected a failed export with {reason}, got {result.returncode}")
        if asset and asset not in result.stderr:
            raise RuntimeError(f"Export error omitted {asset}")
        if reason == "E-ACCESSORS" and "W-KEY-HINT" not in result.stdout:
            raise RuntimeError("Stale scene hint was not reported by locc.")
        if catalog.read_bytes() != before:
            raise RuntimeError("Failed export replaced the development catalog.")
        if invalid.exists() and before in invalid.read_bytes():
            raise RuntimeError("Failed export included the development catalog.")
        print(f"LOCC GODOT BLOCKED {reason}")

    root_scene = host / "ReusableBinder.tscn"
    root_scene.write_text("""[gd_scene load_steps=2 format=3]

[ext_resource type="Script" path="res://addons/locc/Runtime/LocalizedLabel.cs" id="1_loc"]

[node name="Binder" type="Node"]
script = ExtResource("1_loc")
MessageUuid = "0b149d62-9bd6-47ac-aef1-d00200678041"
KeyHint = "menu.play"
""")
    blocked("E-REF-MISSING", "res://ReusableBinder.tscn")
    root_scene.unlink()
    blocked("E-ACCESSORS")
    (host / "Main.tscn").write_bytes(original.replace(b"0B149D61", b"0B149D62"))
    blocked("E-REF-MISSING", "res://Main.tscn")
    (host / "Main.tscn").write_bytes(original)
    sample_settings = settings.read_text()
    settings.write_text(settings.read_text().replace('export_profile="dev"', ''))
    blocked("E-TIER-STATE")
    cli = host / ".loc/配布 CLI"
    shutil.copytree(CLI.parent, cli)
    dev = host / ".godot/locc/dev"
    shutil.rmtree(dev)
    shutil.copytree(ROOT / "generated", dev)
    saved_index = (dev / "index.json").read_bytes()
    saved_script = (host / "Generated/L.g.cs").read_bytes()
    settings.write_text(sample_settings.replace("[locc]", '[locc]\naccessors="res://.godot/locc/dev/L.g.cs"'))
    blocked("E-ACCESSORS")
    if saved_script != (dev / "L.g.cs").read_bytes():
        raise RuntimeError("Export overwrote a stale accessor inside the default export directory.")
    settings.write_text(sample_settings.replace("res://../../src/Locc.Cli/bin/Release/net10.0/locc.dll",
                                               "res://.loc/配布 CLI/locc").replace("res://../../generated",
                                                                                "res://.godot/locc/dev"))
    blocked("E-ACCESSORS")
    if saved_index != (dev / "index.json").read_bytes() or saved_script != (host / "Generated/L.g.cs").read_bytes():
        raise RuntimeError("Failed dev export replaced the inspector index or the script.")

    settings.write_text(sample_settings.replace('generated="res://../../generated"', ""))
    shutil.rmtree(host / ".godot/locc")
    shutil.rmtree(host / "catalogs")
    (host / "Generated/L.g.cs").unlink()
    run("LOCC GODOT SETUP PASS", "--editor", "res://Main.tscn", "--", "--locc-editor", "--locc-setup")
    with socket.socket() as client:
        if client.connect_ex(("127.0.0.1", int((host / ".loc/studio.port").read_text()))) == 0:
            raise RuntimeError("Studio remained reachable after editor shutdown.")
    print("LOCC GODOT STUDIO EXIT PASS")


if __name__ == "__main__":
    artifacts = ROOT / "artifacts"
    artifacts.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="Godot source ", dir=artifacts) as folder:
        check_sources(Path(folder))
    with tempfile.TemporaryDirectory(prefix="Godot tests ", dir=artifacts) as folder:
        check_editor(Path(folder))
