"""Check fresh installation and an actual two-server RC.4 -> RC.4.1 migration on disposable PostgreSQL."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from importlib.util import module_from_spec, spec_from_file_location
import io
import json
from pathlib import Path
import secrets
import tempfile
import urllib.request
from zipfile import ZipFile

spec = spec_from_file_location("rc4_lab", Path(__file__).with_name("rc4-events-api.py"))
helper = module_from_spec(spec)
spec.loader.exec_module(helper)
right = "notifications.view"


def fixture(directory, permission, fail_migration=False):
    output = io.BytesIO()
    with ZipFile(directory/"ShellFixture-1.0.0.acmod") as source, ZipFile(output,"w") as target:
        manifest = json.loads(source.read("manifest.json"))
        manifest["initialPermissions"] = [permission]
        for entry in source.infolist():
            data = source.read(entry)
            if entry.filename == "manifest.json":
                data = json.dumps(manifest).encode()
            elif entry.filename == manifest["database"] and fail_migration:
                data = b"SELECT 1/0;"
            target.writestr(entry, data)
    return output.getvalue()


def exercise(lab, new_server, new_packages, migrate):
    api = lab.api
    admin = lab.login("qaadmin", lab.admin_password)
    token = {}

    def account(name, permissions=(), **extra):
        pw = secrets.token_urlsafe(22)
        api("POST", "/api/admin/users", admin,
            dict(username=name, password=pw, permissions=list(permissions), **extra), status=201)
        token[name] = lab.login(name, pw)

    def user(name):
        return next(a for a in api("GET", "/api/admin/users", admin) if a["username"] == name)

    def edit(name, **fields):
        return api("PUT", "/api/admin/users/"+name, admin, fields)

    def bell(name):
        return any(m["id"] == "notifications" and m["shellExtensions"]
                   for m in api("GET", "/api/modules", token[name]))

    def decide(name, grant, caller=None, status=200):
        return api("POST","/api/admin/modules/notifications/initial-permissions/decide", caller or admin,
                   dict(username=name, permission=right, grant=grant), status=status)

    core_group = api("POST","/api/admin/groups", admin,
                     dict(name="Source readers",color="#800020",permissions=["tasks.view"]),status=201)
    account("demo", ["notes.use"], groupIds=[core_group["id"]])
    account("removed")
    account("never")
    account("already", [right])
    if migrate:
        lab.install(admin, "Notifications")
        edit("removed", permissions=[right])
        edit("removed", permissions=[])
        assert not bell("removed") and not bell("demo") and bell("already")
        lab.shutdown()
        lab.server = new_server
        lab.packages = new_packages
        lab.launch()
        pack = (new_packages/"Notifications-1.0.1.acmod").read_bytes()
        upgraded = api("PUT","/api/admin/modules/notifications/package",admin, pack,version="1.0.0")
        assert upgraded["available"] and upgraded["version"]=="1.0.1"
        helper.check(not bell("demo") and not bell("never") and not bell("removed") and bell("already"),
                     "absent legacy direct grants stayed absent including an actual RC.4 revocation")
        decide("demo", True, caller=token["demo"], status=403)
        assert decide("demo", True)["applied"] and bell("demo")
        assert decide("removed", False)["applied"] and not decide("removed", True)["applied"]
        helper.check(not decide("demo", True)["applied"] and not bell("removed") and not bell("never"),
                     "named administrative decisions are once-only; nonadministrator denied")
    else:
        with ThreadPoolExecutor(max_workers=2) as pool:
            pending = pool.submit(account, "racing")
            lab.install(admin, "Notifications")
            pending.result()
        helper.check(bell("demo") and bell("racing") and all(bell(n) for n in ("removed","never","already")),
                     "fresh install granted existing active accounts including concurrent creation")

    demo = user("demo")
    assert set(demo["permissions"]) == {"notes.use",right}
    assert demo["groupIds"] == [core_group["id"]] and set(demo["effectivePermissions"]) == {"notes.use",right,"tasks.view"}
    helper.check(True, "unrelated direct rights and inherited membership are preserved")
    account("new-user")
    assert user("new-user")["permissions"] == [right] and bell("new-user")
    helper.check(not api("POST","/api/modules/notifications/actions/list",token["new-user"],{},version="1.0.1")["items"],
                 "new user receives only base inbox access and an empty private history")
    edit("demo", permissions=["notes.use"])
    api("PUT","/api/admin/modules/notifications/enabled",admin,dict(enabled=False))
    account("while-disabled")
    assert not bell("new-user") and not bell("while-disabled")
    api("PUT","/api/admin/modules/notifications/enabled",admin,dict(enabled=True))
    lab.shutdown()
    lab.launch()
    helper.check(bell("new-user") and bell("while-disabled") and not bell("demo") and not decide("demo", True)["applied"],
                 "revocation survives toggle, restart and migration replay")
    req = urllib.request.Request("http://127.0.0.1:"+lab.http+"/api/admin/modules/notifications", method="DELETE",
        headers={"X-AdminCore-Api":"2","Authorization":"Bearer "+admin,"X-Confirm-Module":"notifications",
                 "X-AdminCore-Module-Version":"1.0.1"})
    with urllib.request.urlopen(req) as response:
        assert response.status == 204
    account("between-installs")
    assert not bell("new-user") and user("between-installs")["permissions"] == []
    lab.install(admin,"Notifications")
    helper.check(bell("between-installs") and not bell("demo") and (not migrate or not bell("removed")),
                 "uninstall removes extensions; reinstall covers new accounts and preserves former decisions")
    if not migrate:
        base = "shell-fixture.view"
        api("POST","/api/admin/modules/import",admin,fixture(new_packages,right),status=400)
        api("POST","/api/admin/modules/import",admin,fixture(new_packages,base,fail_migration=True),status=422)
        helper.check(base not in user("demo")["permissions"], "an invalid declaration or failed installation publishes no grant")
        api("POST","/api/admin/modules/import",admin,fixture(new_packages,base))
        helper.check(base in user("demo")["permissions"] and not bell("demo"),
                     "a second independent package grants only its own declared default")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("old",type=Path, help="RC.4 directory containing local/ and modules/")
    parser.add_argument("new",type=Path, help="RC.4.1 directory containing local/ and modules/")
    args = parser.parse_args()
    for migrate in (False, True):
        before = (args.old if migrate else args.new).resolve()
        after = args.new.resolve()
        with tempfile.TemporaryDirectory(prefix="AdminCore-grants-") as tmp:
            lab = helper.Lab(before/"local",before/"modules",tmp)
            try:
                lab.start()
                exercise(lab,after/"local",after/"modules",migrate)
            finally:
                lab.close()
