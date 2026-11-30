"""Read-only release smoke. Compare served components with the release and check the contract-2 upgrade notice."""
import argparse
import configparser
import json
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import Request, urlopen
from zipfile import ZipFile


def check(origin, directory, publish):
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
            assert beat["profile"]["username"] == cfg[role]["login"] and beat["serverVersion"] == "2.1.8"
            if role == "demo": continue
            catalog = {m["id"]:m for m in beat["modules"]}
            for folder in ("Notes","Printers","Tasks","Notifications"):
                key = folder.lower()
                m = catalog[key]
                assert m["available"] and m["enabled"]
                with ZipFile(directory / (folder+"-"+m["version"]+".acmod")) as z:
                    manifest = json.loads(z.read("manifest.json"))
                    assert manifest["version"] == m["version"] and manifest["id"] == key
                    for kind in ("web","desktop"):
                        path = "/api/modules/"+key+"/assets/"+kind
                        assert request(path,version=m["version"]) == z.read(manifest[kind]), (key,kind)
                    if m["desktopContract"] > 1:
                        try: request(path,version=m["version"],contract=m["desktopContract"]-1)
                        except HTTPError as e: assert e.code == 426
                        else: raise AssertionError("Obsolete native host received incompatible DLL")
            inbox = catalog["notifications"]
            assert not inbox["showInMenu"] and {e["slot"] for e in inbox["shellExtensions"]} == {"toolbar","workspace","profile"}
            assert isinstance(json.loads(request("/api/modules/notifications/actions/list",{},inbox["version"]))["unread"],int)
            print("Enabled module versions:", ", ".join(k+" "+catalog[k]["version"] for k in ("notes","printers","tasks","notifications")))
        finally:
            request("/api/auth/logout",{})
            token = None
    files = [p for p in publish.rglob("*") if p.is_file() and p.suffix in (".js",".css",".html",".woff2",".svg")]
    assert files
    for file in files:
        assert request("/"+file.relative_to(publish).as_posix()) == file.read_bytes(), file.name
    print("PASS health, both accounts, eight module components, inbox, contract guards and", len(files), "published Web assets.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("origin")
    parser.add_argument("--packages",type=Path,default=Path("artifacts/rc4.1/modules"))
    parser.add_argument("--wwwroot",type=Path,default=Path("artifacts/rc4.1/server-linux-x64/wwwroot"))
    a=parser.parse_args()
    check(a.origin.rstrip("/"),a.packages,a.wwwroot)
