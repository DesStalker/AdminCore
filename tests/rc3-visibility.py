"""Check account visibility, independent permission enforcement and live Web controls on a disposable restore."""
import argparse
import configparser
import secrets
from pathlib import Path
from urllib.parse import urlsplit
from playwright.sync_api import sync_playwright, expect


def run(origin, evidence):
    assert urlsplit(origin).hostname in ("localhost", "127.0.0.1", "::1")
    local = configparser.ConfigParser(interpolation=None)
    local.read_string("[connection]\n" + Path("credentials.txt").read_text(encoding="utf-8-sig"))
    feature = "tasks.create-entry"
    fixture = "reference-fixture.room-list"
    name = "rc3-review-" + secrets.token_hex(3)
    password = secrets.token_urlsafe(24)
    headers = {"X-AdminCore-Api": "2"}
    with sync_playwright() as pw:
        http = pw.request.new_context(base_url=origin, extra_http_headers=headers)
        def api(method, route, session=None, body=None, status=200, version=None):
            head = {"Authorization": "Bearer " + session} if session else {}
            if version:
                head["X-AdminCore-Module-Version"] = version
            res = http.fetch("/api" + route, method=method, headers=head, data=body)
            assert res.status == status, (method, route, res.status, status)
            return res.json() if res.body() else None

        def login(username, secret):
            return api("POST","/auth/login",body={"username":username,"password":secret})["token"]

        original = local["operator"]
        admin = login(original["login"], original["password"])
        catalog = api("GET", "/admin/modules", admin)
        tasks = next(m for m in catalog if m["id"] == "tasks")
        assert any(f["id"] == fixture for m in catalog for f in m["features"])
        group = api("POST","/admin/groups",admin,{"name":"Технічна зміна · "+name[-6:],"color":"#336fa0","permissions":["printers.view","printers.ingest"]},201)
        route = "/admin/users/" + name
        api("POST","/admin/users",admin,{"username":name,"displayName":"Координатор підтримки","password":password,"isAdmin":True},201)
        actor = login(name, password)
        browser = pw.chromium.launch()
        def workspace(user, secret, theme):
            ctx = browser.new_context(viewport={"width":1320,"height":900}, color_scheme=theme)
            p = ctx.new_page()
            p.goto(origin)
            p.get_by_label("Ім’я користувача").fill(user)
            try: p.get_by_label("Пароль",exact=True).fill(secret)
            except Exception: raise AssertionError("Could not fill password") from None
            p.get_by_role("button",name="Увійти").click()
            expect(p.locator(".connection")).to_be_visible()
            return p

        try:
            editor = workspace(original["login"], original["password"], "light")
            user = workspace(name, password, "dark")
            new = user.get_by_role("button",name="Нова заявка")
            user.get_by_role("button",name="Task Manager",exact=True).click()
            expect(new).to_be_visible()
            editor.get_by_role("button",name="Task Manager",exact=True).click()
            expect(editor.get_by_role("button",name="Нова заявка")).to_be_visible()
            editor.get_by_role("button",name="Користувачі та дозволи",exact=True).click()
            editor.locator(".user-row").filter(has_text=name).click()
            editor.get_by_role("button",name="Видимість",exact=True).click()
            modes = editor.locator(".user-form")
            expect(modes.locator('[data-feature="'+fixture+'"]')).to_be_visible()
            modes.locator('[data-feature="'+feature+'"]').select_option("hide")
            expect(modes.get_by_role("status")).to_contain_text("Незбережені зміни")
            modes.get_by_role("button",name="Зберегти зміни").click()
            expect(modes.get_by_role("status")).to_have_text("Збережено.")
            expect(new).to_have_count(0, timeout=24000)
            profile = api("GET","/profile",actor)
            assert profile["isAdmin"] and profile["featureVisibility"] == {feature: False}
            api("POST","/modules/tasks/actions/create",actor,{"description":"Локальна перевірка видимості","priority":"normal"},version=tasks["version"])
            if evidence:
                evidence.mkdir(parents=True,exist_ok=True)
                editor.evaluate("document.fonts.ready")
                editor.screenshot(path=evidence/"web-feature-visibility.png")
            api("PUT",route,admin,{"featureVisibility":{"tasks.unregistered":True}},400)
            api("PUT",route,admin,{"isAdmin":False,"permissions":["tasks.view"],"featureVisibility":{feature:True}})
            api("PUT",route,actor,{"featureVisibility":{}},403)
            api("POST","/modules/tasks/actions/create",actor,{"description":"Закритий доступ","priority":"normal"},403,tasks["version"])
            expect(user.get_by_role("button",name="Групи доступу",exact=True)).to_have_count(0,timeout=24000)
            expect(new).to_have_count(0)
            api("PUT",route,admin,{"permissions":["tasks.view","tasks.create"],"featureVisibility":{}})
            expect(new).to_be_visible(timeout=24000)
            assert api("GET","/profile",actor)["featureVisibility"] == {}
            editor.get_by_role("button",name="Профіль і налаштування").click()
            theme = editor.get_by_role("button",name="Змінити тему")
            expect(theme).to_have_count(1)
            theme.click()
            assert editor.locator("html").get_attribute("data-theme") == "dark"
            editor.get_by_role("button",name="Групи доступу",exact=True).click()
            editor.locator(".access-group-row").filter(has_text=group["name"]).get_by_role("button",name="Редагувати").click()
            modal = editor.get_by_role("dialog")
            expect(modal.get_by_text("Передавання телеметрії (Collector)",exact=True)).to_be_visible()
            modal.get_by_role("button",name="Синій",exact=True).hover()
            if evidence: editor.screenshot(path=evidence/"web-group-editor-dark.png")
            print("PASS concurrent admins, heartbeat visibility, direct request with hidden feature, denial despite visible preference, reset, dynamic fixture control, profile-only theme, group permission metadata.")
        finally:
            browser.close()
            api("PUT",route,admin,{"active":False})
            api("POST","/auth/logout",admin,status=204)
            http.dispose()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("origin")
    parser.add_argument("--evidence",type=Path)
    args = parser.parse_args()
    run(args.origin, args.evidence)
