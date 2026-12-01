"""Read-only release smoke. Compare served components with the release and check the contract-2 upgrade notice."""
import argparse
import configparser
import hashlib
import json
from pathlib import Path
import re
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import Request, urlopen
from zipfile import ZipFile


VERSIONS = {"notes":"1.2.1", "printers":"2.4.0", "tasks":"1.4.1", "notifications":"1.0.1"}


def verified_package(directory, folder):
    module = folder.lower()
    version = VERSIONS[module]
    path = directory / f"{folder}-{version}.acmod"
    evidence = Path(__file__).resolve().parents[1] / "docs/evidence/rc4.1"
    if module == "notifications":
        proof = json.loads((evidence / "web/package.json").read_text(encoding="utf-8"))
        assert (proof["module"],proof["version"]) == (module,version)
        assert hashlib.sha256(path.read_bytes()).hexdigest() == proof["packageSha256"], f"Package differs from QA: {path.name}"
        with ZipFile(path) as package:
            manifest = json.loads(package.read("manifest.json"))
            for client in ("web","desktop"):
                assert hashlib.sha256(package.read(manifest[client])).hexdigest() == proof["servedBytes"][client]
    elif module == "tasks":
        match = re.search(rf"(?m)^{folder} {re.escape(version)} SHA256\s+([0-9a-f]{{64}})$",
                          (evidence / "events.txt").read_text(encoding="utf-8"))
        assert match and hashlib.sha256(path.read_bytes()).hexdigest() == match[1], f"Package differs from QA: {path.name}"
    return path


def check(origin, directory, publish, server_version="2.1.8"):
    cfg = configparser.ConfigParser(interpolation=None)
    cfg.read_string("[connection]\n"+Path("credentials.txt").read_text(encoding="utf-8-sig"))
    assert origin == cfg["connection"]["server"].rstrip("/") or urlsplit(origin).hostname in ("localhost","127.0.0.1","::1")
    token = None
    def request(path, body=None, version=None, contract=5):
        h = {"X-AdminCore-Api":"2","X-AdminCore-Desktop-Contract":str(contract)}
        if token: h["Authorization"] = "Bearer " + token
        if version: h["X-AdminCore-Module-Version"] = version
        if body is not None: h["Content-Type"] = "application/json"
        with urlopen(Request(origin+path,data=json.dumps(body).encode() if body is not None else None,headers=h), timeout=20) as r:
            return r.read()

    assert json.loads(request("/healthz"))["status"] == "ok"
    for role in ("demo","operator"):
        token = json.loads(request("/api/auth/login",{"username":cfg[role]["login"],"password":cfg[role]["password"]}))["token"]
        try:
            beat = json.loads(request("/api/heartbeat"))
            assert beat["profile"]["username"] == cfg[role]["login"] and beat["serverVersion"] == server_version
            catalog = {m["id"]:m for m in beat["modules"]}
            inbox = catalog["notifications"]
            assert inbox["version"] == VERSIONS["notifications"] and inbox["available"] and inbox["enabled"]
            assert not inbox["showInMenu"] and {e["slot"] for e in inbox["shellExtensions"]} == {"toolbar","workspace","profile"}
            bell, = [e for e in inbox["shellExtensions"] if e["id"] == "notifications.bell"]
            assert (bell["slot"],bell["presentation"],bell["permission"]) == ("toolbar","popover","notifications.view")
            unread = json.loads(request("/api/modules/notifications/actions/list",{"filter":"unread","limit":100},inbox["version"]))
            assert type(unread["unread"]) is int and unread["total"] == unread["unread"] >= len(unread["items"])
            assert all(not item["read"] and item["sourceIcon"] and item["sourceName"] for item in unread["items"])
            if role == "demo":
                assert not beat["profile"]["isAdmin"] and "notifications.view" in beat["profile"]["permissions"]
                continue
            assert set(catalog) == set(VERSIONS)
            for folder in ("Notes","Printers","Tasks","Notifications"):
                key = folder.lower()
                m = catalog[key]
                assert m["available"] and m["enabled"]
                with ZipFile(verified_package(directory,folder)) as z:
                    manifest = json.loads(z.read("manifest.json"))
                    assert manifest["version"] == m["version"] == VERSIONS[key] and manifest["id"] == key
                    assert hashlib.sha256(z.read(manifest["desktop"])).hexdigest() == m["desktopSha256"]
                    if key == "tasks":
                        event, = [e for e in manifest["eventTypes"] if e["id"] == "created_unassigned"]
                        assert (event["audience"],event["permission"],event["recipientSelection"]) == ("personal","tasks.manage","eligible")
                    if key == "notifications":
                        assert manifest["shellExtensions"] == inbox["shellExtensions"] and manifest["initialPermissions"] == ["notifications.view"]
                    for kind in ("web","desktop"):
                        path = "/api/modules/"+key+"/assets/"+kind
                        assert request(path,version=m["version"]) == z.read(manifest[kind]), (key,kind)
                    if m["desktopContract"] > 1:
                        try: request(path,version=m["version"],contract=m["desktopContract"]-1)
                        except HTTPError as e: assert e.code == 426
                        else: raise AssertionError("Obsolete native host received incompatible DLL")
            settings = json.loads(request("/api/modules/notifications/actions/settings",{},inbox["version"]))
            assert any(c["source"]=="tasks" and c["kind"]=="created_unassigned" for c in settings["categories"])
            print("Enabled module versions:", ", ".join(k+" "+catalog[k]["version"] for k in ("notes","printers","tasks","notifications")))
        finally:
            request("/api/auth/logout",{})
            token = None
    files = [p for p in publish.rglob("*") if p.is_file() and p.suffix in (".js",".css",".html",".woff2",".svg")]
    assert files
    for file in files:
        assert request("/"+file.relative_to(publish).as_posix()) == file.read_bytes(), file.name
    print("PASS health, both accounts, authorized demo bell and unread feed, package digests/metadata, eight module components, contract guards and", len(files), "published Web assets.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("origin")
    parser.add_argument("--server-version", default="2.1.8")
    parser.add_argument("--packages",type=Path,default=Path("artifacts/rc4.1/modules"))
    parser.add_argument("--wwwroot",type=Path,default=Path("artifacts/rc4.1/server-linux-x64/wwwroot"))
    a=parser.parse_args()
    check(a.origin.rstrip("/"),a.packages,a.wwwroot,a.server_version)
