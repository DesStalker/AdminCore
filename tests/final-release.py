"""Verify a stable release using the accepted packages, frozen publishes and exact Git export."""
import argparse
import hashlib
from pathlib import Path
import re
import runpy
import tarfile
from zipfile import ZipFile

base = runpy.run_path(str(Path(__file__).with_name("rc4-release.py")))
sha, require, identical = (base[k] for k in ("sha", "require", "identical"))
SETUP = "AdminCore-Desktop-2.1.0-win-x64-Setup.exe"
DESKTOP = "AdminCore-Desktop-2.1.0-win-x64.zip"
FROZEN = base["LEGACY"] | base["UNCHANGED_SINCE_RC4"] | {
    "Tasks-1.4.1.acmod": "24235891f6fde12fe2f9675c46a2ae271124aea0b6dedc7ccd6f901c120fa838",
    "Notifications-1.0.1.acmod": "6172ca5bf0a8e0fadec43189b1bfab50a1e34ffb8f24c187a5d7cc8d609b6605",
}


def verify(out, build, commit, version):
    docker = f"AdminCore-Docker-{version}-linux-x64.tar.gz"
    tech = f"AdminCore-Technical-{version}.zip"
    kit = f"AdminCore-Deployment-{version}.zip"
    linux = f"AdminCore-Server-{version}-linux-x64.tar.gz"
    names = {SETUP, docker, tech, kit, linux, DESKTOP, *FROZEN}
    require(re.fullmatch(r"[0-9a-f]{40}", commit), "Expected exact Git commit")
    require({f.name for f in out.iterdir()} == names | {"SHA256SUMS.txt"}, "Unexpected release inventory")
    declared = {}
    for line in (out / "SHA256SUMS.txt").read_text(encoding="utf-8").splitlines():
        m = re.fullmatch(r"([0-9a-f]{64})  ([\w.-]+)", line)
        require(m and m[2] not in declared, "Malformed or duplicate checksum")
        declared[m[2]] = m[1]
    identical(declared, {name: sha(out / name) for name in names}, "Release checksums")
    for name, expected in FROZEN.items():
        require(declared[name] == expected, f"Changed accepted distribution {name}")
    print("PASS thirteen release assets and seven unchanged RC.4.1 archives")
    base["verify_server"](out / linux, build / "native-server", build)
    with tarfile.open(out / linux, "r:gz") as tar:
        files = {p.name.removeprefix("./"): p for p in tar if p.isfile()}
        prefix = "desktop-download/" + SETUP
        require({k for k in files if k.startswith("desktop-download/")} == {prefix, prefix + ".sha256"},
                "Unexpected download payload")
        require(tar.extractfile(files[prefix + ".sha256"]).read().decode().strip() == declared[SETUP] and
                hashlib.file_digest(tar.extractfile(files[prefix]), "sha256").hexdigest() == declared[SETUP],
                "Native installer differs")
    if version == "2.1.1":
        require(declared[SETUP] == "bc3ff917bda1275ee0a9d9e5faeb5f7354ed7e1a130c435657cb23d38ae2551c" and
                declared[DESKTOP] == "7964dd2e828d8bf4b26b39966a9252d47e6277aced7c4b2f7f2fa818fb55e6ae",
                "Released Desktop 2.1.0 must be retained byte for byte")
    else:
        with ZipFile(out / DESKTOP) as z:
            identical(base["zipped"](z), base["tree"](build / "desktop-win-x64"), "Portable Windows publish")
        base["check_pe"]((build / "desktop-win-x64/AdminCore.Desktop.exe").read_bytes())
        require(declared[SETUP] == sha(build / SETUP), "Packaging altered Setup")
    with ZipFile(out / kit) as z:
        base["verify_kit"](z, base["zipped"](z), commit)
    for name in (docker, tech):
        require(declared[name] == sha(build / name), f"Packaging altered {name}")
    with ZipFile(out / tech) as z:
        require(z.testzip() is None and f"AdminCore-{version}.docx" in z.namelist(), "Technical dossier missing")
    print("PASS native server, verified installer, portable Desktop, Docker kit, technical materials and Git kit", commit)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("commit")
    parser.add_argument("--version", choices=("2.1.0", "2.1.1"), default="2.1.1")
    parser.add_argument("--release", type=Path)
    parser.add_argument("--build", type=Path)
    args = parser.parse_args()
    verify(args.release or Path("artifacts/release-" + args.version),
           args.build or Path("artifacts/" + ("patch211" if args.version == "2.1.1" else "final")),
           args.commit, args.version)
