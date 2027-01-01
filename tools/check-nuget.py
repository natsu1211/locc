"""Validate a locc release feed and run both packages in an isolated, offline consumer."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from urllib.request import ProxyHandler, Request, build_opener
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
PACKAGES = ("Locc.Runtime", "Locc.Cli")
ADAPTERS = {
    "unity": (ROOT / "unity/com.locc.unity", {".cs", ".meta", ".json", ".asmdef"}),
    "godot": (ROOT / "godot/addons/locc", {".cs", ".uid", ".cfg"})
}


def call(cli, *args, expected=0):
    completed = subprocess.run([cli, *args], capture_output=True, text=True, timeout=40)
    assert completed.returncode == expected, completed.stdout + completed.stderr
    result = json.loads(completed.stdout)
    assert result["success"] == (expected == 0)
    return result


def studio(cli, project):
    with subprocess.Popen([cli, "studio", "--project", project, "--lifetime", "stdin"],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as server:
        try:
            session = json.loads(server.stdout.readline())
            url, token = session["url"].split("#")
            http = build_opener(ProxyHandler({}))
            assert b"/app.js" in http.open(url, timeout=5).read()
            assert b"English" in http.open(url + "i18n.js", timeout=5).read()
            page = json.load(http.open(Request(url + "api/page", headers={"X-Locc-Session": token}), timeout=5))
            assert page["rows"][0]["key"] == "menu.play"
            server.stdin.close()
            assert server.wait(timeout=15) == 0
        finally:
            if server.poll() is None:
                server.kill()


def check_packages(feed, version, repository, commit):
    expected = {f"{name}.{version}.nupkg" for name in PACKAGES}
    names = {package.name for package in feed.glob("*.nupkg")}
    if names != expected:
        raise ValueError(f"Expected {sorted(expected)}, found {sorted(names)}")
    for name in PACKAGES:
        with zipfile.ZipFile(feed / f"{name}.{version}.nupkg") as archive:
            metadata = ET.fromstring(archive.read(name + ".nuspec")).find("{*}metadata")
            assert metadata.findtext("{*}id") == name
            assert metadata.findtext("{*}version") == version
            assert not metadata.findall(".//{*}dependency"), f"{name} requires other packages"
            if repository:
                assert metadata.find("{*}repository").get("url") == repository
            if commit:
                assert metadata.find("{*}repository").get("commit") == commit
            assert metadata.findtext("{*}license") == "MIT"
            assert archive.read("LICENSE.txt") == (ROOT / "LICENSE.txt").read_bytes()
            assert archive.read("UNICODE-LICENSE.txt") == (ROOT / "spec/UNICODE-LICENSE.txt").read_bytes()
            assert archive.read(metadata.findtext("{*}readme")) == (ROOT / "README.md").read_bytes()
            if name == "Locc.Runtime":
                runtime = archive.read("lib/netstandard2.1/Locc.Runtime.dll")
                assert archive.read("lib/netstandard2.1/Locc.Runtime.xml")
            else:
                assert metadata.find(".//{*}packageType").get("name") == "DotnetTool"
                assert archive.read("tools/net10.0/any/Locc.Runtime.dll") == runtime
                base = "tools/net10.0/any/adapters/"
                packed = {name for name in archive.namelist() if name.startswith(base)}
                expected = {base + "LICENSE.txt": ROOT / "LICENSE.txt", base + "UNICODE-LICENSE.txt": ROOT / "spec/UNICODE-LICENSE.txt"}
                for engine, (source, types) in ADAPTERS.items():
                    expected.update({f"{base}{engine}/{path.relative_to(source).as_posix()}": path
                                     for path in source.rglob("*") if path.suffix in types})
                assert packed == set(expected), packed ^ set(expected)
                for path, source in expected.items():
                    assert archive.read(path) == source.read_bytes(), path


def exercise(feed, version, root):
    # Only this process and its children see the disposable cache and local feed.
    os.environ.update(DOTNET_CLI_HOME=str(root), NUGET_PACKAGES=str(root / "packages"),
                      DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_NOLOGO="1",
                      DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1")
    sources = ET.Element("packageSources")
    ET.SubElement(sources, "clear")
    ET.SubElement(sources, "add", key="locc", value=str(feed))
    config = ET.Element("configuration")
    config.append(sources)
    config_path = root / "NuGet.Config"
    ET.ElementTree(config).write(config_path, encoding="utf-8")

    def dotnet(*args):
        subprocess.run(["dotnet", *args], cwd=root, check=True, timeout=120)

    # The global installation is scoped to a disposable user profile. Never register tools in the developer's home.
    home = root / "global-home"
    home.mkdir()
    env = dict(os.environ, HOME=str(home), USERPROFILE=str(home), DOTNET_CLI_HOME=str(home), NUGET_PACKAGES=str(home / "packages"))
    subprocess.run(["dotnet", "tool", "install", "--global", "Locc.Cli", "--version", version, "--configfile", config_path],
                   cwd=home, env=env, check=True, timeout=120)
    global_cli = home / ".dotnet/tools" / ("locc.exe" if os.name == "nt" else "locc")
    assert json.loads(subprocess.check_output([global_cli, "--version"], env=env, cwd=home, timeout=30))["version"] == version

    dotnet("new", "tool-manifest", "--no-update-check", "--output", ".config")
    dotnet("tool", "install", "--local", "Locc.Cli", "--version", version, "--configfile", config_path)
    manifest = root / ".config/dotnet-tools.json"
    assert json.loads(manifest.read_bytes())["tools"]["locc.cli"]["version"] == version
    # A second developer has neither the installer's tool resolver cache nor its packages.
    os.environ.update(DOTNET_CLI_HOME=str(root / "second-home"), NUGET_PACKAGES=str(root / "restored"))
    dotnet("tool", "restore", "--tool-manifest", manifest, "--configfile", config_path)
    installed = subprocess.check_output(["dotnet", "tool", "run", "locc", "--", "--version"],
                                        cwd=root, timeout=30)
    assert json.loads(installed)["version"] == version

    dotnet("tool", "install", "Locc.Cli", "--version", version, "--configfile", config_path,
           "--tool-path", root / "bin")
    cli = root / "bin" / ("locc.exe" if os.name == "nt" else "locc")
    assert call(cli, "--version")["version"] == version
    data = root / "LocalizationData"
    shutil.copytree(ROOT / "samples/LocalizationData", data, ignore=shutil.ignore_patterns(".loc", ".DS_Store"))
    call(cli, "check", "--project", data, "--profile", "dev")
    call(cli, "build", "--project", data, "--profile", "dev", "--out", root / "generated")
    studio(cli, data)

    # Reuse the catalog assertions in a normal managed app with no project references.
    consumer = root / "consumer"
    consumer.mkdir()
    shutil.copyfile(ROOT / "samples/Shared/CatalogProbe.cs", consumer / "CatalogProbe.cs")
    shutil.copyfile(ROOT / "tests/Locc.NativeSmoke/Program.cs", consumer / "Program.cs")
    shutil.copyfile(root / "generated/L.g.cs", consumer / "L.g.cs")
    app = consumer / "Consumer.csproj"
    app.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Locc.Runtime" Version="[{version}]" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
    dotnet("restore", app, "--configfile", config_path)
    dotnet("build", app, "--no-restore", "-c", "Release", "-nodeReuse:false", "-p:UseSharedCompilation=false")
    output = subprocess.check_output(["dotnet", consumer / "bin/Release/net10.0/Consumer.dll", root / "generated"],
                                     cwd=root, timeout=30)
    assert b"LOCC NATIVE PASS" in output


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("feed", type=Path)
    parser.add_argument("version")
    parser.add_argument("--repository")
    parser.add_argument("--commit")
    args = parser.parse_args()
    feed = args.feed.resolve()
    check_packages(feed, args.version, args.repository, args.commit)
    with tempfile.TemporaryDirectory(prefix="locc NuGet ") as folder:
        exercise(feed, args.version, Path(folder))
    print(f"locc {args.version} passed local NuGet install, Studio and managed runtime checks.")


if __name__ == "__main__":
    main()
