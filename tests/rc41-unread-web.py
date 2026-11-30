"""Exercise the RC.4.1 notification popover in actual Chromium against disposable local data."""
import argparse
import json
import os
from pathlib import Path
import re
import secrets
import time

import requests
from playwright.sync_api import expect, sync_playwright


class Api:
    def __init__(self, origin, username, password):
        self.origin = origin
        self.http = requests.Session()
        self.http.headers["X-AdminCore-Api"] = "2"
        login = self.call("POST","auth/login",{"username":username,"password":password})
        self.http.headers["Authorization"] = "Bearer " + login["token"]
        self.versions = {entry["id"]:entry["version"] for entry in self.call("GET","modules")}

    def call(self, method, path, body=None, headers=None):
        result = self.http.request(method,self.origin+"/api/"+path,json=body,headers=headers,timeout=30,allow_redirects=False)
        result.raise_for_status()
        return result.json() if result.content else None

    def action(self, module, operation, **payload):
        return self.call("POST",f"modules/{module}/actions/{operation}",payload,{"X-AdminCore-Module-Version":self.versions[module]})

    def inbox(self, **query):
        return self.action("notifications","list",limit=100,**query)


def wait_value(predicate):
    deadline = time.monotonic()+60
    while time.monotonic()<deadline:
        value = predicate()
        if value: return value
        time.sleep(.3)
    raise AssertionError("Expected server delivery did not arrive")


def run(origin, out):
    assert re.fullmatch(r"http://127\.0\.0\.1:[0-9]+",origin)
    admin = Api(origin,os.environ["ADMINCORE_QA_LOGIN"],os.environ["ADMINCORE_QA_PASSWORD"])
    assert set(["notifications","tasks","printers"]).issubset(admin.versions)
    key = secrets.token_hex(4)
    username, password = "qa-ui41-"+key, secrets.token_urlsafe(24)
    grants = ["tasks.view","tasks.create","tasks.manage","printers.view"]
    out.mkdir(parents=True,exist_ok=True)
    checks = []
    def passed(name):
        print("PASS",name,flush=True)
        checks.append(name)
    account_path="admin/users/"+username
    admin.call("POST","admin/users",dict(username=username,password=password,displayName="Ольга Бондар",permissions=grants))
    try:
        worker=Api(origin,username,password)
        assert "notifications" in worker.versions
        passed("New non-admin with operational permissions can see the default notification center")
        policy=admin.action("tasks","assignment-settings")
        assert policy["mode"]=="manual", "This scenario uses an isolated manual-mode installation"
        own=worker.action("tasks","create",description="Сканер не передає документ",priority="normal")["id"]
        incoming=admin.action("tasks","create",description="Перевірити принтер у приймальні",priority="normal")["id"]
        device="print-"+key
        admin.action("printers","register",id=device,name="Приймальня",source="simulator")
        admin.action("printers","set-state",id=device,state="unplanned_downtime",reason="Перевірка подачі паперу")
        def add_comment():
            revision=admin.action("tasks","get",id=own)["ticket"]["revision"]
            admin.action("tasks","comment",id=own,revision=revision,text="Перевірено стан підключення.")
        add_comment()
        def first_batch():
            data=worker.inbox(filter="unread")["items"]
            keys={ (x["kind"],str(x["objectId"])): x for x in data }
            targets=[("created_unassigned",str(incoming)),("commented",str(own)),("unavailable",device)]
            return [keys[k] for k in targets] if all(k in keys for k in targets) else None
        incoming_item, comment, critical=wait_value(first_batch)
        # Other suites may create unrelated tickets in the same disposable installation.
        # Scope this test user's remaining traffic to comments on their own ticket.
        worker.action("notifications","save-settings",categories=[{"source":"tasks","kind":"created_unassigned","enabled":False}])
        with sync_playwright() as playwright:
            browser=playwright.chromium.launch(headless=True)
            page=browser.new_page(viewport={"width":1250,"height":780},locale="uk-UA")
            errors,mutations=[],[]
            page.on("pageerror",lambda error:errors.append(str(error)))
            def watch(request):
                if "/api/modules/notifications/actions/" in request.url:
                    verb=request.url.rsplit("/",1)[1]
                    if verb in ("read","read-all","open"): mutations.append(verb)
            page.on("request",watch)
            page.goto(origin)
            page.get_by_label("Ім’я користувача").fill(username)
            page.get_by_label("Пароль",exact=True).fill(password)
            page.get_by_role("button",name="Увійти",exact=True).click()
            bell=page.get_by_role("button",name=re.compile("^Сповіщення(?: · [0-9]+)?$"))
            pop=page.get_by_role("dialog",name="Сповіщення",exact=True)
            all_read=pop.get_by_role("button",name="Позначити всі прочитаними",exact=True)
            all_history=pop.get_by_role("button",name="Уся історія сповіщень",exact=True)
            def picture(name): page.screenshot(path=out/(name+".png"),animations="disabled")
            def by_id(view, action, item): return view.locator(f'button[data-focus="{action}-{item["id"]}"]')
            def header_check():
                title=pop.get_by_role("heading",name="Сповіщення",exact=True).bounding_box()
                count=pop.locator(".count").bounding_box()
                mark=all_read.bounding_box()
                close=pop.get_by_role("button",name="Закрити панель").bounding_box()
                assert all([title,count,mark,close])
                assert all(abs((r["y"]+r["height"]/2)-(title["y"]+title["height"]/2))<3 for r in [count,mark,close])
                assert title["x"]+title["width"]<=count["x"]+1 and count["x"]+count["width"]<mark["x"] and mark["x"]+mark["width"]<=close["x"]+1
            bell.focus();page.keyboard.press("Enter")
            expect(by_id(pop,"open",incoming_item)).to_be_visible()
            header_check()
            expect(pop.get_by_role("combobox")).to_have_count(0)
            expect(pop.get_by_role("group",name="Фільтр сповіщень")).to_have_count(0)
            expect(pop.get_by_role("button",name="Налаштування",exact=True)).to_have_count(0)
            expect(pop.locator(".tag")).to_have_count(0)
            expect(by_id(pop,"open",critical)).to_have_accessible_name(re.compile("Критичне"))
            expect(by_id(pop,"open",critical).locator("svg")).to_be_visible()
            close=pop.get_by_role("button",name="Закрити панель")
            expect(close).to_be_focused()
            page.keyboard.press("Tab");expect(all_read).to_be_focused()
            page.keyboard.press("Tab");expect(pop.locator(".entry").first).to_be_focused()
            page.keyboard.press("Shift+Tab");expect(all_read).to_be_focused()
            page.keyboard.press("Shift+Tab");expect(close).to_be_focused()
            picture("popover-light")
            passed("Unreads, source glyphs, accessible critical warning, single aligned header and history link in light theme")

            # Inject a failed write only. Reads and the subsequent successful retry use the actual server.
            path="**/api/modules/notifications/actions/read"
            page.route(path,lambda route:route.fulfill(status=503,content_type="application/json",body='{"error":"QA write unavailable"}'),times=1)
            mark=by_id(pop,"mark",comment)
            mark.focus();page.keyboard.press("Enter")
            expect(pop.get_by_role("alert")).to_contain_text("QA write unavailable")
            expect(mark).to_be_visible()
            assert any(x["id"]==comment["id"] for x in worker.inbox(filter="unread")["items"])
            mark.focus();page.keyboard.press("Space")
            expect(mark).to_have_count(0)
            expect(pop).to_be_visible()
            assert mutations==["read","read"]
            assert next(x for x in worker.inbox()["items"] if x["id"]==comment["id"])["read"]
            passed("Injected write failure preserved the row; keyboard retry persisted a single read without navigation")

            by_id(pop,"open",incoming_item).click()
            expect(page.locator("ac-tasks").get_by_role("heading",name=f"Заявка #{incoming}")).to_be_visible()
            assert mutations[-1]=="open" and next(x for x in worker.inbox()["items"] if x["id"]==incoming_item["id"])["read"]
            bell.click();expect(by_id(pop,"open",incoming_item)).to_have_count(0)
            all_history.click()
            history=page.locator('.body ac-notifications[data-extension-instance="content"]')
            expect(by_id(history,"open",comment)).to_be_visible()
            expect(by_id(history,"mark",comment)).to_have_count(0)
            history.get_by_role("button",name="Непрочитані",exact=True).click()
            expect(by_id(history,"open",critical)).to_be_visible()
            expect(by_id(history,"open",comment)).to_have_count(0)
            passed("Authorized link opened the task; read entries stayed in full history and were excluded by unread filter")

            page.locator('[data-view="@profile"]').click()
            settings=page.locator(".extension-preference")
            expect(settings.get_by_role("combobox")).to_be_visible()
            expect(settings.get_by_role("checkbox",name="Нова заявка потребує опрацювання")).to_be_visible()
            page.get_by_role("radio",name="Темна",exact=True).check()
            page.locator('[data-view="tasks"]').click()
            add_comment()
            wait_value(lambda:any(x["kind"]=="commented" for x in worker.inbox(filter="unread")["items"]))
            bell.click()
            expect(by_id(pop,"open",critical)).to_be_visible()
            header_check();picture("popover-dark")
            passed("Profile owns preferences; compact dark popover retains the same aligned keyboard controls")
            all_read.click()
            expect(pop.get_by_text("Немає нових сповіщень",exact=True)).to_be_visible()
            expect(all_read).to_be_disabled()
            expect(all_history).to_be_visible()
            assert worker.inbox()["unread"]==0
            picture("popover-empty")
            passed("Read-all emptied only the bell and kept full history reachable")
            page.keyboard.press("Escape");expect(bell).to_be_focused()

            for _ in range(27): add_comment()
            wait_value(lambda:worker.inbox(filter="unread")["unread"]>=27)
            page.set_viewport_size({"width":390,"height":610})
            bell.click()
            expect(pop.locator(".row")).to_have_count(24,timeout=15000)
            box=pop.bounding_box();assert box["x"]>=0 and box["x"]+box["width"]<=391
            footer_before=all_history.bounding_box()
            scroller=pop.locator(".items")
            scroller.evaluate("e=>e.scrollTop=e.scrollHeight")
            expect(pop.locator(".row")).to_have_count(27,timeout=15000)
            footer_after=all_history.bounding_box()
            assert footer_after["y"]+footer_after["height"]<=610 and abs(footer_after["y"]-footer_before["y"])<=1
            header_check();picture("popover-narrow-scroll")
            passed("A 390px viewport scrolled 27 real unread messages beyond the first server page with fixed header and footer")
            assert not errors,errors
            browser.close()
        (out/"result.json").write_text(json.dumps({"client":"Chromium Headless","origin":"disposable loopback",
            "checks":checks,"checkedMessages":{"unassigned":incoming_item["id"],"comment":comment["id"],"critical":critical["id"]},
            "operations":mutations,"pageErrors":errors},ensure_ascii=False,indent=2)+"\n",encoding="utf-8")
    finally:
        admin.call("PUT",account_path,{"active":False})
        admin.call("POST","auth/logout")


if __name__=="__main__":
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--origin",default="http://127.0.0.1:51835")
    ap.add_argument("--evidence",type=Path,default=Path("docs/evidence/rc4.1/web"))
    args=ap.parse_args()
    run(args.origin,args.evidence)

