"""Verify the 2.1.0 release using the accepted packages, frozen publishes and exact Git export."""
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
DOCKER = "AdminCore-Docker-2.1.0-linux-x64.tar.gz"
TECH = "AdminCore-Technical-2.1.0.zip"
KIT = "AdminCore-Deployment-2.1.0.zip"
LINUX = "AdminCore-Server-2.1.0-linux-x64.tar.gz"
DESKTOP = "AdminCore-Desktop-2.1.0-win-x64.zip"
FROZEN = base["LEGACY"] | base["UNCHANGED_SINCE_RC4"] | {
    "Tasks-1.4.1.acmod": "24235891f6fde12fe2f9675c46a2ae271124aea0b6dedc7ccd6f901c120fa838",
    "Notifications-1.0.1.acmod": "6172ca5bf0a8e0fadec43189b1bfab50a1e34ffb8f24c187a5d7cc8d609b6605",
}


def verify(out, build, commit):
    names = {SETUP, DOCKER, TECH, KIT, LINUX, DESKTOP, *FROZEN}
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
    base["verify_server"](out / LINUX, build / "native-server", build)
    with tarfile.open(out / LINUX, "r:gz") as tar:
        files = {p.name.removeprefix("./"): p for p in tar if p.isfile()}
        prefix = "desktop-download/" + SETUP
        require({k for k in files if k.startswith("desktop-download/")} == {prefix, prefix + ".sha256"},
                "Unexpected download payload")
        require(tar.extractfile(files[prefix + ".sha256"]).read().decode().strip() == declared[SETUP] and
                hashlib.file_digest(tar.extractfile(files[prefix]), "sha256").hexdigest() == declared[SETUP],
                "Native installer differs")
    with ZipFile(out / DESKTOP) as z:
        identical(base["zipped"](z), base["tree"](build / "desktop-win-x64"), "Portable Windows publish")
    with ZipFile(out / KIT) as z:
        base["verify_kit"](z, base["zipped"](z), commit)
    for name in (DOCKER, TECH, SETUP):
        require(declared[name] == sha(build / name), f"Packaging altered {name}")
    with ZipFile(out / TECH) as z:
        require(z.testzip() is None and any(p.endswith(".docx") for p in z.namelist()), "Technical dossier missing")
    base["check_pe"]((build / "desktop-win-x64/AdminCore.Desktop.exe").read_bytes())
    print("PASS native server, verified installer, portable Desktop, Docker kit, technical materials and Git kit", commit)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("commit")
    parser.add_argument("--release", type=Path, default=Path("artifacts/release-2.1.0"))
    parser.add_argument("--build", type=Path, default=Path("artifacts/final"))
    args = parser.parse_args()
    verify(args.release, args.build, args.commit)
