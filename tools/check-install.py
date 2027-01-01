"""Install a packed locc feed in temporary games, clone and update them, and optionally build real players."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import plistlib
import re
import runpy
import shutil
import signal
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET

TOOLS = Path(__file__).resolve().parent
ROOT = TOOLS.parent
SAMPLES = ROOT / "samples"
UNITY = Path(os.environ.get("UNITY_EDITOR", "/Applications/Unity/Hub/Editor/6000.3.23f1/Unity.app"))
GODOT = Path(os.environ.get("GODOT_BIN", "/Applications/Godot_mono.app/Contents/MacOS/Godot"))
FOLDER = {"unity": "Packages/com.locc.unity/", "godot": "addons/locc/"}
SCRIPT = {"unity": "Assets/LoccGenerated/L.g.cs", "godot": "Generated/L.g.cs"}
IGNORED = {"unity": "Library/\n/Assets/LoccGenerated*\n", "godot": ".godot/\n/Generated/\n/catalogs/\n"}


class Game:
    """A game with its own feed settings, .NET home and package cache."""

    def __init__(self, root, name, engine, feed):
        self.root, self.engine, self.feed = root, engine, feed
        self.path = root / name
        self.path.mkdir(parents=True)
        self.env = dict(os.environ, DOTNET_CLI_HOME=str(root / "home"), NUGET_PACKAGES=str(root / "cache"),
                        DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_GENERATE_ASPNET_CERTIFICATE="false",
                        DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1")
        sources = [feed]
        if engine == "godot":
            sources.append(self.dependencies())
        config = ET.fromstring("<configuration><packageSources><clear/></packageSources></configuration>")
        for i, source in enumerate(sources):
            ET.SubElement(config.find("packageSources"), "add", key=f"source{i}", value=str(source))
        ET.ElementTree(config).write(self.path / "NuGet.Config")
        (self.path / ".gitignore").write_text(IGNORED[engine] + "obj/\nbin/\n.loc/\n")

    def dependencies(self):
        folder = self.root / "game dependencies"
        if not folder.exists():
            folder.mkdir()
            for pattern in ("godot*/4.7.2/*.nupkg", "microsoft.*.app.ref/8.*/*.nupkg", "microsoft.*.app.runtime.osx-*/8.*/*.nupkg"):
                for package in (Path.home() / ".nuget/packages").glob(pattern):
                    shutil.copyfile(package, folder / package.name)
        return folder

    def dotnet(self, *args):
        result = subprocess.run(["dotnet", *args], cwd=self.path, env=self.env, stdin=subprocess.DEVNULL,
                                capture_output=True, encoding="utf-8", errors="replace", timeout=240)
        assert result.returncode == 0, (args, result.stdout, result.stderr)

    def locc(self, *args, expected=0, command=("dotnet", "locc")):
        result = subprocess.run([*command, *args], cwd=self.path, env=self.env, stdin=subprocess.DEVNULL,
                                capture_output=True, encoding="utf-8", errors="replace", timeout=240)
        assert result.returncode == expected, (args, result.returncode, result.stdout, result.stderr)
        report = json.loads(result.stdout)
        assert report["success"] == (expected == 0), report
        return report

    def setup(self, *args):
        return self.locc("setup", *args)["operation"]

    def install(self, version, *args):
        """Install the tool, preview, set up and replay."""
        self.dotnet("tool", "install", "Locc.Cli", "--version", version)
        before = self.snapshot()
        preview = self.setup(*args, "--dry-run")
        assert self.snapshot() == before, "The preview changed the game"
        assert preview["engine"] == self.engine and preview["version"] == version, preview
        written = self.setup(*args)
        assert (written["files"], written["removed"]) == (preview["files"], preview["removed"])
        self.unchanged()

    def unchanged(self):
        operation = self.setup()
        assert not operation["files"] and not operation["removed"], operation

    def snapshot(self):
        return {p.relative_to(self.path).as_posix(): p.read_bytes() for p in self.path.rglob("*") if p.is_file()
                and not {"Library", ".godot", "obj", "bin"}.intersection(p.relative_to(self.path).parts)}

    def adapter_version(self):
        name = "package.json" if self.engine == "unity" else "plugin.cfg"
        text = (self.path / FOLDER[self.engine] / name).read_text(encoding="utf-8")
        return re.search(r'"?version"?\s*[:=]\s*"([^"]+)"', text)[1]

    def clone(self, name):
        """Check out only what the game commits, with the line endings of a default Windows checkout."""
        other = Game.__new__(Game)
        other.__dict__.update(self.__dict__, path=self.root / name)
        other.env = dict(self.env, DOTNET_CLI_HOME=str(self.root / "second home"), NUGET_PACKAGES=str(self.root / "second cache"))
        for args in (("init", "-q"), ("add", "."),
                     ("-c", "core.autocrlf=true", "checkout-index", "-a", f"--prefix={other.path.as_posix()}/")):
            subprocess.run(["git", "-c", "core.safecrlf=false", *args], cwd=self.path, check=True, capture_output=True)
        return other


def prepare_unity(game):
    (game.path / "Assets").mkdir()
    (game.path / "Assets/.gitkeep").touch()
    (game.path / "Packages").mkdir()
    (game.path / "Packages/manifest.json").write_text('{"dependencies":{}}')


def prepare_godot(game):
    (game.path / "Game.csproj").write_text("""<Project Sdk="Godot.NET.Sdk/4.7.2">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <EnableDynamicLoading>true</EnableDynamicLoading>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>
""")
    (game.path / "project.godot").write_text("""config_version=5

[application]
config/name="Game"
config/features=PackedStringArray("4.7", "C#", "GL Compatibility")

[dotnet]
project/assembly_name="Game"

[rendering]
renderer/rendering_method="gl_compatibility"
textures/vram_compression/import_etc2_astc=true
textures/vram_compression/import_s3tc_bptc=true
""")


def verify_cancel(game, args):
    """Press Ctrl+C while dotnet restore is still running."""
    stub = game.root / "slow dotnet"
    marker = game.root / "restore started"
    stub.write_text('#!/bin/sh\nsleep 90 &\necho "$$ $!" > "$LOCC_MARKER"\nwait\n')
    stub.chmod(0o755)
    before = game.snapshot()
    dll = game.locc("tool-info")["path"]
    with subprocess.Popen(["dotnet", dll, "setup", *args], cwd=game.path, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, start_new_session=True,
                          env=dict(game.env, DOTNET_HOST_PATH=str(stub), LOCC_MARKER=str(marker))) as process:
        try:
            deadline = time.monotonic() + 20
            while not (marker.exists() and marker.read_text().strip()) and process.poll() is None and time.monotonic() < deadline:
                time.sleep(0.02)
            assert (game.path / FOLDER[game.engine]).is_dir(), "Setup never reached the restore"
            process.send_signal(signal.SIGINT)
            output, error = process.communicate(timeout=20)
            assert process.returncode == 1, (process.returncode, output, error)
            assert "cancel" in json.loads(output)["diagnostics"][0]["message"].lower(), output
            assert game.snapshot() == before, "Cancellation did not restore the game"
            for pid in marker.read_text().split():
                try:
                    os.kill(int(pid), 0)
                except ProcessLookupError:
                    continue
                raise AssertionError(f"Restore process {pid} survived the cancellation")
        finally:
            if process.poll() is None:
                os.killpg(process.pid, signal.SIGKILL)


def pack_next(root, version):
    """Pack the same sources as the following patch release."""
    source = root / "next source"
    tracked = subprocess.check_output(["git", "ls-files", "-z"], cwd=ROOT).decode().split("\0")
    for name in filter(None, tracked):
        if name.startswith(("docs/", "samples/", "tests/")) or not (ROOT / name).is_file():
            continue
        target = source / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / name, target)
    major, minor, patch = version.split(".")
    following = f"{major}.{minor}.{int(patch) + 1}"
    for name, before, after in (
            ("Directory.Build.props", f"<Version>{version}<", f"<Version>{following}<"),
            ("unity/com.locc.unity/package.json", f'"version": "{version}"', f'"version": "{following}"'),
            ("godot/addons/locc/plugin.cfg", f'version="{version}"', f'version="{following}"')):
        file = source / name
        data = file.read_bytes()
        assert data.count(before.encode()) == 1, name
        file.write_bytes(data.replace(before.encode(), after.encode()))
    subprocess.run([sys.executable, source / "tools/editor-shared.py"], check=True)
    output = root / "next"
    subprocess.run(["dotnet", "pack", source / "src/Locc.Cli/Locc.Cli.csproj", "-c", "Release", "-o", output, "-v:q", "--nologo",
                    "-nodeReuse:false", "-p:UseSharedCompilation=false"], check=True, timeout=240, stdout=subprocess.DEVNULL)
    return following, output / f"Locc.Cli.{following}.nupkg"


def exercise(engine, root, feed, version, following):
    local = root / "feed"
    shutil.copytree(feed, local, ignore=lambda folder, names: [name for name in names if not name.endswith(".nupkg")])
    game = Game(root, "Game 日本語", engine, local)
    (prepare_unity if engine == "unity" else prepare_godot)(game)
    languages = ("--source", "ja", "--targets", "en,zh-Hans")
    if engine == "godot" and os.name == "posix":
        game.dotnet("tool", "install", "Locc.Cli", "--version", version)
        verify_cancel(game, languages)
        game.dotnet("tool", "uninstall", "Locc.Cli")
    game.install(version, *languages)
    assert game.adapter_version() == version
    script = game.path / SCRIPT[engine]
    assert not script.exists()

    # The first message does not exist yet, and the editor output is never committed.
    empty = game.clone("Empty clone")
    empty.dotnet("tool", "restore")
    empty.unchanged()
    game.locc("message", "add", "menu.play", "--text", "開始")
    game.setup()
    assert "Play" in script.read_text(encoding="utf-8")
    clone = game.clone("Clone")
    assert not (clone.path / SCRIPT[engine]).exists()
    adapter = clone.path / FOLDER[engine] / ("package.json" if engine == "unity" else "plugin.cfg")
    assert b"\r\n" in adapter.read_bytes(), "Expected Windows line endings in the clone"
    clone.dotnet("tool", "restore")
    restored = clone.setup()
    assert not restored["removed"] and not [file for file in restored["files"] if file.startswith(FOLDER[engine])], restored
    assert (clone.path / SCRIPT[engine]).read_bytes() == script.read_bytes()
    clone.unchanged()

    updated, package = following.result()
    shutil.copyfile(package, local / package.name)
    game.dotnet("tool", "update", "Locc.Cli")
    stale = game.path / FOLDER[engine] / "Editor/LocStale.cs"
    stale.write_text("// Shipped by an earlier version\n")
    operation = game.setup()
    assert operation["version"] == updated == game.adapter_version(), operation
    assert operation["removed"] == [FOLDER[engine] + "Editor/LocStale.cs"] and not stale.exists(), operation
    game.unchanged()
    game.dotnet("tool", "install", "Locc.Cli", "--version", version, "--tool-path", root / "old")
    before = game.snapshot()
    refused = game.locc("setup", expected=1, command=[root / "old" / ("locc.exe" if os.name == "nt" else "locc")])
    assert "dotnet tool restore" in refused["diagnostics"][0]["message"] and game.snapshot() == before, refused
    print(f"{engine} tool install, preview, replay, clone, update and downgrade refusal passed.", flush=True)


def run(*command, cwd, log, env=None, marker=None, timeout=300, expected=0):
    with log.open("wb") as stream:
        result = subprocess.run(command, cwd=cwd, env=env, stdout=stream, stderr=subprocess.STDOUT, timeout=timeout)
    text = log.read_text(errors="replace")
    if result.returncode != expected or marker and marker not in text:
        print(text[-4000:])
        raise RuntimeError(f"Check {log} for the {command[0]} result {result.returncode}.")
    return text


def executable(app):
    contents = app / "Contents"
    return contents / "MacOS" / plistlib.loads((contents / "Info.plist").read_bytes())["CFBundleExecutable"]


def run_unity(game, method, log):
    command = [UNITY / "Contents/MacOS/Unity", "-batchmode", "-nographics", "-quit", "-projectPath", game.path,
               "-logFile", log, "-executeMethod", "Locc.Uni.Samples." + method]
    code = subprocess.run(command, cwd=game.path, env=game.env, timeout=900).returncode
    return code, log.read_text(errors="replace")


def start_unity(root, feed, version, data):
    """Only game scripts and the fixture prefab come from the samples. All locc code comes from setup."""
    game = Game(root, "Unity Game", "unity", feed)
    prepare_unity(game)
    source = SAMPLES / "UnitySample"
    assets = game.path / "Assets"
    for name in ("Resources", "Editor/Probe"):
        (assets / name).mkdir(parents=True)
    (game.path / "ProjectSettings").mkdir()
    shutil.copyfile(source / "ProjectSettings/ProjectVersion.txt", game.path / "ProjectSettings/ProjectVersion.txt")
    game.install(version, "--project", str(data))
    shutil.copyfile(SAMPLES / "Shared/CatalogProbe.cs", assets / "CatalogProbe.cs")
    for name, target in (("Resources/Play.prefab", ""), ("Resources/Play.prefab.meta", ""), ("Editor/MacPlayer.cs", ""),
                         ("Scripts/SampleProbe.cs", "SampleProbe.cs"), ("Editor/ToolInstallProbe.cs", "Editor/Probe/ToolInstallProbe.cs")):
        shutil.copyfile(source / "Assets" / name, assets / (target or name))
    (assets / "Editor/Probe/Probe.asmdef").write_text(json.dumps({
        "name": "Locc.Uni.Editor.Tests", "references": ["Locc.Uni", "Locc.Uni.Editor"], "includePlatforms": ["Editor"]}))
    (game.path / "LoccProbe.tmp").touch()
    runpy.run_path(str(TOOLS / "prepare-samples.py"))["tmp_essentials"](UNITY / "Contents", game.path)
    code, log = run_unity(game, "ToolInstallProbe.Run", root / "unity-install.log")
    assert code == 0 and "LOCC UNITY INSTALL PASS" in log, root / "unity-install.log"
    package = json.loads((game.path / "Packages/packages-lock.json").read_bytes())["dependencies"]["com.locc.unity"]
    assert package["source"] == "embedded", package
    # The editor also records scene references in its local build output.
    operation = game.setup()
    assert not operation["removed"] and set(operation["files"]) <= {"Library/Locc/generated/"}, operation
    code, log = run_unity(game, "MacPlayer.Build", root / "unity-draft.log")
    assert code != 0 and "E-TIER-STATE" in log, root / "unity-draft.log"
    manifest = game.path / "dotnet-tools.json"
    manifest.rename(manifest.with_suffix(".off"))
    code, log = run_unity(game, "MacPlayer.Build", root / "unity-no-tool.log")
    # Unity only logs other exceptions from build callbacks and carries on. The sample's strict mode would hide that.
    assert code != 0 and re.search(r"BuildFailedException: .*dotnet tool install Locc\.Cli", log), root / "unity-no-tool.log"
    manifest.with_suffix(".off").rename(manifest)
    print("Unity opened the installed package and rejected drafts and a missing tool.", flush=True)
    return game


def finish_unity(game, root):
    code, log = run_unity(game, "MacPlayer.Build", root / "unity.log")
    assert code == 0, root / "unity.log"
    assert "menu.play" in (game.path / "Library/Locc/references.json").read_text()
    assert json.loads((game.path / "Library/Locc/generated/build-manifest.json").read_bytes())["profile"] == "release"
    player = (game.path / "../../artifacts/unity/Locc.app").resolve()  # MacPlayer.Build
    assert (player / "Contents/Frameworks/GameAssembly.dylib").is_file()
    for name in ("*.nupkg", "Locc.Tooling.dll", "Locc.Studio.dll", "locc.dll"):
        assert not any(player.rglob(name)), f"Unexpected development files in the Unity player: {name}"
    output = root / "unity-player.log"
    run(executable(player), "-batchmode", "-nographics", "-logFile", output, cwd=root, log=root / "unity-stdout.log", timeout=90)
    assert "LOCC UNITY IL2CPP PASS" in output.read_text()
    print("Unity serialized prefab, release build and IL2CPP player passed.", flush=True)


def start_godot(root, feed, version, data):
    game = Game(root, "Godot Game", "godot", feed)
    prepare_godot(game)
    settings = game.path / "project.godot"
    settings.write_text(settings.read_text().replace("[application]", '[application]\nrun/main_scene="res://Main.tscn"'))
    game.install(version, "--project", str(data))
    shutil.copyfile(SAMPLES / "Shared/CatalogProbe.cs", game.path / "CatalogProbe.cs")
    for name in ("Main.tscn", "Main.cs", "EditorProbe.cs", "EditorProbe.Source.cs", "export_presets.cfg"):
        shutil.copyfile(SAMPLES / "GodotSample" / name, game.path / name)
    game.dotnet("new", "sln", "--name", "Game", "--format", "sln")
    game.dotnet("sln", "Game.sln", "add", "Game.csproj")
    game.dotnet("build", "Game.csproj", "-m:1", "-nodeReuse:false", "-p:UseSharedCompilation=false")
    command = [GODOT, "--headless", "--path", game.path]
    editor = run(*command, "--editor", "res://Main.tscn", "--quit-after", "75", cwd=game.path, env=game.env, log=root / "editor.log")
    assert "ERROR:" not in editor and "Unicode parsing error" not in editor, editor[-3000:]
    game.unchanged()
    run(*command, "--quit-after", "180", marker="LOCC GODOT PASS", cwd=game.path, env=game.env, log=root / "source.log")
    run(*command, "--export-pack", "macOS", root / "unapproved.pck", marker="E-TIER-STATE", cwd=game.path, env=game.env,
        log=root / "godot-draft.log", expected=1)
    print("Godot opened the installed add-on and rejected drafts.", flush=True)
    return game


def finish_godot(game, root):
    app = root / "GodotGame.app"
    run(GODOT, "--headless", "--path", game.path, "--export-release", "macOS", app, marker="locc build release",
        cwd=game.path, env=game.env, log=root / "export.log")
    assert "menu.play" in (game.path / ".godot/locc/references.json").read_text()
    runpy.run_path(str(TOOLS / "check-hosts.py"))["verify_pack"](app, game.path / ".godot/locc/release/catalogs")
    assert not any(app.rglob("Locc.Tooling.dll"))
    run(executable(app), "--headless", "--quit-after", "180", marker="LOCC GODOT PASS", cwd=root, log=root / "godot-player.log")
    print("Godot autoload, serialized scene, release export and standalone player passed.", flush=True)


def players(engines, root, feed, version, cross):
    print(f"Player checks in {root}", flush=True)
    data = root / "翻訳 Data"
    shutil.copytree(SAMPLES / "LocalizationData", data, ignore=shutil.ignore_patterns(".loc", ".DS_Store"))
    start = {"unity": start_unity, "godot": start_godot}
    finish = {"unity": finish_unity, "godot": finish_godot}
    folders = {engine: root / engine for engine in engines}
    with ThreadPoolExecutor() as pool:
        pending = {engine: pool.submit(start[engine], folders[engine], feed, version, data) for engine in engines}
        games = {engine: game.result() for engine, game in pending.items()}
        # Approve only this temporary copy.
        for key in ("menu.play", "shop.buy_confirm", "shop.purchase_success", "test.literal", "test.multi_select"):
            next(iter(games.values())).locc("translation", "approve", key, "--locale", "en", "--by", "install-check")
        for result in [pool.submit(finish[engine], games[engine], folders[engine]) for engine in engines]:
            result.result()
    if cross:
        runpy.run_path(str(TOOLS / "check-cross-editors.py"))["verify"](root, games["unity"], games["godot"], data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("feed", type=Path)
    parser.add_argument("version")
    parser.add_argument("--engine", choices=("unity", "godot", "both"), default="both",
                        help="Godot needs its 4.7.2 packages in the local NuGet cache")
    parser.add_argument("--players", choices=("unity", "godot", "both"), help="Build and start real macOS players instead")
    parser.add_argument("--cross", action="store_true", help="Edit one project from both editors after the player checks")
    parser.add_argument("--work", type=Path, help="New directory to keep for inspection")
    args = parser.parse_args()
    if args.cross and args.players != "both":
        parser.error("--cross needs --players both")
    selected = args.players or args.engine
    engines = ("unity", "godot") if selected == "both" else (selected,)
    feed = args.feed.resolve()
    # Background shells start jobs with SIGINT ignored, and children would inherit that.
    signal.signal(signal.SIGINT, signal.default_int_handler)
    with tempfile.TemporaryDirectory(prefix="locc install ") as folder:
        root = Path(folder).resolve()
        if args.work:
            args.work.mkdir()
            root = args.work.resolve()
        if args.players:
            players(engines, root, feed, args.version, args.cross)
            return
        with ThreadPoolExecutor() as pool:
            following = pool.submit(pack_next, root, args.version)
            for result in [pool.submit(exercise, engine, root / engine, feed, args.version, following) for engine in engines]:
                result.result()


if __name__ == "__main__":
    main()
