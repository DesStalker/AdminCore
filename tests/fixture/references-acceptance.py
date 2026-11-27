"""Install the independent provider on a disposable loopback platform and exercise an ordinary Chromium session."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import secrets
from urllib.parse import urlsplit
from zipfile import ZipFile

from playwright.sync_api import expect, sync_playwright


def proof(args):
    assert urlsplit(args.server).hostname in ("localhost", "127.0.0.1", "::1"), "Requires a disposable loopback server"
    tasks_bytes = args.tasks.read_bytes()
    digest = hashlib.sha256(tasks_bytes).hexdigest()
    with ZipFile(args.tasks) as z:
        tasks_manifest = json.loads(z.read("manifest.json"))
        web = z.read(tasks_manifest["web"])
        desktop = z.read(tasks_manifest["desktop"])
    fixture = "reference-fixture"
    key = {"moduleId": fixture, "entityType": "room", "entityId": "lab-204"}
    username = "qa-reference-" + secrets.token_hex(4)
    password = secrets.token_urlsafe(24)
    grants = ["tasks.view", "tasks.create", "printers.view"]
    headers = {"X-AdminCore-Api": "2"}
    with sync_playwright() as pw:
        api = pw.request.new_context(base_url=args.server, extra_http_headers=headers)

        def req(method, path, session=None, body=None, version=None, expected=(200,), binary=None):
            h = {"Authorization": "Bearer " + session} if session else {}
            if version:
                h["X-AdminCore-Module-Version"] = version
            if binary is not None:
                h["Content-Type"] = "application/octet-stream"
            r = api.fetch("/api/" + path, method=method, headers=h, data=binary if binary is not None else body, max_redirects=0)
            assert r.status in expected, f"{method} {path}: HTTP {r.status}"
            return r

        def login(user, pwd):
            return req("POST", "auth/login", body={"username": user, "password": pwd}).json()["token"]

        admin = login(os.environ["ADMINCORE_TEST_USERNAME"], os.environ["ADMINCORE_TEST_PASSWORD"])
        actor = None
        registered = False
        account = False
        try:
            mods = req("GET", "admin/modules", admin).json()
            assert next(m for m in mods if m["id"] == "tasks")["version"] == tasks_manifest["version"]
            existing = next((m for m in mods if m["id"] == fixture), None)
            assert not existing or args.retry_existing, "Fixture is already installed; use a clean snapshot for first-import proof"
            if existing and existing["enabled"]:
                req("PUT", f"admin/modules/{fixture}/enabled", admin, {"enabled": False})
            req("POST", "admin/users", admin, {"username": username, "password": password, "permissions": grants}, expected=(201,))
            account = True
            actor = login(username, password)
            version = tasks_manifest["version"]

            def action(name, data, expected=(200,)):
                return req("POST", f"modules/tasks/actions/{name}", actor, data, version, expected)

            def fingerprint():
                for kind, expected in (("web", web), ("desktop", desktop)):
                    h = {"Authorization":"Bearer " + actor, "X-AdminCore-Module-Version":version, "X-AdminCore-Desktop-Contract":str(tasks_manifest.get("desktopContract", 1))}
                    response = api.get(f"/api/modules/tasks/assets/{kind}", headers=h)
                    assert response.ok and response.body() == expected, f"Installed Tasks {kind} artifact differs"
                assert hashlib.sha256(args.tasks.read_bytes()).hexdigest() == digest

            fingerprint()
            initial = action("references", {"query": ""}).json()
            assert any(r["moduleId"] == "printers" for r in initial)
            assert not any(r["moduleId"] == fixture for r in initial)
            if existing:
                req("PUT", f"admin/modules/{fixture}/enabled", admin, {"enabled": True})
            else:
                req("POST", "admin/modules/import", admin, binary=args.fixture.read_bytes())
            registered = True
            assert not action("references", {"query": "lab-204"}).json()
            action("create", {"description":"Недоступне посилання", "priority":"normal", "references":[key]}, (403,))
            req("PUT", "admin/users/" + username, admin, {"permissions": grants + [fixture + ".view"]})

            browser = pw.chromium.launch()
            page = browser.new_page(viewport={"width":1360,"height":900}, color_scheme="light")
            page.goto(args.server)
            page.get_by_label("Ім’я користувача").fill(username)
            page.get_by_label("Пароль",exact=True).fill(password)
            page.get_by_role("button",name="Увійти").click()
            page.get_by_role("button",name="Task Manager",exact=True).click()
            tasks = page.locator("ac-tasks")
            tasks.get_by_role("button",name="Нова заявка").click()
            editor = tasks.get_by_label("Опис заявки")
            editor.fill("Перевірка обладнання у @")
            expect(tasks.get_by_role("option", name="Принтери", exact=True)).to_be_visible()
            tasks.get_by_role("option", name="Приміщення", exact=True).click()
            expect(tasks.get_by_role("button",name="До категорій")).to_be_visible()
            editor.press("ArrowLeft")
            expect(tasks.get_by_role("option",name="Приміщення",exact=True)).to_be_visible()
            editor.press("Escape")
            expect(tasks.get_by_role("listbox")).not_to_be_visible()
            editor.press("End")
            editor.press_sequentially("204")
            suggestion = tasks.get_by_role("option").filter(has_text="Лабораторія 204")
            expect(suggestion).to_be_visible()
            if args.screenshot:
                args.screenshot.parent.mkdir(parents=True,exist_ok=True)
                page.evaluate("document.fonts.ready")
                page.screenshot(path=args.screenshot)
            editor.press("Enter")
            expect(tasks.locator(".mention-token").filter(has_text="Лабораторія 204")).to_be_visible()
            with page.expect_response(lambda r: r.url.endswith("/tasks/actions/create") and r.ok) as created:
                tasks.get_by_role("button",name="Створити заявку",exact=True).click()
            ticket_id = created.value.json()["id"]
            expect(tasks.get_by_role("heading",name=f"Заявка #{ticket_id}")).to_be_visible()
            page.get_by_role("button",name="Вийти").click()
            browser.close()
            forged = {**key,"displayName":"Підроблена назва","entityId":"absent-room"}
            action("create", {"description":"Перевірка неіснуючого об’єкта", "priority":"normal", "references":[forged]}, (404,))
            req("PUT", f"admin/modules/{fixture}/enabled", admin, {"enabled":False})
            assert not action("references", {"query":"204"}).json()
            action("create", {"description":"Недоступний постачальник", "priority":"normal", "references":[key]}, (503,))
            history = action("get", {"id":ticket_id}).json()["ticket"]["references"]
            assert history[0]["displayName"] == "Лабораторія 204" and history[0]["entityId"] == "lab-204"
            fingerprint()
            print(f"PASS Chromium @ picked room, ticket #{ticket_id}; ungranted, missing and disabled cases refused; historical snapshot retained.")
            print(f"PASS Tasks package SHA-256 before and after {digest}; installed Web and Desktop payloads match.")
        finally:
            if registered:
                req("PUT", f"admin/modules/{fixture}/enabled", admin, {"enabled":False})
            if actor:
                req("POST", "auth/logout", actor, expected=(200,204))
            if account:
                req("PUT", "admin/users/" + username, admin, {"active":False})
            req("POST", "auth/logout", admin, expected=(200,204))
            api.dispose()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server",required=True)
    parser.add_argument("--tasks",type=Path,required=True)
    parser.add_argument("--fixture",type=Path,required=True)
    parser.add_argument("--screenshot",type=Path)
    parser.add_argument("--retry-existing",action="store_true")
    try:
        proof(parser.parse_args())
    except Exception as err:
        # Playwright diagnostics can include filled values. Only expose the failing test location.
        tb = err.__traceback__
        line = None
        while tb:
            if tb.tb_frame.f_code.co_filename == __file__:
                line = tb.tb_lineno
            tb = tb.tb_next
        suffix = str(err) if isinstance(err,AssertionError) and len(str(err)) < 150 else ""
        raise SystemExit(f"Reference acceptance failed at line {line} ({type(err).__name__}) {suffix}")
