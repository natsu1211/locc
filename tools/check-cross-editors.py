"""Finish the player checks of check-install.py with concurrent editing on the same disposable authoring project."""
import json
from pathlib import Path
import runpy
import subprocess
import time
from urllib.error import HTTPError
from urllib.request import ProxyHandler, Request, build_opener


INSTALL = runpy.run_path(str(Path(__file__).with_name("check-install.py")))
PLAY = "0b149d61-9bd6-47ac-aef1-d00200678041"


def verify(root, unity_game, godot_game, data):
    unity, godot = unity_game.path, godot_game.path
    cli = unity_game.locc("tool-info")["path"]
    prefab = unity / "Assets/Resources/Play.prefab"
    scene = godot / "Main.tscn"
    files = [prefab, scene, *list((data / "translations").rglob("*.json"))]
    original = {file: file.read_bytes() for file in files}
    with subprocess.Popen(["dotnet", cli, "studio", "--project", data, "--lifetime", "stdin"],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, cwd=root) as server:
        try:
            url, token = json.loads(server.stdout.readline())["url"].split("/#")
            http = build_opener(ProxyHandler({}))

            def studio(endpoint, body=None, status=200):
                request = Request(url + "/api/" + endpoint, headers={"X-Locc-Session": token, "Origin": url,
                                  "Content-Type": "application/json"}, data=json.dumps(body).encode() if body else None)
                try:
                    response = http.open(request, timeout=20)
                except HTTPError as error:
                    response = error
                with response:
                    assert response.status == status, (endpoint, response.status)
                    return json.load(response)

            opened = studio("source/" + PLAY)
            review = studio("message/" + PLAY + "?locale=en")
            assert opened["key"] == "menu.play" and opened["text"] == "開始"
            edit_in_engines(root, godot_game, unity_game)
            draft = dict(edit=opened["edit"], key=opened["key"], text="Studio draft", args={}, desc=opened["desc"])
            latest = studio("source", draft, 409)["latest"]
            assert latest["text"] == "スタート" and latest["desc"] == "Godot draft", latest
            stale = studio("write", dict(edit=review["edit"], action="approve"), 409)
            assert stale["diagnostic"]["code"] == "E-CONFLICT"
            saved = studio("source", dict(edit=latest["edit"], key="menu.start", text=latest["text"],
                                           args=latest["args"], desc=latest["desc"]))
            assert saved["id"] == PLAY
            focused = studio("page?locale=en&focus=" + PLAY)
            assert any(row["id"] == PLAY and row["key"] == "menu.start" for row in focused["rows"])
            assert {file: file.read_bytes() for file in files} == original
            server.stdin.close()
            assert server.wait(timeout=15) == 0
        finally:
            if server.poll() is None:
                server.kill()
    result = unity_game.locc("status", "--project", str(data), "--profile", "release", expected=1)
    slot = next(row["current"] for row in result["status"]["messages"] if row["id"] == PLAY and row["locale"] == "en")
    assert slot["isStale"] and not slot["eligible"], slot
    print("Unity edit, Godot conflict + merge, stale Studio approval, Studio rename, original ID and bindings passed.")


def edit_in_engines(root, godot_game, unity_game):
    unity, godot = unity_game.path, godot_game.path
    bridge = godot / ".loc/cross"
    bridge.mkdir(parents=True)
    gdlog = root / "godot-cross.log"
    ulog = root / "unity-cross.log"
    with gdlog.open("wb") as output, subprocess.Popen([INSTALL["GODOT"], "--headless", "--editor", "--path", godot,
        "res://Main.tscn", "--", "--locc-editor", "--locc-cross"], cwd=godot, env=godot_game.env,
        stdout=output, stderr=subprocess.STDOUT) as gd:
        try:
            deadline = time.monotonic() + 90
            while not (bridge / "ready").exists():
                if gd.poll() is not None or time.monotonic() > deadline:
                    raise RuntimeError(f"Godot draft did not open. Check {gdlog}")
                time.sleep(0.1)
            assert (bridge / "ready").read_text().lower() == PLAY
            proc = subprocess.run([INSTALL["UNITY"] / "Contents/MacOS/Unity", "-batchmode", "-quit", "-projectPath",
                                   unity, "-logFile", ulog, "-executeMethod", "Locc.Uni.Samples.ToolInstallProbe.CrossEdit"],
                                  cwd=unity, env=unity_game.env, timeout=150)
            assert proc.returncode == 0 and "LOCC UNITY CROSS PASS" in ulog.read_text(errors="replace"), ulog
            (bridge / "continue").touch()
            assert gd.wait(timeout=90) == 0 and "LOCC GODOT CROSS PASS" in gdlog.read_text(errors="replace"), gdlog
        finally:
            if gd.poll() is None:
                gd.kill()
