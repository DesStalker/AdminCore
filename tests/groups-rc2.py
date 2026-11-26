"""Exercise effective permissions on a disposable local restore with all three modules."""
import argparse
import configparser
import json
import secrets
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import Request, urlopen


def run(origin, credential_file):
    assert urlsplit(origin).hostname in ("localhost", "127.0.0.1", "::1")
    config = configparser.ConfigParser(interpolation=None)
    config.read_string("[connection]\n" + Path(credential_file).read_text(encoding="utf-8-sig"))

    def api(method, path, token=None, data=None, expected=200, headers=None):
        hdr = {"X-AdminCore-Api": "2", **(headers or {})}
        if token:
            hdr["Authorization"] = "Bearer " + token
        if data is not None:
            hdr["Content-Type"] = "application/json"
        req = Request(origin + "/api" + path, headers=hdr, method=method,
                      data=json.dumps(data).encode() if data is not None else None)
        try:
            response = urlopen(req, timeout=25)
        except HTTPError as error:
            response = error
        with response:
            body = response.read()
            assert response.status == expected, (method, path, response.status, expected)
            if response.headers.get_content_type() == "application/json" and body:
                return json.loads(body)

    login = lambda u, p: api("POST", "/auth/login", data={"username": u, "password": p})["token"]
    admin = login(config["operator"]["login"], config["operator"]["password"])
    versions = {m["id"]: m["version"] for m in api("GET", "/admin/modules", admin)}
    suffix = secrets.token_hex(4)
    name = "groups-" + suffix
    password = secrets.token_urlsafe(25)
    group_api = "/admin/groups"
    def group(title, grants):
        return api("POST",group_api,admin,{"name":title+" "+suffix,"color":"#327059","permissions":grants},201)
    def mutate(**fields):
        return api("PUT","/admin/users/"+name,admin,fields)
    def delete(g):
        api("DELETE", group_api+"/"+g["id"], admin, expected=204, headers={
            "X-Confirm-Group":g["id"],"X-Group-Revision":str(g["revision"])})

    view = group("Каталог", ["tasks.view", "printers.view"])
    manage = group("Обробка", ["tasks.manage"])
    api("POST","/admin/users",admin,{"username":name,"password":password},201)
    user = login(name, password)
    modules = lambda: {m["id"] for m in api("GET","/modules",user)}
    effective = lambda: set(api("GET","/heartbeat",user)["profile"]["permissions"])
    assert modules() == set()
    api("GET",group_api,user,expected=403)
    api("PUT",group_api+"/"+view["id"],user,view,403)
    tasks_headers = {"X-AdminCore-Module-Version":versions["tasks"]}
    def staff(token,expected=200):
        return api("POST","/modules/tasks/actions/staff",token,{},expected,tasks_headers)
    staff(user,403)
    mutate(permissions=["notes.use"],groupIds=[view["id"]])
    assert modules() == {"notes","tasks","printers"} and effective()=={"tasks.view","printers.view","notes.use"}
    staff(user,403)
    result=mutate(groupIds=[view["id"],manage["id"]])
    assert result["permissions"]==["notes.use"] and set(result["effectivePermissions"])==effective()
    assert {g["name"] for g in result["groups"]}=={view["name"],manage["name"]}
    assert name in [x["username"] for x in staff(user)]
    print("Zero, one and two groups, individual grants, actor and eligible staff verified.")
    api("GET","/modules/tasks/assets/web",user,headers=tasks_headers)
    api("POST","/broker/printers/printers.search",user,{},headers={"X-AdminCore-Module-Version":versions["printers"]})
    original = view
    view=api("PUT",group_api+"/"+view["id"],admin,{**view,"permissions":["tasks.view"]})
    api("PUT",group_api+"/"+view["id"],admin,original,409)
    assert modules()=={"tasks","notes"} and "printers.view" not in effective()
    api("GET","/modules/printers/assets/web",user,expected=403,headers={"X-AdminCore-Module-Version":versions["printers"]})
    api("POST","/broker/printers/printers.search",user,{},403,{"X-AdminCore-Module-Version":versions["printers"]})
    api("DELETE",group_api+"/"+view["id"],admin,expected=400)
    mutate(groupIds=[manage["id"]])
    assert modules()=={"notes"} and effective()=={"tasks.manage","notes.use"}
    staff(user,403)
    assert name not in [x["username"] for x in staff(admin)]
    mutate(groupIds=[view["id"],manage["id"]])
    delete(manage)
    assert modules()=={"notes","tasks"} and "tasks.manage" not in effective()
    staff(user,403)
    # A retired group in a stale form must not partially change this user's grants.
    api("PUT","/admin/users/"+name,admin,{"permissions":[],"groupIds":[manage["id"]]},409)
    assert effective()=={"notes.use","tasks.view"}
    mutate(active=False); api("GET","/heartbeat",user,expected=401)
    delete(view)
    api("POST","/auth/logout",admin,expected=204)
    print("Group update, optimistic conflict, disabled paths, membership removal, confirmed deletion and rollback verified.")


if __name__ == "__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("origin")
    parser.add_argument("--credentials",default="credentials.txt")
    args=parser.parse_args()
    run(args.origin.rstrip("/"),args.credentials)
