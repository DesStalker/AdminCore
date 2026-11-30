"""Verify a local RC.4 or RC.4.1 release against frozen builds and an exact Git commit.

python tests/rc4-release.py artifacts/release-2.1.0-rc.4 artifacts/rc4/frozen FULL_KIT_COMMIT
python tests/rc4-release.py artifacts/release-2.1.0-rc.4.1 artifacts/rc4.1 FULL_KIT_COMMIT --version 2.1.0-rc.4.1
Requires Python 3.11+, Git, and the Linux publish beside frozen/ (or --linux-publish).
No network access or extraction of release archives is required.
"""
import argparse
import gzip
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import stat
import struct
import subprocess
import tarfile
import tempfile
from zipfile import ZipFile


COLLECTOR = "AdminCore-PrinterCollector-2.1.0-win-x64.zip"
PACKAGE_VERSIONS = {
    "2.1.0-rc.4": ("1.4.0","1.0.0"),
    "2.1.0-rc.4.1": ("1.4.1","1.0.1"),
}
# SHA-256 of unchanged artifacts in the accepted RC.3.4 release.
LEGACY = {
    COLLECTOR:"9bbb797dd82cd4bffbca71c893404901889f41b11296b6463f2a706e3945ae6d",
    "Notes-1.2.1.acmod":"194ce8e90f413c5ced183a43db209fa8e5ff140ce73282ab54e4fa2e48d94a0d",
    "ReferenceFixture-1.1.0.acmod":"ab32043be643fa4200d54d849df4f21d370e38914e2356f9f2ec4cb4f6585d31",
}
UNCHANGED_SINCE_RC4 = {
    "Printers-2.4.0.acmod":"0bd1b01036323a3c8705b9f041e912f17dd05f5c12f0cc55d0b69d708e224f51",
    "ShellFixture-1.0.0.acmod":"7f306420359e6a845d8b4e4c75f70cfc9d3f7c9533372a5794a2921beb4fb8c8",
}
KIT_PATHS = ["README.md","deployment","docs","tests","qa/windows","src/AdminCore.Contracts/ReferenceProviders.md",
             "modules/Notes/README.md","modules/Tasks/README.md","modules/Printers/README.md",
             "modules/Printers/COLLECTOR-FIELD-GUIDE.md",
             *["modules/Printers/collector/"+name+".json" for name in ("fleet.local","fleet.oci","ipp.example","simulator.local","simulator.oci")]]
PRIVATE_NAME = re.compile(r"(?:credentials\.txt|\.env(?:\..*)?|id_(?:rsa|dsa|ecdsa|ed25519)|qa-vm\.json|"
                          r"qa-runner-answer\d*\.xml|(?:test-admin|(?:oci|local)-(?:admin|user|db|collector))\.xml|"
                          r".+\.credential\.xml|cluster\.sql|.+\.(?:key|agekey|age|pfx|p12|pem|dump|vhdx?|avhdx?|iso|vmrs|vmcx))",re.I)
SECRET = re.compile(rb"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----|AGE-SECRET-KEY-1[0-9A-Z]{38,}|"
                    rb"(?:gh[pousr]_[A-Za-z0-9]{35,}|github_pat_[A-Za-z0-9_]{50,})")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f,"sha256").hexdigest()


def tree(folder):
    require(folder.is_dir(), f"Missing build directory {folder}")
    return {f.relative_to(folder).as_posix():sha(f) for f in folder.rglob("*") if f.is_file()}


def identical(got, expected, title):
    diff = sorted(k for k in got.keys() | expected.keys() if got.get(k) != expected.get(k))
    require(not diff, f"{title} has missing, changed or extra entries: {', '.join(diff[:5])}")


def key(name):
    path = PurePosixPath(name)
    require(not path.is_absolute() and ".." not in path.parts and not re.search(r"[\\:\x00-\x1f]",name),"Unsafe member path")
    require(not any(part.casefold() in (".git",".ssh","backups") or PRIVATE_NAME.fullmatch(part) for part in path.parts),
            f"Private path in archive: {name}")
    require(not name.lower().endswith((".zip",".acmod",".tar",".tgz",".tar.gz",".7z",".rar")),
            f"Unexpected nested archive: {name}")
    return path.as_posix()


def digest(entry, stream):
    hasher = hashlib.sha256()
    tail = b""
    while chunk := stream.read(1<<20):
        require(not SECRET.search(tail+chunk),f"Private key or credential signature in {entry}")
        hasher.update(chunk)
        tail = chunk[-256:]
    return hasher.hexdigest()


def zipped(z):
    files, seen = {}, set()
    for info in z.infolist():
        path = key(info.filename)
        require(path.casefold() not in seen, f"Duplicate ZIP entry {path}")
        seen.add(path.casefold())
        require(not stat.S_ISLNK(info.external_attr >> 16),f"Symlink ZIP entry {path}")
        if not info.is_dir():
            with z.open(info) as data:
                files[path] = digest(path,data)  # reading to EOF checks the member's CRC
    return files


def verify_server(filename, linux, frozen):
    observed, seen = {}, set()
    with gzip.open(filename,"rb") as gz:
        with tarfile.open(fileobj=gz,mode="r|") as tar:
            for item in tar:
                path = key(item.name)
                require(path.casefold() not in seen,f"Duplicate TAR path {path}")
                seen.add(path.casefold())
                if item.isdir():
                    continue
                require(item.isfile(),f"Unexpected TAR member {path}")
                with tar.extractfile(item) as data:
                    observed[path] = digest(path,data)
        while gz.read(1<<20):
            pass  # also verify the gzip trailer
    identical(observed,tree(linux),"Linux publish")
    web = {k.removeprefix("wwwroot/"):v for k,v in observed.items() if k.startswith("wwwroot/")}
    identical(web,tree(frozen/"local"/"wwwroot"),"Frozen Web assets")
    require(all(name in web for name in ("index.html","app.js","shell-extensions.js")), "Incomplete Web shell")
    for dll in ("AdminCore.Kernel.dll","AdminCore.Contracts.dll"):
        require(observed[dll] == sha(frozen/"local"/dll),f"Frozen {dll} differs")
    binary = (linux/"AdminCore.Server").read_bytes()[:64]
    require(binary[:6] == b"\x7fELF\x02\x01" and struct.unpack_from("<H",binary,18)[0]==62,"Expected linux-x64 ELF")


def check_pe(data):
    require(data[:2]==b"MZ","Missing Windows executable header")
    pe = struct.unpack_from("<I",data,0x3c)[0]
    require(data[pe:pe+6]==b"PE\x00\x00\x64\x86","Expected win-x64 executable")


def verify_module(z, files, name, identity):
    manifest=json.loads(z.read("manifest.json"))
    require((manifest["id"],manifest["version"]) == identity,f"Wrong identity in {name}")
    for field, ext in (("backend",".dll"),("desktop",".dll"),("web",".js"),("database",".sql")):
        path=manifest[field]
        require(path.endswith(ext) and path in files and z.getinfo(path).file_size>0,f"Missing {field} in {name}")
    for path in manifest.get("upgrades",{}).values():
        require(path.endswith(".sql") and path in files and z.getinfo(path).file_size>0,f"Missing migration in {name}")


def verify_kit(z, entries, commit):
    require(z.comment.decode("ascii")==commit,"Deployment kit Git commit mismatch")
    # Use the release packager's export scope so a silently omitted tracked file fails verification.
    with tempfile.TemporaryDirectory(prefix="admincore-release-") as folder:
        path=Path(folder)/"reference.zip"
        repo=Path(__file__).resolve().parents[1]
        subprocess.run(["git","-C",str(repo),"-c","core.autocrlf=true","archive","--format=zip","-o",str(path),commit,"--",*KIT_PATHS],check=True)
        with ZipFile(path) as reference:
            identical(entries,zipped(reference),"Deployment kit vs Git export")


def verify(out, frozen, linux, commit, version):
    require(re.fullmatch(r"[0-9a-f]{40}",commit),"Supply the exact 40-character Git commit")
    server = f"AdminCore-Server-{version}-linux-x64.tar.gz"
    desktop = f"AdminCore-Desktop-{version}-win-x64.zip"
    kit = f"AdminCore-Deployment-{version}.zip"
    tasks, inbox = PACKAGE_VERSIONS[version]
    modules = {
        "Notes-1.2.1.acmod": ("notes","1.2.1"), f"Tasks-{tasks}.acmod": ("tasks",tasks),
        "Printers-2.4.0.acmod": ("printers","2.4.0"), f"Notifications-{inbox}.acmod": ("notifications",inbox),
        "ReferenceFixture-1.1.0.acmod": ("reference-fixture","1.1.0"), "ShellFixture-1.0.0.acmod": ("shell-fixture","1.0.0"),
    }
    unchanged = LEGACY if version == "2.1.0-rc.4" else LEGACY | UNCHANGED_SINCE_RC4
    names = {server,desktop,kit,COLLECTOR,*modules}
    require({p.name for p in out.iterdir()}==names|{"SHA256SUMS.txt"},"Unexpected release inventory")
    declared={}
    for line in (out/"SHA256SUMS.txt").read_text(encoding="utf-8-sig").splitlines():
        match=re.fullmatch(r"([0-9a-fA-F]{64})\s+\*?([A-Za-z0-9._-]+)",line)
        require(match and match[2] not in declared,"Invalid or duplicate SHA-256 entry")
        declared[match[2]]=match[1].lower()
    identical(declared,{name:sha(out/name) for name in names},"SHA256SUMS")
    for name, expected in unchanged.items():
        require(declared[name]==expected,f"Changed previously accepted asset {name}")
    verify_server(out/server,linux,frozen)
    print("PASS Linux publish, frozen Kernel and Web assets")
    for name in sorted(names-{server}):
        with ZipFile(out/name) as z:
            files=zipped(z)
            if name in modules:
                verify_module(z,files,name,modules[name])
                if name not in unchanged:
                    require(declared[name]==sha(frozen/"modules"/name),f"Frozen package mismatch: {name}")
            elif name==desktop:
                identical(files,tree(frozen/"desktop-win-x64"),"Frozen self-contained Desktop")
                exe=next(member for member in z.infolist() if key(member.filename)=="AdminCore.Desktop.exe")
                check_pe(z.read(exe))
            elif name==COLLECTOR:
                for exe in ("AdminCore.PrinterCollector.exe","AdminCore.PrinterSimulator.exe"):
                    check_pe(z.read(exe))
            else:
                verify_kit(z,files,commit)
            print(f"PASS {name} ({len(files)} files)")
    print(f"PASS {len(names)} archive checksums, six manifests, private-file and credential-signature checks, kit {commit}")


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("release",type=Path)
    p.add_argument("frozen",type=Path)
    p.add_argument("commit")
    p.add_argument("--linux-publish",type=Path)
    p.add_argument("--version", choices=PACKAGE_VERSIONS, default="2.1.0-rc.4")
    a=p.parse_args()
    linux = a.frozen.parent/"server-linux-x64" if a.version == "2.1.0-rc.4" else a.frozen/"server-linux-x64"
    verify(a.release,a.frozen,a.linux_publish or linux,a.commit,a.version)
