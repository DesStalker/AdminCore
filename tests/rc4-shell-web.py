"""Run RC.4 shell acceptance against a disposable loopback installation with Tasks 1.4.

Imports missing fixture packages, never removes an installation. The lifecycle phase
temporarily disables Notifications and re-enables it before returning. Set
ADMINCORE_QA_LOGIN and ADMINCORE_QA_PASSWORD for a local test administrator.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import time
from urllib.parse import urlsplit

import requests
from playwright.sync_api import expect, sync_playwright


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def shell_hashes(server, desktop):
    paths = {"kernel": server / "AdminCore.Kernel.dll", "kernel-contracts": server / "AdminCore.Contracts.dll"}
    paths.update({"desktop/" + p.name: p for p in desktop.glob("AdminCore.Desktop*") if p.suffix in (".exe", ".dll")})
    assert "desktop/AdminCore.Desktop.dll" in paths and "desktop/AdminCore.Desktop.exe" in paths
    web = server / "wwwroot"
    paths.update({"web/" + p.relative_to(web).as_posix(): p for p in web.rglob("*") if p.is_file()})
    assert "web/shell-extensions.js" in paths
    return {key: digest(path) for key, path in sorted(paths.items())}


class Api:
    def __init__(self, origin):
        self.origin = origin
        self.http = requests.Session()
        self.http.headers["X-AdminCore-Api"] = "2"

    def call(self, method, path, **kwargs):
        response = self.http.request(method, self.origin + "/api/" + path, timeout=40, allow_redirects=False, **kwargs)
        assert response.ok, (method, path, response.status_code, response.text[:400])
        return response.json() if response.content else None

    def log_in(self, username, password):
        token = self.call("POST", "auth/login", json={"username": username, "password": password})["token"]
        self.http.headers["Authorization"] = "Bearer " + token

    def action(self, module, name, payload=None):
        versions = {"notifications": "1.0.0", "tasks": "1.4.0"}
        return self.call("POST", f"modules/{module}/actions/{name}", json=payload or {},
                         headers={"X-AdminCore-Module-Version": versions[module]})


def verify(args):
    assert urlsplit(args.origin).hostname in ("127.0.0.1", "localhost", "::1")
    base = args.artifacts
    before = shell_hashes(base / "local", base / "desktop-win-x64")
    evidence = args.evidence
    evidence.mkdir(exist_ok=True, parents=True)
    admin, member = Api(args.origin), Api(args.origin)
    admin.log_in(os.environ["ADMINCORE_QA_LOGIN"], os.environ["ADMINCORE_QA_PASSWORD"])
    installed = {m["id"]: m for m in admin.call("GET", "admin/modules")}
    assert installed["tasks"]["version"] == "1.4.0"
    initial = list(installed)
    if args.require_new:
        assert not {"notifications", "shell-fixture"}.intersection(initial), "Use a fresh disposable module catalog"
    def served_shell():
        result = {}
        for name in ("app.js", "shell-extensions.js", "app.css"):
            response = requests.get(args.origin + "/" + name, timeout=10, allow_redirects=False)
            response.raise_for_status()
            result[name] = hashlib.sha256(response.content).hexdigest()
            assert result[name] == before["web/" + name], "Server and tested distribution differ for " + name
        return result
    serving_before = served_shell()
    username = "qa4-web-" + secrets.token_hex(3)
    password = secrets.token_urlsafe(24)
    perms = ["tasks.view", "tasks.create", "notifications.view", "shell-fixture.view"]
    admin.call("POST", "admin/users", json={"username": username, "password": password,
               "displayName": "Ірина Савчук", "permissions": perms})
    member.log_in(username, password)

    observations = []
    def observed(name):
        observations.append(name)
        print("PASS", name, flush=True)

    def enable(module, value):
        admin.call("PUT", "admin/modules/" + module + "/enabled", json={"enabled": value})

    def install(module, pattern):
        if module in installed:
            enable(module, True)
            return
        package, = (base / "modules").glob(pattern)
        with package.open("rb") as file:
            result = admin.call("POST", "admin/modules/import", data=file,
                                headers={"Content-Type": "application/octet-stream"})
        assert result["id"] == module and result["enabled"], result
        installed[module] = result

    try:
        for module in ("notifications", "shell-fixture"):
            if module in installed:
                enable(module, False)
        with sync_playwright() as pw:
            browser = pw.chromium.launch(headless=True)
            page = browser.new_page(viewport={"width": 1366, "height": 820}, color_scheme="light", locale="uk-UA")
            errors, poll_times, assets = [], [], []
            page.on("pageerror", lambda e: errors.append(str(e)))
            def watch(req):
                if req.url.endswith("/modules/notifications/actions/list"):
                    poll_times.append(time.monotonic())
                if "/assets/web" in req.url:
                    assets.append(urlsplit(req.url).path)
            page.on("request", watch)
            page.goto(args.origin)
            page.get_by_label("Ім’я користувача").fill(username)
            page.get_by_label("Пароль", exact=True).fill(password)
            page.get_by_role("button", name="Увійти", exact=True).click()
            task = page.locator("ac-tasks")
            expect(task).to_be_visible()
            marker = secrets.token_hex(8)
            page.evaluate("marker => window.rc4Proof = marker", marker)
            bell = page.locator(".extension-trigger button").filter(has=page.locator(".extension-badge"))
            notify = page.get_by_role("button", name=re.compile("^Сповіщення(?: · [0-9]+)?$"))
            fixture = page.get_by_role("button", name="Стан лабораторії", exact=True)
            pop = page.get_by_role("dialog", name="Сповіщення", exact=True)
            def capture(filename):
                page.screenshot(path=evidence / filename, animations="disabled")
            def heartbeat():
                page.get_by_role("button", name="Оновити поточний екран").click()
            expect(bell).to_have_count(0)
            capture("web-before-extension-import.png")
            observed("Task workspace runs without Notifications or ShellFixture")
            install("notifications", "Notifications-*.acmod")
            heartbeat()
            expect(notify).to_be_visible(timeout=20000)
            expect(page.locator('nav [data-view="notifications"]')).to_have_count(0)
            expect(page.locator("ac-notifications[data-extension-instance=trigger]")).to_have_count(1)
            observed("Notification trigger appeared in the existing page; hidden from sidebar")
            ticket = member.action("tasks", "create", {"description": "Перевірити подачу паперу в кабінеті 204",
                                   "priority": "normal"})["id"]
            revision = admin.action("tasks", "get", {"id": ticket})["ticket"]["revision"]
            admin.action("tasks", "update", {"id": ticket, "revision": revision, "status":"in_progress", "assignee":None})
            revision = admin.action("tasks", "get", {"id": ticket})["ticket"]["revision"]
            admin.action("tasks", "comment", {"id": ticket, "revision": revision, "text":"Оператор уточнює стан пристрою."})
            deadline = time.monotonic() + 50
            while time.monotonic() < deadline:
                inbox = member.action("notifications", "list")
                if len([i for i in inbox["items"] if str(i["objectId"]) == str(ticket)]) >= 2:
                    break
                time.sleep(.5)
            else:
                raise AssertionError("Task transitions did not reach the recipient")
            expect(notify).to_have_accessible_name(re.compile(r" · [1-9]"), timeout=25000)
            notify.click()
            expect(pop.locator(".entry").first).to_be_visible()
            expect(task).to_be_visible()
            capture("web-notifications-popover-light.png")
            observed("Real status and comment events reached authorized recipient above a Tasks workspace")
            pop.get_by_role("button", name="Критичні", exact=True).click()
            expect(pop.get_by_text("У цій категорії немає сповіщень.")).to_be_visible()
            pop.get_by_role("button", name="Персональні", exact=True).click()
            expect(pop.locator(".entry").first).to_be_visible()
            pop.get_by_role("button", name="Уся історія").click()
            expect(page.get_by_role("heading", name="Історія сповіщень")).to_be_visible()
            history = page.locator("ac-notifications[data-extension-instance=content]")
            expect(history.locator(".mark").first).to_be_visible()
            count = member.action("notifications", "list")["unread"]
            history.locator(".mark").first.click()
            expect(notify).to_have_accessible_name("Сповіщення · " + str(count - 1))
            assert member.action("notifications", "list")["unread"] == count - 1
            capture("web-notifications-history-light.png")
            history.locator(".entry").filter(has_text="Новий коментар").click()
            expect(task.get_by_role("heading", name=f"Заявка #{ticket}")).to_be_visible()
            observed("Filters, persistent single read and re-authorized navigation to the source ticket")
            notify.click()
            pop.get_by_role("button", name="Налаштування", exact=True).click()
            settings = page.locator(".extension-preference")
            expect(settings.get_by_role("combobox")).to_have_value("personal-critical")
            settings.get_by_role("combobox").select_option("critical")
            category = settings.get_by_role("checkbox", name="Новий коментар до заявки")
            category.uncheck()
            settings.get_by_role("button", name="Зберегти", exact=True).click()
            expect(settings.get_by_text("Збережено", exact=True)).to_be_visible()
            stored = member.action("notifications", "settings")
            assert stored["windowsMode"] == "critical" and not next(c["enabled"] for c in stored["categories"] if c["kind"] == "commented")
            observed("Profile extension persisted category opt-out and Windows mode to the server")
            comments = sum(i["kind"] == "commented" for i in member.action("notifications", "list")["items"])
            revision = admin.action("tasks", "get", {"id":ticket})["ticket"]["revision"]
            admin.action("tasks", "comment", {"id":ticket, "revision":revision, "text":"Технічна перевірка завершена."})
            admin.action("tasks", "update", {"id":ticket, "revision":revision+1, "status":"completed", "assignee":None})
            deadline = time.monotonic() + 50
            while time.monotonic() < deadline:
                items = member.action("notifications", "list")["items"]
                if any(i["kind"] == "completed" and str(i["objectId"]) == str(ticket) for i in items):
                    assert sum(i["kind"] == "commented" for i in items) == comments
                    break
                time.sleep(.5)
            else:
                raise AssertionError("Enabled category did not arrive after disabled comment category")
            observed("Disabled category suppressed a real later comment while completion was delivered")
            page.get_by_role("radio", name="Темна", exact=True).check()
            settings.scroll_into_view_if_needed()
            capture("web-notifications-preferences-dark.png")
            page.locator('[data-view="tasks"]').click()
            notify.click()
            expect(pop.locator(".entry").first).to_be_visible()
            pending = member.action("notifications", "list")["unread"]
            expect(notify).to_have_accessible_name("Сповіщення · " + str(pending), timeout=2000)
            expect(pop.locator(".summary span")).to_have_text("Непрочитані · " + str(pending))
            capture("web-notifications-popover-dark.png")
            pop.get_by_role("button", name="Прочитати всі").click()
            expect(notify).to_have_accessible_name("Сповіщення")
            assert member.action("notifications", "list")["unread"] == 0
            page.set_viewport_size({"width":390, "height":625})
            box = pop.bounding_box()
            assert box and box["x"] >= 0 and box["x"] + box["width"] <= 391
            page.keyboard.press("Escape")
            expect(pop).to_have_count(0)
            expect(notify).to_be_focused()
            page.set_viewport_size({"width":1366, "height":820})
            observed("Mark-all synchronized; dark, narrow and keyboard dismissal verified")
            admin.call("PUT", "admin/users/" + username, json={"permissions":[p for p in perms if p != "tasks.view"]})
            heartbeat()
            expect(page.locator("ac-tasks")).to_have_count(0, timeout=20000)
            notify.click()
            expect(pop.get_by_text("Сповіщень поки немає.")).to_be_visible()
            expect(pop.locator(".entry")).to_have_count(0)
            page.keyboard.press("Escape")
            admin.call("PUT", "admin/users/" + username, json={"permissions":perms})
            heartbeat()
            expect(task).to_be_visible(timeout=20000)
            observed("Removed source permission purged protected history while the bell remained available")
            notify.click()
            enable("notifications", False)
            heartbeat()
            expect(notify).to_have_count(0, timeout=20000)
            expect(page.locator("ac-notifications")).to_have_count(0)
            observed("Disabling module removed open content and toolbar worker")
            enable("notifications", True)
            heartbeat()
            expect(notify).to_be_visible(timeout=20000)
            admin.call("PUT", "admin/users/" + username, json={"permissions":[p for p in perms if p != "notifications.view"]})
            heartbeat()
            expect(notify).to_have_count(0, timeout=20000)
            expect(page.locator("ac-notifications")).to_have_count(0)
            before_wait = len(poll_times)
            page.wait_for_timeout(10800)
            assert len(poll_times) == before_wait, "Detached worker still polling"
            observed("Permission revocation removed both mounts and stopped background polling")
            admin.call("PUT", "admin/users/" + username, json={"permissions":perms})
            heartbeat(); expect(notify).to_be_visible(timeout=20000)
            install("shell-fixture", "ShellFixture-*.acmod")
            heartbeat()
            expect(fixture).to_be_visible(timeout=20000)
            fixture.click()
            status = page.get_by_role("dialog", name="Стан лабораторії")
            expect(status.get_by_text("Лабораторія доступна")).to_be_visible()
            assert page.locator('nav [data-view="shell-fixture"]').count() == 0
            capture("web-shell-independent-fixture.png")
            assert page.evaluate("window.rc4Proof") == marker
            assert {"/api/modules/notifications/assets/web", "/api/modules/shell-fixture/assets/web"}.issubset(assets)
            page.keyboard.press("Escape")
            page.get_by_role("button", name="Вийти", exact=True).click()
            expect(page.get_by_role("button", name="Увійти")).to_be_visible()
            expect(page.locator("[data-extension-instance]")).to_have_count(0)
            before_wait = len(poll_times)
            page.wait_for_timeout(10800)
            assert len(poll_times) == before_wait and not errors, errors
            browser.close()
            observed("Independent second package loaded into identical live shell; logout stopped polling")
        after = shell_hashes(base / "local", base / "desktop-win-x64")
        assert before == after, [name for name in before if before[name] != after.get(name)]
        serving_after = served_shell()
        assert serving_before == serving_after
        observed("Kernel, web distribution and native shell checksums match before/after installations")
        (evidence / "web-results.json").write_text(json.dumps({"initialModules": initial,
            "observations": observations, "assetRequests": assets, "checksumsBefore": before,
            "checksumsAfter": after, "servedWebBefore":serving_before, "servedWebAfter":serving_after,
            "packages":{p.name:digest(p) for p in sorted((base / "modules").glob("*.acmod"))},
            "client": "Chromium headless", "pageErrors": errors}, ensure_ascii=False, indent=2), encoding="utf-8")
    finally:
        for module in ("notifications", "shell-fixture"):
            if module in installed:
                enable(module, True)
        admin.call("PUT", "admin/users/" + username, json={"active":False})


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--origin", default="http://127.0.0.1:51833")
    parser.add_argument("--artifacts", type=Path, default=Path("artifacts/rc4"))
    parser.add_argument("--evidence", type=Path, default=Path("artifacts/rc4/evidence/web"))
    parser.add_argument("--require-new", action="store_true", help="Require fresh installation of both extension packages")
    verify(parser.parse_args())
