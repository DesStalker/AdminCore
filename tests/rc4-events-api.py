"""Windows/WSL integration test. Creates and removes its own PostgreSQL cluster.

python tests/rc4-events-api.py artifacts/rc4/local artifacts/rc4/modules
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request


def check(value, description):
    if not value:
        raise AssertionError(description)
    print("PASS", description, flush=True)


def until(fn, timeout=35):
    stop = time.monotonic() + timeout
    while time.monotonic() < stop:
        result = fn()
        if result:
            return result
        time.sleep(.4)
    raise TimeoutError("timed out waiting for " + fn.__name__)


def wsl(user, *args, data=None):
    run = subprocess.run(["wsl", "-d", "Ubuntu", "-u", user, "--exec", *args], input=data,
                         capture_output=True, encoding="utf-8", timeout=70)
    if run.returncode:
        # SQL and account bootstrap may use temporary secrets on standard input.
        raise RuntimeError(f"WSL {args[0]} returned {run.returncode}")
    return run.stdout.strip()


def port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return str(sock.getsockname()[1])


class Lab:
    def __init__(self, server, packages, directory):
        self.server = server.resolve()
        self.packages = packages.resolve()
        self.cluster = "ac_rc4_evt_" + secrets.token_hex(4)
        self.pg, self.http = port(), port()
        self.directory = Path(directory)
        self.version = wsl("root", "pg_lsclusters", "--no-header").split()[0]
        self.secret = secrets.token_hex(28)
        self.admin_password = secrets.token_urlsafe(24)
        self.versions = {}
        self.proc = None
        self.log = None
        self.created = False

    def sql(self, database, text):
        return wsl("postgres", "psql", "-XqAt", "-v", "ON_ERROR_STOP=1", "-p", self.pg, "-d", database, data=text)

    def start(self):
        wsl("root", "pg_createcluster", self.version, self.cluster, "-p", self.pg, "--start")
        self.created = True
        self.sql("postgres", Path("deployment/db/setup.sql").read_text(encoding="utf-8"))
        self.sql("postgres", f"ALTER ROLE admincore PASSWORD '{self.secret}'; ALTER ROLE admincore_provisioner PASSWORD '{self.secret}';")
        self.env = dict(os.environ, AdminCore__CoreConnection=self.connection("admincore", "admincore"),
                        AdminCore__ProvisionerConnection=self.connection("postgres", "admincore_provisioner"),
                        AdminCore__ModuleRoot=str(self.directory / "modules"),
                        ASPNETCORE_URLS="http://127.0.0.1:" + self.http)
        cmd = ["dotnet", str(self.server / "AdminCore.Server.dll")]
        subprocess.run([*cmd, "create-admin", "qaadmin"], input=self.admin_password + "\n",
                       encoding="utf8", env=self.env, cwd=self.server, check=True, capture_output=True)
        self.log = (self.directory / "server.log").open("ab")
        self.launch()

    def connection(self, db, role):
        return f"Host=127.0.0.1;Port={self.pg};Database={db};Username={role};Password={self.secret}"

    def launch(self):
        self.proc = subprocess.Popen(["dotnet",str(self.server / "AdminCore.Server.dll")], cwd=self.server,
                                     env=self.env, stdout=self.log, stderr=self.log, creationflags=subprocess.CREATE_NO_WINDOW)
        def ready():
            if self.proc.poll() is not None:
                raise RuntimeError("Server stopped before startup")
            try:
                return self.api("GET", "/healthz")["status"] == "ok"
            except urllib.error.URLError:
                return False
        until(ready)

    def shutdown(self):
        if self.proc and self.proc.poll() is None:
            self.proc.terminate()
            self.proc.wait(timeout=15)

    def close(self):
        self.shutdown()
        if self.log:
            self.log.close()
        if self.created:
            wsl("root", "pg_dropcluster", "--stop", self.version, self.cluster)

    def api(self, method, path, token=None, body=None, version=None, status=200):
        headers = {"X-AdminCore-Api":"2"}
        if token:
            headers["Authorization"] = "Bearer " + token
        if version:
            headers["X-AdminCore-Module-Version"] = version
        if isinstance(body, bytes):
            headers["Content-Type"] = "application/zip"
        elif body is not None:
            headers["Content-Type"] = "application/json"
            body = json.dumps(body, ensure_ascii=False).encode()
        req = urllib.request.Request("http://127.0.0.1:"+self.http+path,body,headers,method=method)
        try:
            response = urllib.request.urlopen(req, timeout=20)
        except urllib.error.HTTPError as error:
            response = error
        with response:
            raw = response.read()
            if response.status != status:
                raise AssertionError(f"{method} {path}: HTTP {response.status} != {status}; {raw[:240].decode()}")
        return json.loads(raw) if raw else None

    def login(self, user, password):
        return self.api("POST","/api/auth/login",body=dict(username=user,password=password))["token"]

    def install(self, admin, prefix):
        filename, = self.packages.glob(prefix+"-*.acmod")
        result = self.api("POST","/api/admin/modules/import",admin,filename.read_bytes())
        self.versions[result["id"]] = result["version"]
        return result

    def action(self, token, module, op, body=None, status=200):
        return self.api("POST",f"/api/modules/{module}/actions/{op}",token,
                        {} if body is None else body,self.versions[module],status)

    def moddb(self, module):
        assert module in self.versions
        name = self.sql("admincore",f"SELECT 'acdb_'||replace(install_key::text,'-','') FROM ac_installations WHERE module_id='{module}'")
        assert name.startswith("acdb_") and len(name)==37
        return name


def exercise(lab):
    admin = lab.login("qaadmin",lab.admin_password)
    api, action = lab.api, lab.action
    heartbeat = lambda token: api("GET","/api/heartbeat",token)["modules"]
    def toggle(module, enabled):
        api("PUT",f"/api/admin/modules/{module}/enabled",admin,dict(enabled=enabled))
    def files():
        return {str(file.relative_to(lab.server)): hashlib.sha256(file.read_bytes()).hexdigest()
                for file in [lab.server/"AdminCore.Kernel.dll",*sorted((lab.server/"wwwroot").rglob("*.js"))]}
    before = files()
    check(not heartbeat(admin), "empty server catalog")
    lab.install(admin, "Tasks")
    lab.install(admin, "Printers")
    check(all(not m["shellExtensions"] for m in heartbeat(admin)), "existing sources operate without a sink")
    user_grants = ["tasks.create","tasks.view","printers.view","notifications.view"]
    mgr_grants = ["tasks.view","tasks.manage","printers.view","notifications.view"]
    def account(name, grants):
        password=secrets.token_urlsafe(22)
        api("POST","/api/admin/users",admin,dict(username=name,password=password,permissions=grants),status=201)
        return lab.login(name,password),password
    author,_ = account("author",user_grants)
    mgr,mgr_pw = account("worker",mgr_grants)
    outsider,_ = account("observer",["tasks.view","notifications.view"])
    task = lambda who, op, body=None, status=200: action(who,"tasks",op,body,status)
    notify = lambda who, op, body=None, status=200: action(who,"notifications",op,body,status)
    printer = lambda op, body: action(admin,"printers",op,body)
    inbox = lambda who, f="all": notify(who,"list",dict(filter=f))["items"]
    def create():
        return task(author,"create",dict(description="Integration test",priority="normal"))["id"]
    config = task(mgr,"assignment-settings")
    check(config["mode"]=="manual" and {p["username"] for p in config["staff"]}=={"worker","qaadmin"}, "scoped directory of eligible staff")
    task(author,"assignment-settings",status=403)
    manual = create()
    task(mgr,"set-assignment",dict(mode="fixed",assignee="worker",revision=config["revision"]))
    ticket = create()
    get = lambda id: task(author,"get",dict(id=id))
    check(get(manual)["ticket"]["assignee"] is None and get(ticket)["history"][-1]["kind"]=="auto_assignee",
          "nonadmin fixed assignment without a sink; existing ticket unchanged")
    tasks_db = lab.moddb("tasks")
    until(lambda: int(lab.sql(tasks_db,"SELECT coalesce(max(attempts),0) FROM ac_event_outbox"))>0)
    lab.sql(tasks_db,"""
        CREATE TABLE test_ack(count int NOT NULL); INSERT INTO test_ack VALUES(0);
        CREATE FUNCTION test_ack_delay() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN UPDATE test_ack SET count=count+1; RETURN NULL; END; $$;
        CREATE TRIGGER delay_ack BEFORE DELETE ON ac_event_outbox FOR EACH ROW
        WHEN (OLD.kind='assigned') EXECUTE FUNCTION test_ack_delay();
    """)
    # Trigger runs under the module role. It tracks dropped acks only for this disposable database.
    role=lab.sql(tasks_db,"SELECT pg_get_userbyid(relowner) FROM pg_class WHERE oid='ac_event_outbox'::regclass")
    assert role.startswith("acrole_") and role.isidentifier()
    lab.sql(tasks_db,f"GRANT SELECT,UPDATE ON test_ack TO {role}")
    manifest=lab.install(admin,"Notifications")
    check(not manifest["showInMenu"] and len(manifest["shellExtensions"])==3,"package registers three non-sidebar extensions")
    until(lambda: int(lab.sql(tasks_db,"SELECT count FROM test_ack"))>=2)
    delivered = [item for item in inbox(mgr) if item["objectId"] == str(ticket)]
    check(len(delivered)==1 and delivered[0]["kind"]=="assigned","retry delivered once after sink installation and repeated lost source acknowledgments")
    lab.sql(tasks_db,"DROP TRIGGER delay_ack ON ac_event_outbox")
    until(lambda: lab.sql(tasks_db,"SELECT count(*) FROM ac_event_outbox")=="0")
    assigned=delivered[0]
    check(not inbox(author) and not inbox(outsider),"actor and unrelated user isolated")
    notify(outsider,"read",dict(id=assigned["id"]),404)
    notify(outsider,"open",dict(id=assigned["id"]),404)
    check(notify(mgr,"open",dict(id=assigned["id"]))=={"moduleId":"tasks","context":{"objectId":str(ticket)}},"rechecked deep link")
    second=lab.login("worker",mgr_pw)
    check(next(item for item in inbox(second) if item["id"]==assigned["id"])["read"],
          "read state synchronized in an independent authenticated session")
    api("POST","/api/modules/notifications/actions/publish",author,{},lab.versions["notifications"],404)
    api("POST","/api/broker/notifications/publish",author,{},lab.versions["notifications"],404)
    settings=notify(author,"settings")
    check(settings["windowsMode"]=="personal-critical" and len(settings["categories"])==11,"default Windows policy and categories across both sources")
    check({c["source"] for c in notify(outsider,"settings")["categories"]}=={"tasks"},"category index honors source grants")
    notify(outsider,"save-settings",dict(categories=[dict(source="printers",kind="planned",enabled=True)]),400)
    baseline=notify(author,"poll")["cursor"]
    printer("register",dict(id="office",name="Office",source="simulator"))
    state=lambda new: printer("set-state",dict(id="office",state=new,reason="" if new=="in_service" else "QA"))
    state("planned_downtime")
    task(mgr,"comment",dict(id=ticket,revision=get(ticket)["ticket"]["revision"],text="Review"))
    state("unplanned_downtime")
    until(lambda:len(inbox(author))==3)
    def kinds(mode):
        notify(author,"save-settings",dict(windowsMode=mode))
        return {m["kind"] for m in notify(author,"poll",dict(after=baseline))["items"]}
    for mode,expected in {"personal-critical":{"unavailable","commented"},"personal":{"commented"},
                          "critical":{"unavailable"},"off":set(),"all":{"planned","unavailable","commented"}}.items():
        check(kinds(mode)==expected,"native poll applies "+mode)
    check({m["kind"] for m in inbox(author,"personal")}=={"commented"} and {m["kind"] for m in inbox(author,"critical")}=={"unavailable"},
          "personal audience distinguished from critical importance")
    notify(author,"save-settings",dict(categories=[dict(source="printers",kind="repair",enabled=False)]))
    state("in_repair")
    until(lambda:any(m["kind"]=="repair" for m in inbox(mgr)))
    check(not any(m["kind"]=="repair" for m in inbox(author)), "per-user category suppresses future delivery")
    printer("ingest",dict(deviceId="office",source="simulator",outcome="observed",printerState="idle",observedAt="2026-01-01T12:00:00Z"))
    state("in_repair")
    state("in_service")
    until(lambda:any(m["kind"]=="restored" for m in inbox(mgr)))
    check(sum(m["kind"]=="repair" for m in inbox(mgr))==1,"no broadcast for repeated state or IPP/simulator observations")
    notify(author,"read-all")
    check(not inbox(author,"unread"),"mark-all persisted")
    edit=lambda user, changes:api("PUT","/api/admin/users/"+user,admin,changes)
    edit("worker",dict(permissions=["tasks.view","notifications.view"]))
    check(not inbox(mgr),"permission loss hides previous protected history and count")
    notify(mgr,"open",dict(id=assigned["id"]),404)
    check(get(create())["ticket"]["assignee"] is None,"real directory permission loss leaves new ticket unassigned")
    edit("worker",dict(permissions=mgr_grants,active=False))
    check(get(create())["ticket"]["assignee"] is None,"real directory deactivation leaves new ticket unassigned")
    edit("worker",dict(active=True))
    toggle("notifications",False)
    check(all(m["id"]!="notifications" for m in heartbeat(admin)), "disabled sink disappears")
    current=get(ticket)["ticket"]
    task(admin,"update",dict(id=ticket,revision=current["revision"],status="completed",assignee="worker"))
    check(get(ticket)["ticket"]["status"]=="completed","business operation while sink disabled")
    toggle("notifications",True)
    until(lambda:any(m["kind"]=="completed" for m in inbox(author)))
    fixture=lab.install(admin,"ShellFixture")
    check(fixture["shellExtensions"][0]["id"]=="shell-fixture.status" and before==files(),"unmodified server and Web bundles admit a second extension provider")
    edit("observer",dict(permissions=["tasks.view"]))
    check(all(m["id"]!="notifications" for m in heartbeat(outsider)), "revocation removes recipient shell metadata")
    notify(outsider,"list",status=403)
    lab.shutdown()
    lab.launch()
    check(get(ticket)["ticket"]["status"]=="completed" and notify(author,"settings")["windowsMode"]=="all" and
          any(m["kind"]=="completed" for m in inbox(author)), "ticket, configuration and inbox survive server restart")


if __name__ == "__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("server",type=Path)
    parser.add_argument("packages",type=Path)
    args=parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="AdminCore-RC4-API-") as directory:
        lab=Lab(args.server,args.packages,directory)
        try:
            lab.start()
            exercise(lab)
        finally:
            lab.close()
