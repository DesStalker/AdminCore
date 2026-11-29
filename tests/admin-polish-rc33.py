"""Real Chromium / disposable AdminCore PostgreSQL acceptance for the RC.3 editor.

Supply ADMINCORE_QA_LOGIN and ADMINCORE_QA_PASSWORD for the loopback QA server.
"""
import argparse
import json
import os
import secrets
from pathlib import Path
from urllib.parse import urlsplit

import requests
from playwright.sync_api import expect, sync_playwright


def verify(origin, evidence, exercise_global_policy):
    assert urlsplit(origin).hostname in ("localhost", "127.0.0.1", "::1")
    evidence.mkdir(exist_ok=True, parents=True)
    login, password = os.environ["ADMINCORE_QA_LOGIN"], os.environ["ADMINCORE_QA_PASSWORD"]
    http = requests.Session()
    http.headers["X-AdminCore-Api"] = "2"

    def api(method, path, data=None):
        r = http.request(method, origin + "/api/" + path, json=data, timeout=12, allow_redirects=False)
        assert r.ok, (method, path, r.status_code)
        return r.json() if r.content else None

    http.headers["Authorization"] = "Bearer " + api("POST", "auth/login", {"username": login, "password": password})["token"]
    suffix = secrets.token_hex(3)
    username = "polish-" + suffix
    group = api("POST", "admin/groups", {"name": "Координатори · " + suffix, "color": "#336fa0",
                                        "permissions": ["tasks.view", "tasks.create"]})
    user_password = secrets.token_urlsafe(24)
    api("POST", "admin/users", {"username": username, "password": user_password,
        "displayName": "Олена Бондар", "groupIds": [group["id"]], "permissions": ["tasks.view", "tasks.create"]})

    def saved():
        return next(p for p in api("GET", "admin/users") if p["username"] == username)

    measurements = []
    try:
        with sync_playwright() as w:
            browser = w.chromium.launch(headless=True)
            page = browser.new_page(viewport={"width": 1366, "height": 820}, color_scheme="light")
            errors = []
            page.on("pageerror", lambda e: errors.append(type(e).__name__))
            page.goto(origin)
            page.get_by_label("Ім’я користувача").fill(login)
            try: page.get_by_label("Пароль", exact=True).fill(password)
            except Exception: raise RuntimeError("Failed to enter disposable QA credential") from None
            page.get_by_role("button", name="Увійти", exact=True).click()
            expect(page.locator(".connection")).to_be_visible()
            form = page.locator(".user-form")
            guard = page.get_by_role("dialog", name="Незбережені зміни")

            def nav(key):
                link = page.locator(f'[data-view="{key}"]')
                if not link.is_visible(): page.get_by_role("button", name="Меню", exact=True).click()
                link.click()

            def open_user():
                nav("@users")
                page.get_by_label("Пошук користувачів").fill(username)
                page.locator(".user-row").filter(has_text=username).click()
                expect(form.locator("h2")).to_have_text("Олена Бондар")

            def tab(index): form.locator(".tab").nth(index).click()
            def count(n): expect(form.locator(".edit-state")).to_have_attribute("data-count", str(n))
            def take(name): page.screenshot(path=evidence / name, animations="disabled")
            def row(id): return form.locator(f'.toggle-row:has([data-permission="{id}"])')
            def save(): form.locator('button[type="submit"]').click()
            def discard(): form.get_by_role("button", name="Скасувати зміни", exact=True).click()

            def check_folder(theme, width, height):
                page.set_viewport_size({"width":width, "height":height})
                tab(1)
                revoke, grant = row("tasks.create"), row("tasks.manage")
                revoke_box, grant_box = revoke.get_by_role("checkbox"), grant.get_by_role("checkbox")
                center = form.locator(".editor-center")
                fixed = form.locator(".identity,.tabs,.tab,.form-footer")
                def layout():
                    return fixed.evaluate_all("""nodes => nodes.map(n => {
                        const {x,y,width,height}=n.getBoundingClientRect(); return [x,y,width,height]; })""")
                stationary = layout()
                dimensions = [r.bounding_box()["height"] for r in (revoke,grant)]
                confirmed = [r.locator(".grant-origin").inner_text() for r in (revoke,grant)]
                active = form.locator('.tab[aria-pressed="true"]')
                seam = active.evaluate("""n => {
                    const center=n.closest('form').querySelector('.editor-center');
                    const first=n.parentNode.querySelector('[aria-pressed="false"]');
                    return {gap:center.getBoundingClientRect().top - n.getBoundingClientRect().bottom,
                      border:getComputedStyle(n).borderBottomColor, fill:getComputedStyle(n).backgroundColor,
                      body:getComputedStyle(center).backgroundColor,
                      elevation:first.getBoundingClientRect().top - n.getBoundingClientRect().top}; }""")
                assert abs(seam["gap"]) < .1 and seam["fill"] == seam["border"] == seam["body"] and seam["elevation"] > 0, seam
                if theme == "light" and width == 1366:
                    first = row("notes.use").get_by_role("checkbox")
                    first.check(); count(1)
                    center.evaluate("n=>n.scrollTo(0,0)")
                    page.mouse.move(0,0)
                    take("web-folder-overview.png")
                    first.uncheck(); count(0)
                revoke_box.uncheck(); grant_box.check(); count(2)
                expect(revoke.locator(".change-marker")).to_be_visible()
                expect(grant.locator(".change-marker")).to_be_visible()
                for r in (revoke,grant):
                    expect(r.locator(".change-transition")).to_be_hidden()
                    expect(r.locator(".grant-projection")).to_be_hidden()
                assert confirmed == [r.locator(".grant-origin").inner_text() for r in (revoke,grant)]
                fill = grant_box.evaluate("n=>getComputedStyle(n).backgroundColor")
                ring = revoke_box.evaluate("n=>getComputedStyle(n).borderColor")
                assert fill == ("rgb(231, 187, 82)" if theme=="light" else "rgb(223, 182, 108)")
                assert ring == ("rgb(150, 113, 21)" if theme=="light" else "rgb(223, 182, 108)")
                assert revoke_box.evaluate("n=>getComputedStyle(n).backgroundColor") != fill
                assert dimensions == [r.bounding_box()["height"] for r in (revoke,grant)]
                center.evaluate("n=>n.scrollTo(0,n.scrollHeight)")
                assert center.evaluate("n=>n.scrollTop") > 0 and layout() == stationary, (theme, width)
                page.mouse.move(0,0)
                take(f"web-folder-{theme}-{width}.png")
                revoke_box.focus(); page.keyboard.press("Shift+Tab")
                tip = revoke.get_by_role("tooltip")
                expect(revoke.get_by_role("button", name="Незбережена зміна · Task Manager · Створення заявок")).to_be_focused()
                expect(tip).to_be_visible()
                expect(tip).to_contain_text("Буде відкликано")
                expect(tip).to_contain_text("Після збереження · Доступ є · " + group["name"])
                assert tip.get_attribute("id") in revoke_box.get_attribute("aria-describedby").split()
                if theme=="dark" and width==1366: take("web-folder-keyboard-hint.png")
                page.keyboard.press("Escape"); expect(tip).to_be_hidden()
                revoke_box.check(); grant_box.uncheck(); count(0)
                expect(revoke.locator(".change-marker")).to_be_hidden()
                assert layout() == stationary
                measurements.append({"theme":theme,"width":width,"grantRowHeights":dimensions,
                                     "rowHeightDrift":0,"headerTabFooterDrift":0,"seamGap":seam["gap"]})

            nav("@profile")
            for width, height in [(1366,820), (800,700), (390,625)]:
                page.set_viewport_size({"width":width, "height":height})
                expect(page.get_by_role("radiogroup", name="Тема оформлення")).to_be_visible()
                boxes = [page.locator(s).bounding_box() for s in
                    (".workspace", ".page-head", ".profile-stack", ".profile", ".appearance-section")]
                centers = [round(b["x"] + b["width"]/2, 2) for b in boxes]
                assert max(centers) - min(centers) <= 1 and boxes[2]["width"] <= 780
                measurements.append({"viewport":[width,height], "centers":centers})
                if width == 1366: take("web-profile-centered.png")
            page.set_viewport_size({"width":1366,"height":820})
            open_user()
            for theme in ("light","dark"):
                nav("@profile")
                page.get_by_role("radio",name="Світла" if theme=="light" else "Темна",exact=True).check()
                open_user()
                for width,height in ((1366,820),(390,625)):
                    check_folder(theme,width,height)
            page.set_viewport_size({"width":1366,"height":820})
            nav("@profile"); page.get_by_role("radio",name="Світла",exact=True).check()
            open_user()
            tab(1)
            create = row("tasks.create")
            permit = create.get_by_role("checkbox")
            if exercise_global_policy:
                assert login.startswith("qa-") and api("GET", "admin/access")["restricted"] is False
                member_session = api("POST", "auth/login", {"username":username, "password":user_password})
                member_headers = {"Authorization":"Bearer " + member_session["token"], "X-AdminCore-Api":"2"}
                permit.uncheck(); count(1)
                refresh = page.get_by_role("button", name="Оновити поточний екран")
                reason = "Користувацький доступ тимчасово обмежено"
                try:
                    api("PUT","admin/access",{"restricted":True}); refresh.click()
                    expect(create.locator(".grant-origin")).to_contain_text("Доступу немає · " + reason)
                    expect(create.locator(".grant-origin")).to_contain_text(group["name"])
                    expect(create.locator(".grant-projection")).to_contain_text("Доступу немає · " + reason)
                    count(1)
                    assert requests.get(origin + "/api/profile",headers=member_headers,timeout=12).status_code == 503
                    tab(2)
                    feature_row = form.locator('.feature-row:has([data-feature="tasks.create-entry"]) .row-copy small')
                    expect(feature_row).to_contain_text(reason)
                    tab(0); form.get_by_label("Адміністратор платформи",exact=True).check(); count(2)
                    tab(1); expect(create.locator(".grant-projection")).to_contain_text("Доступ є · Адміністратор")
                    expect(create.locator(".grant-origin")).to_contain_text(reason)
                    tab(2)
                    expect(feature_row).to_contain_text(reason)
                    expect(form.locator('.feature-row:has([data-feature="tasks.create-entry"]) .grant-projection')).to_contain_text("Після збереження · Дозволено · показувати")
                    tab(0); form.get_by_label("Адміністратор платформи",exact=True).uncheck()
                    tab(1); count(1)
                finally:
                    api("PUT","admin/access",{"restricted":False})
                refresh.click()
                expect(create.locator(".grant-projection")).to_contain_text("Доступ є · " + group["name"])
                assert requests.get(origin + "/api/profile",headers=member_headers,timeout=12).status_code == 200
                requests.post(origin+"/api/auth/logout",headers=member_headers,timeout=12).raise_for_status()
                permit.check(); count(0)
            count(0); permit.uncheck(); count(1)
            expect(create.locator(".change-marker")).to_be_visible()
            expect(create.locator(".grant-origin")).to_contain_text("Індивідуально")
            expect(create.locator(".grant-projection")).to_contain_text("Доступ є · " + group["name"])
            expect(create.locator(".change-transition")).to_contain_text("Буде відкликано")
            assert "tasks.create" in saved()["permissions"]
            create.scroll_into_view_if_needed()
            take("web-inherited-permission.png")
            nav("@groups")
            expect(guard.locator("details")).not_to_have_attribute("open", "")
            expect(guard.get_by_role("button", name="Залишитися")).to_be_focused()
            take("web-guard-collapsed.png")
            guard.locator("summary").focus(); page.keyboard.press("Enter")
            expect(guard.locator(".guard-change")).to_have_count(1)
            expect(guard.locator(".guard-change")).to_contain_text("Після збереження · Доступ є · " + group["name"])
            page.keyboard.press("Escape"); count(1)
            permit.check(); count(0)
            expect(create.locator(".change-marker")).to_be_hidden()
            expect(create.locator(".grant-projection")).to_be_hidden()
            tab(0)
            form.get_by_role("button",name="Вилучити з групи " + group["name"]).click()
            expect(form.locator("fieldset[data-changed]")).to_contain_text("Без груп")
            tab(1); permit.uncheck(); count(2)
            expect(create.locator(".grant-projection")).to_contain_text("Доступу немає")
            save(); count(0)
            assert "tasks.create" not in saved()["effectivePermissions"] and not saved()["groupIds"]
            permit.check(); count(1)
            expect(create.locator(".change-transition")).to_contain_text("Буде надано")
            save(); count(0)
            assert "tasks.create" in saved()["permissions"]
            nav("@profile")
            page.get_by_role("radio",name="Темна",exact=True).check()
            open_user()
            tab(0)
            form.get_by_label("Адміністратор платформи",exact=True).check()
            form.get_by_label("Контакти",exact=True).fill("Внутрішній 314")
            form.get_by_label("Примітки",exact=True).fill("Погодити графік")
            secret = secrets.token_urlsafe(28)
            password_field = form.get_by_label("Новий пароль (за потреби)",exact=True)
            password_row = password_field.locator("../..")
            before_height = password_row.bounding_box()["height"]
            password_field.fill(secret)
            expect(password_row.locator(".change-marker")).to_be_visible()
            assert password_row.bounding_box()["height"] == before_height
            password_row.locator(".setting-info").focus()
            secret_hint = password_row.get_by_role("tooltip")
            expect(secret_hint).to_contain_text("Чинний пароль → Новий пароль задано")
            assert secret not in secret_hint.inner_text()
            page.keyboard.press("Escape")
            tab(1)
            row("tasks.view").get_by_role("checkbox").uncheck()
            expect(permit).to_be_checked()
            expect(row("tasks.view").locator(".grant-projection")).to_contain_text("Доступ є · Адміністратор")
            for p in ("tasks.manage", "printers.view", "printers.manage", "printers.ingest", "notes.use"):
                row(p).get_by_role("checkbox").check()
            tab(2)
            feature = form.locator('[data-feature="tasks.create-entry"]')
            feature_height = feature.locator("..").bounding_box()["height"]
            feature.select_option("hide"); feature.select_option("default")
            expect(form.locator(".feature-row[data-changed]")).to_have_count(0)
            feature.select_option("hide")
            assert feature.locator("..").bounding_box()["height"] == feature_height
            expect(feature.locator("..").locator(".change-marker")).to_be_visible()
            count(11)
            nav("@groups")
            expect(guard.locator(".guard-details")).not_to_have_attribute("open","")
            guard.locator("summary").click()
            expect(guard.locator(".guard-change")).to_have_count(11)
            expect(guard.locator(".guard-change-list")).to_contain_text("Чинний пароль → Новий пароль задано")
            assert secret not in guard.inner_html() and password not in guard.inner_html()
            take("web-guard-expanded-dark.png")
            page.set_viewport_size({"width":360, "height":490})
            assert guard.locator(".guard-change-list").evaluate("e=>e.scrollHeight>e.clientHeight")
            guard.locator(".guard-change-list").evaluate("e=>e.scrollTop=e.scrollHeight")
            expect(guard.get_by_role("button",name="Зберегти та перейти")).to_be_in_viewport()
            b = guard.bounding_box()
            assert b["x"] >= 0 and b["x"]+b["width"] <= 360 and b["y"] >= 0 and b["y"]+b["height"] <= 491
            take("web-guard-narrow-dark.png")
            guard.get_by_role("button",name="Залишитися").click()
            page.set_viewport_size({"width":1366,"height":820})
            recent = saved()
            api("PUT", "admin/users/" + username, {"contact":"Оновлено адміністратором","revision":recent["revision"]})
            nav("@groups"); guard.get_by_role("button",name="Зберегти та перейти").click()
            expect(form.get_by_role("alert")).to_contain_text("Профіль змінився"); count(11)
            tab(0)
            assert form.get_by_label("Новий пароль (за потреби)",exact=True).input_value() == secret
            discard(); count(0)
            expect(form.get_by_label("Контакти",exact=True)).to_have_value("Оновлено адміністратором")
            expect(form.get_by_label("Новий пароль (за потреби)",exact=True)).to_have_value("")
            form.get_by_label("Контакти",exact=True).fill("Не застосовувати")
            nav("@groups"); guard.get_by_role("button",name="Не зберігати").click()
            assert saved()["contact"] == "Оновлено адміністратором"
            page.get_by_label("Пошук груп").fill(group["name"])
            page.locator(".access-group-row").filter(has_text=group["name"]).click()
            form.get_by_label("Назва групи", exact=True).fill("Координатори зміни · " + suffix)
            form.get_by_role("button", name="Бордо",exact=True).click()
            tab(1); row("tasks.create").get_by_role("checkbox").uncheck(); count(3)
            nav("@profile"); guard.locator("summary").click()
            expect(guard.locator(".guard-change")).to_have_count(3)
            expect(guard.locator(".guard-change-list")).to_contain_text("Налаштування групи")
            expect(guard.locator(".guard-change-list")).to_contain_text("Створення заявок")
            guard.get_by_role("button",name="Зберегти та перейти").click()
            expect(page.get_by_role("radiogroup", name="Тема оформлення")).to_be_visible()
            confirmed_group = next(g for g in api("GET","admin/groups") if g["id"] == group["id"])
            assert confirmed_group["permissions"] == ["tasks.view"] and confirmed_group["color"] == "#983754"

            # Vary the catalog only in this browser's response. Parallel guest tests keep their live modules.
            def unavailable(route):
                real = route.fetch()
                catalog = real.json()
                next(m for m in catalog if m["id"] == "notes")["enabled"] = False
                next(m for m in catalog if m["id"] == "printers")["available"] = False
                route.fulfill(response=real, json=catalog)
            page.route("**/api/admin/modules", unavailable)
            open_user(); tab(1)
            row("notes.use").get_by_role("checkbox").check()
            expect(row("notes.use").locator(".grant-projection")).to_contain_text("Доступу немає · Модуль вимкнено")
            row("printers.view").get_by_role("checkbox").check()
            expect(row("printers.view").locator(".grant-projection")).to_contain_text("Доступу немає · Модуль недоступний")
            page.unroute("**/api/admin/modules", unavailable)
            discard(); count(0)

            # Keep the committed insert, emulate an older server's empty 201 and one failed readback.
            pending_login = "readback-" + suffix
            posts, blocked_reads = [], []
            def partial_readback(route):
                if route.request.method == "POST":
                    real = route.fetch()
                    assert real.ok
                    posts.append(real.status)
                    route.fulfill(status=201, headers={"Content-Length":"0"}, body="")
                elif posts and not blocked_reads:
                    blocked_reads.append(True)
                    route.fulfill(status=503, json={"error":"Тимчасово немає відповіді"})
                else:
                    route.continue_()
            page.route("**/api/admin/users", partial_readback)
            form.page.get_by_role("button",name="Створити користувача",exact=True).click()
            form.get_by_label("Логін",exact=True).fill(pending_login)
            form.get_by_label("Пароль",exact=True).fill(secrets.token_urlsafe(24))
            save()
            expect(form.get_by_role("alert")).to_contain_text("Обліковий запис створено")
            count(0)
            expect(form.get_by_label("Пароль",exact=True)).to_have_value("")
            assert len([u for u in api("GET","admin/users") if u["username"] == pending_login]) == 1
            form.get_by_role("button",name="Оновити стан").click()
            expect(form.locator("h2")).to_have_text(pending_login)
            count(0)
            assert len(posts) == len(blocked_reads) == 1
            page.unroute("**/api/admin/users", partial_readback)
            assert not errors, errors
            browser.close()
    finally:
        current = next(g for g in api("GET","admin/groups") if g["id"] == group["id"])
        deleted = http.delete(origin+"/api/admin/groups/"+group["id"], headers={
            "X-Confirm-Group":group["id"], "X-Group-Revision":str(current["revision"])},timeout=12)
        assert deleted.status_code == 204
        api("POST","auth/logout")
        http.close()
    print(json.dumps(measurements, ensure_ascii=False))
    if exercise_global_policy:
        print("PASS global restriction and restore: blocked ordinary session HTTP 503/200, supported administrator bypass, truthful permission and visibility previews; retained unsaved grant and membership sources.")
    print("PASS authenticated Web, direct/inherited/admin grants, row and detail diffs, revert, conflict, three navigation actions, profile geometry, dark/light and narrow dialogs. Tested committed create with simulated failed readback and retry without duplicate POST. Offline catalog states verified with controlled browser responses.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("origin")
    parser.add_argument("--evidence", required=True, type=Path)
    parser.add_argument("--exercise-global-policy", action="store_true",
                        help="Briefly enable and restore global restriction on the dedicated, otherwise idle QA server")
    args = parser.parse_args()
    verify(args.origin.rstrip("/"), args.evidence, args.exercise_global_policy)
