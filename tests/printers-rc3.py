"""Exercise the installed printer package, Task Manager and Chromium on a disposable local restore."""
import argparse
import os
import secrets
import subprocess
from datetime import datetime, timezone, timedelta
from pathlib import Path
from urllib.parse import urlsplit
from uuid import uuid4

import requests
from playwright.sync_api import expect, sync_playwright


class Actor:
    def __init__(self, origin, login, password):
        self.origin = origin
        self.session = requests.Session()
        self.session.headers["X-AdminCore-Api"] = "2"
        result = self.http("POST", "auth/login", {"username":login, "password":password})
        self.session.headers["Authorization"] = "Bearer " + result["token"]
        self.versions = {m["id"]:m["version"] for m in self.http("GET", "modules")}

    def http(self, method, path, body=None, *, headers=None, status=200):
        response = self.session.request(method, self.origin+"/api/"+path, json=body,
                                        headers=headers, timeout=12, allow_redirects=False)
        assert response.status_code == status, f"{method} {path}: expected {status}, got {response.status_code}"
        if response.content and status < 300:
            return response.json()

    def action(self, module, operation, payload, status=200):
        return self.http("POST", f"modules/{module}/actions/{operation}", payload, status=status,
                         headers={"X-AdminCore-Module-Version":self.versions[module]})

    def close(self):
        self.http("POST","auth/logout",status=204)
        self.session.close()


def check_history(admin, device):
    marker=uuid4().hex
    before=admin.action("printers","detail",{"id":device})
    def change(reason):
        admin.action("printers","set-state",{"id":device,"state":"in_service","reason":reason})
    try:
        for i in range(33):change(f"{marker}-{i}")
        assert admin.action("printers","detail",{"id":device})["reason"]==""
        first=admin.action("printers","history",{"id":device})
        change(marker+"-later")
        older=admin.action("printers","history",{"id":device,"before":first["next"]})
        assert len(first["items"])==30
        assert [row["reason"] for row in (first["items"]+older["items"])[:33]]==[
            f"{marker}-{i}" for i in reversed(range(33))]
    finally:
        admin.action("printers","set-state",{"id":device,"state":before["administrativeState"],
            "reason":before["reason"],"expectedReturnAt":before["expectedReturnAt"]})


def check_timeout(admin, port):
    # This optional probe holds a read-blocking lock only in the disposable restore.
    cmd=["wsl.exe","-d","Ubuntu","-u","postgres","--","psql","-XAt","-v","ON_ERROR_STOP=1","-p",str(port)]
    lookup="SELECT replace(install_key::text,'-','') FROM ac_installations WHERE module_id='tasks' AND NOT preparing"
    key=subprocess.check_output(cmd+["-d","admincore","-c",lookup], text=True).strip()
    if len(key)!=32 or any(c not in "0123456789abcdef" for c in key):raise ValueError("Invalid Tasks DB")
    db=subprocess.Popen(cmd+["-d","acdb_"+key],stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True)
    try:
        db.stdin.write("BEGIN; SET LOCAL idle_in_transaction_session_timeout='15s'; LOCK TABLE tickets IN ACCESS EXCLUSIVE MODE;\n\\echo READY\n")
        db.stdin.flush()
        while True:
            line=db.stdout.readline()
            if not line:raise ValueError("Could not acquire local fixture lock")
            if line.strip()=="READY":break
        admin.action("printers","active-summary",{"id":"sim-archive-02"},503)
        assert admin.action("printers","detail",{"id":"sim-archive-02"})["id"]=="sim-archive-02"
    finally:
        db.communicate("ROLLBACK;\n",timeout=8)
    assert "activeTickets" in admin.action("printers","active-summary",{"id":"sim-archive-02"})


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", required=True)
    parser.add_argument("--screens", type=Path)
    parser.add_argument("--history-pages",action="store_true")
    parser.add_argument("--pg-port",type=int,help="Exercise the optional Tasks lock timeout on the matching local WSL restore")
    args=parser.parse_args()
    origin=args.server.rstrip("/")
    if urlsplit(origin).hostname not in ("localhost","127.0.0.1","::1"):
        raise ValueError("Use an isolated localhost restore; this test changes module availability.")
    if args.screens:args.screens.mkdir(parents=True,exist_ok=True)
    admin=Actor(origin,os.environ["ADMINCORE_TEST_USERNAME"],os.environ["ADMINCORE_TEST_PASSWORD"])
    if args.history_pages:
        check_history(admin,"sim-color-03")
        print("PASS access-controlled history paginates 33 records stably across a concurrent append")
    if args.pg_port:
        check_timeout(admin,args.pg_port)
        print("PASS active aggregate timeout leaves Printer Monitoring available and recovers after unlocking")
    login="printer-check-"+uuid4().hex[:8]
    password=secrets.token_urlsafe(24)
    grants=["printers.view","tasks.view","tasks.create"]
    admin.http("POST","admin/users",{"username":login,"password":password,"permissions":grants,
        "displayName":"Користувач перевірки"},status=201)
    reader=Actor(origin,login,password)
    device="sim-archive-02"
    by_id={"id":device}
    ref={"moduleId":"printers","entityType":"printer","entityId":device}
    before=admin.action("printers","detail",by_id)
    tickets=[]
    def change_state(value,reason="",expected=None):
        admin.action("printers","set-state",{**by_id,"state":value,"reason":reason,"expectedReturnAt":expected})
    def sample(state, reasons, tone, label):
        admin.action("printers","ingest",{"deviceId":device,"source":"simulator","outcome":"observed",
            "observedAt":datetime.now(timezone.utc).isoformat(),"printerState":state,"reasons":reasons,
            "model":"Ledger M430","pagesCompleted":71298,
            "supplies":[{"description":"Демонстраційний тонер","unit":"percent","level":46}]})
        details=reader.action("printers","detail",by_id)
        row=next(x for x in reader.action("printers","list",{}) if x["id"]==device)
        assert row["availability"]==details["availability"] and row["availability"]["tone"]==tone
        assert row["availability"]["label"]==label
    def counts(active,authors):
        assert reader.action("printers","active-summary",by_id)=={"activeTickets":active,"uniqueAuthors":authors}
    def ticket(actor,extra=False):
        references=[ref]
        if extra:references.append({**ref,"entityId":"sim-color-03"})
        number=actor.action("tasks","create",{"description":"Контрольне звернення з картки принтера",
            "priority":"normal","references":references})["id"]
        tickets.append(number)
        return number
    def set_ticket(number,status):
        detail=admin.action("tasks","get",{"id":number})
        admin.action("tasks","update",{"id":number,"status":status,"assignee":None,"revision":detail["ticket"]["revision"]})
    def enabled(value):
        admin.http("PUT","admin/modules/tasks/enabled",{"enabled":value})
    def visibility(value):
        user=next(u for u in admin.http("GET","admin/users") if u["username"]==login)
        admin.http("PUT","admin/users/"+login,{"revision":user["revision"],"featureVisibility":value})
    try:
        change_state("in_service")
        assert "history" not in reader.action("printers","detail",by_id)
        reader.action("printers","history",by_id,403)
        assert admin.action("printers","history",by_id)["items"][0]["state"]=="in_service"
        for state in ("planned_downtime","unplanned_downtime","in_repair"):
            change_state(state,"Заміна механізму подачі.",(datetime.now(timezone.utc)+timedelta(hours=1)).isoformat())
            details=reader.action("printers","detail",by_id)
            assert details["availability"]["tone"]=="bad" and details["reason"] and details["expectedReturnAt"]
            reader.action("printers","report-problem",by_id,409)
        change_state("in_service")
        for state,reasons,tone,label in [
            ("idle",["none"],"good","Готовий до друку"),("processing",["none"],"info","Друкує"),
            ("idle",["toner-low-warning"],"warn","Мало тонера · друк доступний"),
            ("stopped",["media-empty-error"],"bad","Немає паперу"),
            ("stopped",["toner-low-warning","media-jam-error"],"bad","Заминання паперу")]:
            sample(state,reasons,tone,label)
        counts(0,0)
        first=ticket(reader,extra=True);counts(1,1)
        second=ticket(reader);counts(2,1)
        other=ticket(admin);counts(3,2)
        reader.action("tasks","get",{"id":other},404)
        set_ticket(other,"completed");counts(2,1)
        set_ticket(other,"new");counts(3,2)
        print("PASS history ACL, all administrative states, severity precedence, shared catalog/detail semantics")
        print("PASS zero to three active, two authors, second object, completion and reopen, other ticket concealed")
        with sync_playwright() as pw:
            browser=pw.chromium.launch()
            page=browser.new_page(viewport={"width":1430,"height":940},color_scheme="light")
            errors=[]
            page.on("pageerror", lambda e:errors.append(type(e).__name__))
            page.goto(origin)
            page.get_by_label("Ім’я користувача").fill(login)
            page.get_by_label("Пароль",exact=True).fill(password)
            page.get_by_role("button",name="Увійти").click()
            def printers():
                page.get_by_role("button",name="Printer Monitoring",exact=True).click()
            printers()
            panel=page.locator("ac-printers")
            card=panel.locator(".facts")
            def select(id):
                panel.locator(f'.device[data-id="{id}"]').click()
                expect(card).to_have_attribute("data-id",id)
            select(device)
            expect(card.get_by_text("Активні заявки: 3 · Автори: 2")).to_be_visible()
            expect(panel.locator(".state-history")).to_have_count(0)
            expect(card.get_by_role("button",name="Повідомити про іншу проблему")).to_be_visible()
            if args.screens:
                page.evaluate("document.fonts.ready")
                page.screenshot(path=args.screens/"printers-web-light.png")
            # The next poll must update the open view without a module change.
            set_ticket(other,"completed")
            expect(card.get_by_text("Активні заявки: 2 · Автори: 1")).to_be_visible(timeout=30000)
            visibility({"printers.report-problem":False})
            expect(card.locator(".hero-ctas button")).to_have_count(0,timeout=35000)
            assert reader.action("printers","report-problem",by_id)["moduleId"]=="tasks"
            visibility({})
            expect(card.locator(".hero-ctas button")).to_be_visible(timeout=35000)
            page.get_by_role("button",name="Профіль і налаштування").click()
            page.get_by_role("button",name="Змінити тему").click()
            printers();select(device)
            expect(card.get_by_text("Активні заявки: 2 · Автори: 1")).to_be_visible()
            expect(page.locator("html")).to_have_attribute("data-theme","dark")
            if args.screens:
                page.wait_for_timeout(240)
                page.screenshot(path=args.screens/"printers-web-dark.png")
            page.set_viewport_size({"width":392,"height":850})
            expect(card.locator(".hero-ctas button")).to_be_visible()
            assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
            select("sim-hall-04")
            expect(card.locator(".hero .signal")).to_have_text("Плановий простій")
            expect(card.locator(".hero-ctas button")).to_have_count(0)
            expect(card.locator(".hero > .place")).to_be_visible()
            page.set_viewport_size({"width":1430,"height":940})
            select(device)
            enabled(False)
            try:
                reader.action("printers","active-summary",by_id,503)
                expect(card.get_by_text("Зведення активних заявок недоступне.")).to_be_visible(timeout=35000)
                expect(card.locator(".hero-ctas button")).to_have_count(0,timeout=35000)
                expect(card.locator(".hero .signal")).to_have_text("Заминання паперу")
            finally:enabled(True)
            expect(card.get_by_role("button",name="Повідомити про іншу проблему")).to_be_visible(timeout=35000)
            card.locator(".hero-ctas button").click()
            expect(page.locator("ac-tasks").get_by_text("Архів документів",exact=False).first).to_be_visible()
            for number in tickets:set_ticket(number,"completed")
            counts(0,0)
            printers();select(device)
            expect(card.locator(".ticket-summary")).to_be_hidden()
            expect(card.get_by_role("button",name="Повідомити про проблему",exact=True)).to_be_visible()
            assert not errors,"Unexpected browser error"
            page.get_by_role("button",name="Вийти").click()
            browser.close()
        print("PASS real Chromium counts poll/permissions/preferences, theme, compact width, known downtime, unavailable Tasks and broker navigation")
    finally:
        try:
            for number in tickets:set_ticket(number,"completed")
            change_state(before["administrativeState"],before["reason"],before["expectedReturnAt"])
        finally:
            reader.close();admin.close()


if __name__=="__main__":
    main()
