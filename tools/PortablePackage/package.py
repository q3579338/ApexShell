"""Build or statically verify the four ApexShell desktop preview packages."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import io
import json
import plistlib
import re
import stat
import tempfile

import freerdp
from mac_installer import installer
import zipfile
from pathlib import Path, PurePosixPath

from PIL import Image

from electron import OUT, ROOT, TARGETS, VERSION, archives, digest
from formats import EXEC, Entry, check_native, directory_tree, require, verify_deb, write_deb
from xray import payload as xray_payload


HERE = Path(__file__).resolve().parent
PUBLISH = ROOT / "artifacts" / "portable-publish"
DIST = OUT / "dist"
BRIDGE = "ApexShell.Bridge"
BUNDLE_ID = "com.github.q3579338.ApexShell"
MAC = "ApexShell.app/Contents"
LINUX = "opt/apexshell"
DESKTOP = b"""[Desktop Entry]
Type=Application
Name=ApexShell
Comment=SSH terminal and SFTP file manager
Exec=/opt/apexshell/apexshell
Icon=apexshell
Terminal=false
Categories=Network;TerminalEmulator;
StartupWMClass=ApexShell
"""
# Electron 45 DT_NEEDED plus .NET 10 native dependencies for Ubuntu and Debian.
DEPENDS = (
    "ca-certificates, libbrotli1, libc6 (>= 2.31), libgcc-s1, libstdc++6, libgssapi-krb5-2, tzdata, zlib1g, "
    "libssl3t64 | libssl3, libicu78 | libicu76 | libicu74 | libicu72 | libicu70, "
    "libglib2.0-0t64 | libglib2.0-0, libnspr4, libnss3, libatk1.0-0t64 | libatk1.0-0, "
    "libatk-bridge2.0-0t64 | libatk-bridge2.0-0, libcups2t64 | libcups2, "
    "libatspi2.0-0t64 | libatspi2.0-0, libasound2t64 | libasound2, libdbus-1-3, "
    "libcairo2, libgtk-3-0t64 | libgtk-3-0, libpango-1.0-0, libx11-6, libxcomposite1, "
    "libxdamage1, libxext6, libxfixes3, libxrandr2, libgbm1, libexpat1, libxcb1, "
    "libxkbcommon0, libudev1"
)


def asset(name):
    return (HERE / name).read_bytes().replace(b"\r\n", b"\n")


def icon(format_name):
    buffer = io.BytesIO()
    with Image.open(ROOT / "src/App/Assets/workbench.ico") as image:
        image.convert("RGBA").save(buffer, format=format_name)
    return Entry(buffer.getvalue())


def published_files(folder):
    # Reject links, test fixtures and unrecognized files before reading any payload.
    directory = PUBLISH / folder
    require(directory.resolve() == directory and directory.is_dir(), f"Missing or linked {folder}")
    files = {}
    for file in sorted(directory.rglob("*")):
        name = file.relative_to(directory).as_posix()
        require(file.resolve() == file and not file.is_symlink(), f"Linked input {name}")
        require(not re.search(r"(^|/)(\.|data(?:-|/)|test[s]?(?:[./_-]|$)|__tests__|fixtures/)", name, re.I)
                and not re.search(r"([.-](test|spec)\.|[\x00-\x1f\\])", name, re.I),
                f"Unexpected input {name}")
        if file.is_dir():
            continue
        if folder == "app":
            allowed = bool(re.fullmatch(
                r"package\.json|index\.html|[^/]+\.(?:js|cjs|css|svg|png)|"
                r"vendor/.+\.(?:js|mjs|cjs|css|svg|png|ttf|woff2?|map)|"
                r"(?:licenses|vendor)/.*(?:LICENSE|NOTICE|\.(?:md|txt|html))", name, re.I))
        else:
            allowed = (name in (BRIDGE, "createdump", BRIDGE + ".deps.json", BRIDGE + ".runtimeconfig.json")
                       or file.suffix in (".dll", ".so", ".dylib"))
        require(allowed and file.is_file(), f"Unrecognized published file {folder}/{name}")
        data = file.read_bytes()
        native = name in (BRIDGE, "createdump") or file.suffix in (".so", ".dylib")
        if native:
            check_native(data, folder, name)
        files[name] = Entry(data, EXEC) if native else Entry(data)
    return files


def app_inputs():
    files = published_files("app")
    manifest = json.loads(files["package.json"].data)
    require(manifest["productName"] == "ApexShell" and manifest["name"] == "apexshell"
            and manifest["main"] == "main.cjs", "Invalid desktop manifest")
    version = manifest["version"]
    require(re.fullmatch(r"\d+\.\d+\.\d+(?:-[A-Za-z0-9.]+)?", version), "Invalid version")
    require({"main.cjs", "bridge.cjs", "preload.cjs", "index.html", "icon.png", "app.js", "interface.js",
             "batch.js", "desktop-tools.js", "native-tools.cjs", "native-language.cjs", "pathsync.js", "network.js", "nodes.js", "workspace.js", "sessions.js", "files.js", "desktop.css",
             "commands.js", "commands6.css", "columns.js", "directory.js", "directory.css", "scrollback.js", "tabs.js", "filetools.js", "filetools.css", "ping.js", "ping.css",
             "workbench.css", "metrics.js", "metrics.css", "language.js", "language.css", "layout.js", "search.js",
             "tray.cjs", "highlight.js", "appearance.cjs", "appearance.js", "options.js", "imports.js", "imports.css", "zmodem.js", "vendor/addon-search.js",
             "vendor/addon-serialize.js", "licenses/addon-serialize.txt", "licenses/addon-search.txt"} <= files.keys()
            and any(name.startswith("licenses/") for name in files)
            and any(name.startswith("vendor/") for name in files), "Incomplete desktop payload")
    references = re.findall(r'(?:src|href)="([^"]+)"', files["index.html"].data.decode("utf-8"))
    require(set(references) <= files.keys(), "Missing application script, stylesheet or icon")
    return files, version


def bridge_inputs(rid, version):
    files = published_files(rid)
    extension = ".dylib" if rid.startswith("osx-") else ".so"
    require({BRIDGE, BRIDGE + ".dll", BRIDGE + ".runtimeconfig.json", "libcoreclr" + extension,
             "libhostfxr" + extension, "libhostpolicy" + extension} <= files.keys(),
            f"Incomplete self-contained release for {rid}")
    deps = json.loads(files[BRIDGE + ".deps.json"].data)
    require(deps["runtimeTarget"]["name"].endswith("/" + rid), f"Bridge RID mismatch for {rid}")
    require(f"{BRIDGE}/{version}" in deps["libraries"], f"Bridge version mismatch for {rid}")
    return files


def mac_name(name):
    # Framework names and their relative symlink targets are embedded in Mach-O.
    # Only the outer app, four Helper bundles and their matching binaries change.
    name = name.replace("Electron.app", "ApexShell.app", 1)
    name = name.replace("/Electron Helper", "/ApexShell Helper")
    if name == MAC + "/MacOS/Electron":
        name = MAC + "/MacOS/ApexShell"
    return name


def mac_build_number(version):
    # ZIP previews up to preview.6 all used 1.0.0, including development builds.
    # Keep installer receipts increasing without changing the public short version.
    parts = re.fullmatch(r"(\d{1,2})\.(\d{1,2})\.(\d{1,2})(?:-preview\.(\d{1,2}))?", version)
    require(parts and parts[4] != "99", f"Unsupported Mac build version {version}")
    return f"{int(parts[1])*100+int(parts[2])}.{int(parts[3])}.{int(parts[4] or 99)}"


def mac_plist(name, data, version):
    plist = plistlib.loads(data)
    product = PurePosixPath(name).parents[1].stem
    suffix = ""
    if product == "ApexShell":
        plist["CFBundleIconFile"] = "ApexShell.icns"
        plist.pop("ElectronAsarIntegrity", None)  # default_app.asar was removed
        for key in list(plist):
            if key.endswith("UsageDescription") or key == "NSAppTransportSecurity":
                del plist[key]
        plist["NSLocalNetworkUsageDescription"] = "Connect to local SSH and SFTP servers you select."
    else:
        role = re.fullmatch(r"ApexShell Helper(?: \((\w+)\))?", product)
        require(role, f"Unknown Electron helper: {product}")
        suffix = ".helper" + ("." + role[1].lower() if role[1] else "")
    build = mac_build_number(version)
    plist.update(CFBundleName=product, CFBundleExecutable=product, CFBundleDisplayName=product,
                 CFBundleIdentifier=BUNDLE_ID + suffix, CFBundleVersion=build,
                 CFBundleShortVersionString=version.split("-")[0])
    return plistlib.dumps(plist)


def electron_tree(source, rid, version):
    mac = rid.startswith("osx-")
    files = {}
    with zipfile.ZipFile(source) as archive:
        require(archive.read("version").decode().strip() == VERSION, source.name)
        for info in archive.infolist():
            name = info.filename.rstrip("/")
            if name in ("resources/default_app.asar", "Electron.app/Contents/Resources/default_app.asar",
                        "Electron.app/Contents/Resources/electron.icns"):
                continue
            # Keep every variant of the three UI languages, including Chromium's
            # grammatical-gender subresources. Never drop the en-US fallback.
            locale = re.search(r"/([^/]+)\.lproj(?:/|$)", name) if mac else re.fullmatch(r"locales/(.+)\.pak", name)
            if locale and not re.fullmatch(r"(?:en(?:[-_](?:US|GB))?|zh[-_](?:CN|TW))(?:_(?:NEUTER|MASCULINE|FEMININE))?", locale[1]):
                continue
            data = archive.read(info)
            mode = info.external_attr >> 16
            if mode == EXEC:
                check_native(data, rid, name)
            if mac:
                if name in ("LICENSE", "LICENSES.chromium.html", "version"):
                    name = f"{MAC}/Resources/licenses/electron/{name}"
                else:
                    name = mac_name(name)
                    if name.endswith(".app/Contents/Info.plist"):
                        data = mac_plist(name, data, version)
            else:
                name = LINUX + "/" + ("apexshell" if name == "electron" else name)
            require(name not in files, f"Duplicate Electron entry {name}")
            files[name] = Entry(data, mode)
    if mac:
        require(sum(stat.S_ISLNK(e.mode) for e in files.values()) == 14, "Missing framework links")
        require(sum(n.endswith(".app/Contents/Info.plist") for n in files) == 5, "Missing helper")
        require(files[MAC + "/MacOS/ApexShell"].mode == EXEC, "Missing macOS executable")
        files[MAC + "/Resources/ApexShell.icns"] = icon("ICNS")
    else:
        require(files[LINUX + "/apexshell"].mode == files[LINUX + "/chrome-sandbox"].mode == EXEC,
                "Invalid Linux executable modes")
        files["usr/bin/apexshell"] = Entry(b"/opt/apexshell/apexshell", stat.S_IFLNK | 0o777)
        files["usr/share/applications/apexshell.desktop"] = Entry(DESKTOP)
        files["usr/share/icons/hicolor/256x256/apps/apexshell.png"] = icon("PNG")
        copyright_text = ((ROOT / "LICENSE").read_bytes() +
                          b"\nAppArmor template adapted from electron-builder\n" +
                          asset("electron-builder.LICENSE") +
                          b"\n\nSee also /opt/apexshell/LICENSE, /opt/apexshell/LICENSES.chromium.html\n"
                          b"/opt/apexshell/resources/app/licenses/ and /opt/apexshell/resources/licenses/.\n"
                          b"Xray-core (MPL 2.0): see LICENSE.Xray.txt and SOURCE.Xray.txt in resources/licenses/.\n")
        files["usr/share/doc/apexshell/copyright"] = Entry(copyright_text)
        files[LINUX + "/resources/apexshell.apparmor"] = Entry(asset("apexshell.apparmor"))
    return files


def deb_control(tree, rid, version, flavor=None):
    dependency = DEPENDS + (", " + freerdp.depends(rid, flavor) if flavor else "")
    suggested = "" if flavor else "\nSuggests: freerdp3-x11 | freerdp-x11"
    architecture = {"linux-x64": "amd64", "linux-arm64": "arm64"}[rid]
    installed = sum(max(1, (len(item.data) + 1023) // 1024) for item in tree.values())
    text = f"""Package: apexshell
Version: {version.replace('-', '~')}{'+' + flavor + '.freerdp' if flavor else ''}
Architecture: {architecture}
Section: net
Priority: optional
Maintainer: q3579338 <q3579338@users.noreply.github.com>
Homepage: https://github.com/q3579338/ApexShell
Installed-Size: {installed}
Depends: {dependency}
Recommends: fonts-noto-cjk{suggested}
Description: ApexShell SSH and SFTP desktop client
 Graphical SSH terminal and SFTP file manager with local workspaces.
"""
    hashes = "".join(f"{hashlib.md5(e.data, usedforsecurity=False).hexdigest()}  {n}\n"
                     for n, e in tree.items() if stat.S_ISREG(e.mode))
    return {"control": Entry(text.encode()), "md5sums": Entry(hashes.encode()),
            "postinst": Entry(asset("postinst"), EXEC), "prerm": Entry(asset("prerm"), EXEC)}


def package(rid, source, app, version, output, verify_only, flavor=None, mac_root=None):
    mac = rid.startswith("osx-")
    xray = xray_payload(rid)
    bridge = bridge_inputs(rid, version)
    files = electron_tree(source, rid, version)
    resources = MAC + "/Resources" if mac else LINUX + "/resources"
    for subdir, payload in (("app", app), ("bridge", bridge)):
        for name, entry in payload.items():
            files[f"{resources}/{subdir}/{name}"] = entry
    rdp = (freerdp.mac_payload(rid, mac_root) if mac_root else
           freerdp.payload(rid, flavor) if flavor else {})
    for name, entry in rdp.items():
        path = f"{resources}/{name}"
        require(path not in files and (name.startswith("bridge/freerdp/") or
                name.startswith("licenses/freerdp/")), f"Invalid FreeRDP entry {name}")
        files[path] = entry
    for name, entry in xray.items():
        path = f"{resources}/{name}"
        require(path not in files, f"Duplicate Xray entry {path}")
        files[path] = entry
    files[f"{resources}/licenses/ApexShell-LICENSE"] = Entry((ROOT / "LICENSE").read_bytes())
    tree = directory_tree(files)
    suffix = ("-" + flavor if flavor else "") + ("-freerdp" if rdp else "") + (".pkg" if mac else ".deb")
    path = output / f"ApexShell-{version}-{rid.replace('osx-', 'darwin-')}{suffix}"
    if mac:
        import mac_sign
        tree = mac_sign.signed(tree)
        installer(path, tree, rid, verify_only)
    else:
        control = deb_control(tree, rid, version, flavor)
        if not verify_only:
            write_deb(path, control, tree)
        verify_deb(path, control, tree)
    checksum = digest(path)
    print(f"Verified {path.name} ({len(tree)} entries, {path.stat().st_size} bytes) {checksum}", flush=True)
    return f"{checksum}  {path.name}\n"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--verify-only", action="store_true", help="compare packages against all inputs")
    parser.add_argument("--rid", choices=TARGETS, help="only this platform, stored in a separate directory")
    parser.add_argument("--jobs", type=int, default=1, choices=range(1, 5), help="concurrent archives (more RAM)")
    variants = parser.add_mutually_exclusive_group()
    variants.add_argument("--freerdp", choices=freerdp.FLAVORS, help="Linux-only, distro-specific FreeRDP packages")
    variants.add_argument("--freerdp-root", type=Path, help="macOS-only, verified native FreeRDP tree")
    args = parser.parse_args()
    app, version = app_inputs()
    prefix = "linux-" if args.freerdp else "osx-" if args.freerdp_root else ""
    targets = [rid for rid in TARGETS if rid.startswith(prefix)]
    if args.rid:
        if args.rid not in targets:
            parser.error("Selected RID does not match the requested FreeRDP variant")
        targets = [args.rid]
    sources = archives(targets)
    dist = DIST / (args.freerdp or ("mac-freerdp" if args.freerdp_root else ""))
    if args.rid:
        dist = dist / args.rid
    require(dist.resolve() == dist, "Linked output directory")
    with tempfile.TemporaryDirectory(dir=OUT) as temp:
        output = dist if args.verify_only else Path(temp)
        def process(rid):
            return package(rid, sources[rid], app, version, output, args.verify_only, args.freerdp, args.freerdp_root)

        with ThreadPoolExecutor(args.jobs) as pool:
            hashes = "".join(pool.map(process, targets))
        sums = output / "SHA256SUMS"
        versioned = output / ("SHA256SUMS-" + version)
        if args.verify_only:
            require(sums.read_bytes() == hashes.encode(), "SHA256SUMS mismatch")
            require(versioned.read_bytes() == hashes.encode(), "Versioned checksums mismatch")
        else:
            sums.write_bytes(hashes.encode())
            versioned.write_bytes(hashes.encode())
            dist.mkdir(exist_ok=True, parents=True)
            for path in sorted(output.iterdir()):
                path.replace(dist / path.name)


if __name__ == "__main__":
    main()
