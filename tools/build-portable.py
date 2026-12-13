"""Prepare the renderer, licenses and four self-contained bridge executables. Python 3.11+, Pillow, Node, .NET 10."""
import argparse
import json
import os
import shutil
import subprocess
import tempfile
from pathlib import Path
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "src/Desktop"
BRIDGE = ROOT / "src/Bridge/ApexShell.Bridge.csproj"
OUTPUT = ROOT / "artifacts/portable-publish"
RIDS = ("linux-x64", "linux-arm64", "osx-x64", "osx-arm64")
PACKAGES = Path(os.environ.get("NUGET_PACKAGES", Path.home()/".nuget/packages")).resolve()


def execute(*args):
    subprocess.run(args, cwd=ROOT, check=True)


def prepare(app):
    (app/"vendor").mkdir(parents=True)
    (app/"licenses").mkdir()
    for f in APP.iterdir():
        if f.suffix in (".cjs", ".js"):
            execute("node", "--check", f)
        if f.name in ("index.html","package.json") or f.suffix in (".js",".cjs",".css",".svg"):
            shutil.copyfile(f, app / f.name)
    version = json.loads((app/"package.json").read_text(encoding="utf8"))["version"]
    assert f"<Version>{version}</Version>" in BRIDGE.read_text(encoding="utf8")
    with Image.open(ROOT/"src/App/Assets/workbench.ico") as icon:
        icon.convert("RGBA").save(app / "icon.png")
    def cp(source,name):
        shutil.copyfile(ROOT/source, app/name)
    cp("LICENSE","licenses/ApexShell.txt")
    cp("src/Desktop/licenses/SSH.NET.txt","licenses/SSH.NET.txt")
    cp("src/App/Terminal/DejaVuSansMono.ttf","vendor/DejaVuSansMono.ttf")
    cp("src/App/Terminal/LICENSE_DEJAVU","licenses/DejaVu.txt")
    for package in ("xterm","addon-fit","addon-search","addon-serialize"):
        src = Path("node_modules/@xterm")/package
        # addon-serialize 0.14 declares MIT but omits the shared license file from its npm tarball.
        license_file = src/"LICENSE"
        if package == "addon-serialize" and not (ROOT/license_file).is_file():
            license_file = src.parent/"xterm"/"LICENSE"
        cp(license_file,f"licenses/{package}.txt")
        cp(src/"lib"/(package+".js"),f"vendor/{package}.js")
    cp("node_modules/@xterm/xterm/css/xterm.css","vendor/xterm.css")
    packages = json.loads((BRIDGE.parent/"packages.lock.json").read_text("utf8"))["dependencies"]["net10.0"]
    for name,item in packages.items():
        if item["type"]=="Project" or name=="SSH.NET":
            continue
        src = PACKAGES/name.lower()/item["resolved"]
        if name=="BouncyCastle.Cryptography":
            cp(src/"LICENSE.md","licenses/BouncyCastle.md")
        else:
            for file in ("LICENSE.TXT","THIRD-PARTY-NOTICES.TXT"):
                cp(src/file,f"licenses/{name}.{file}")
    assets = json.loads((BRIDGE.parent/"obj/project.assets.json").read_text("utf8"))
    runtime = next(d for d in assets["project"]["frameworks"]["net10.0"]["downloadDependencies"]
                   if d["name"].lower()=="microsoft.netcore.app.runtime.linux-x64")
    v = runtime["version"].strip("[]").split(",")[0]
    for name in ("LICENSE.TXT","THIRD-PARTY-NOTICES.TXT"):
        cp(PACKAGES/runtime["name"].lower()/v/name,"licenses/dotnet."+name)


def replace(src, name):
    # Only replace outputs produced by this script. Never clean an application / workspace.
    dest = OUTPUT/name
    if dest.exists():
        if dest.is_symlink() or dest.resolve()!=dest or (dest/"Data").exists():
            raise ValueError(f"Unexpected output directory: {dest}")
        if not (dest/("package.json" if name=="app" else "ApexShell.Bridge.dll")).is_file():
            raise ValueError(f"Unrecognized output: {dest}")
        dest.rename(src.parent/(name+"-old"))
    src.rename(dest)


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--app-only",action="store_true",help="Refresh assets from an existing restore")
    parser.add_argument("--prepared",action="store_true",help="Reuse existing npm ci and locked dotnet restore")
    args=parser.parse_args()
    if not args.prepared and not args.app_only:
        execute("npm.cmd" if os.name=="nt" else "npm","ci","--ignore-scripts","--no-audit","--no-fund")
        execute("dotnet","restore",BRIDGE,"--locked-mode","--configfile",ROOT/"NuGet.Config")
    OUTPUT.mkdir(exist_ok=True,parents=True)
    with tempfile.TemporaryDirectory(dir=OUTPUT) as stage:
        temp=Path(stage)
        prepare(temp/"app")
        if not args.app_only:
            for rid in RIDS:
                execute("dotnet","publish",BRIDGE,"-c","Release","-r",rid,"--self-contained","true",
                        "--no-restore","-o",temp/rid,"-p:DebugType=None","-p:DebugSymbols=false",
                        "-p:ContinuousIntegrationBuild=true","-p:IncludeSourceRevisionInInformationalVersion=false")
                replace(temp/rid,rid)
        replace(temp/"app","app")
    print(OUTPUT)
