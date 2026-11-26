"""Compare RC1 and RC2 snapshots without writing private profile or ticket text to disk."""
import argparse
import configparser
import hashlib
import json
import zipfile
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import Request, urlopen


def digest(value):
    return hashlib.sha256(json.dumps(value,sort_keys=True,ensure_ascii=False).encode()).hexdigest()


def snapshot(origin, verify_assets, publish):
    credentials=configparser.ConfigParser(interpolation=None)
    credentials.read_string("[connection]\n"+Path("credentials.txt").read_text(encoding="utf-8-sig"))
    assert urlsplit(origin).hostname in ("localhost","127.0.0.1","::1") or origin==credentials["connection"]["server"].rstrip("/")
    token=None
    def call(path,data=None,version=None,raw=False,contract="2"):
        headers={"X-AdminCore-Api":"2","X-AdminCore-Desktop-Contract":contract}
        if token: headers["Authorization"]="Bearer "+token
        if version: headers["X-AdminCore-Module-Version"]=version
        if data is not None: headers["Content-Type"]="application/json"
        with urlopen(Request(origin+path,data=json.dumps(data).encode() if data is not None else None,headers=headers),timeout=20) as response:
            body=response.read()
            return body if raw else (json.loads(body) if body else None)
    result={}
    for role in ("demo","operator"):
        auth=credentials[role]
        token=call("/api/auth/login",{"username":auth["login"],"password":auth["password"]})["token"]
        try:
            beat=call("/api/heartbeat")
            assert beat["profile"]["username"]==auth["login"]
            if role!="operator": continue
            versions={m["id"]:m["version"] for m in beat["modules"]}
            def action(mod,op,args):
                return call(f"/api/modules/{mod}/actions/{op}",args,versions[mod])
            users=call("/api/admin/users")
            for u in users:
                original={k:u[k] for k in ("username","active","isAdmin","displayName","workplace","contact","notes","permissions","revision")}
                original["permissions"]=sorted(original["permissions"])
                result["account/"+u["username"]]=digest(original)
            for note in action("notes","list",{}):
                result["note/"+str(note["id"])]=digest(note)
            params={}
            while True:
                batch=action("tasks","list",params)
                for item in batch["items"]:
                    detail=action("tasks","get",{"id":item["id"]})
                    ticket=detail["ticket"]
                    if "printer" in ticket:
                        p=ticket.pop("printer")
                        ticket["references"]=[{"moduleId":"printers","entityType":"printer","entityId":p["id"],
                            "displayName":p["name"],"subtitle":p.get("location") or None,"typeName":"Принтер"}] if p else []
                    result["ticket/"+str(item["id"])]=digest(detail)
                if not batch.get("nextBeforeId"): break
                params={"beforeId":batch["nextBeforeId"]}
            for printer in action("printers","list",{}):
                result["printer/"+printer["id"]]=digest({k:printer.get(k) for k in ("id","name","location","source","administrativeState")})
            if verify_assets:
                assert (publish/"wwwroot/index.html").is_file(), "Missing published web shell"
                for mod in ("tasks","printers","notes"):
                    m=next(m for m in beat["modules"] if m["id"]==mod)
                    with zipfile.ZipFile(Path("artifacts/rc2/modules")/f"{mod.capitalize()}-{versions[mod]}.acmod") as z:
                        manifest=json.loads(z.read("manifest.json"))
                        assert manifest["name"]==m["name"]
                        for kind in ("web","desktop"):
                            url=f"/api/modules/{mod}/assets/{kind}"
                            assert call(url,version=versions[mod],raw=True)==z.read(manifest[kind])
                        try: call(url,version=versions[mod],raw=True,contract="1")
                        except HTTPError as e: assert e.code==426
                        else: raise AssertionError("RC1 desktop contract should require update")
                for p in (publish/"wwwroot").rglob("*"):
                    if p.is_file() and p.suffix in (".js",".html",".css",".woff2"):
                        name=p.relative_to(publish/"wwwroot").as_posix()
                        assert call("/"+name,raw=True)==p.read_bytes(), name
        finally:
            call("/api/auth/logout",{}); token=None
    return result


if __name__=="__main__":
    p=argparse.ArgumentParser()
    p.add_argument("origin");p.add_argument("checkpoint",type=Path)
    p.add_argument("--verify",action="store_true")
    p.add_argument("--server-publish",type=Path,default=Path("artifacts/rc2/server-linux-x64"))
    args=p.parse_args()
    observed=snapshot(args.origin.rstrip("/"),args.verify,args.server_publish)
    if args.verify:
        prior=json.loads(args.checkpoint.read_text())
        for key,value in prior.items():
            assert observed.get(key)==value, "Migration mismatch: "+key
        print("Preserved all baseline records; verified new Web/Desktop components, native version guard and both logins.")
    else:
        args.checkpoint.write_text(json.dumps(observed))
    print({kind:sum(key.startswith(kind+"/") for key in observed) for kind in ("ticket","note","printer","account")})
