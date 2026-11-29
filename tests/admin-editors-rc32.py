"""Exercise the account/group editors in Chromium against a disposable PostgreSQL restore."""
import argparse
import configparser
import json
import os
from pathlib import Path
import secrets
from urllib.parse import urlsplit

import requests
from playwright.sync_api import expect, sync_playwright


def verify(origin, evidence):
    assert urlsplit(origin).hostname in ("localhost", "127.0.0.1", "::1")
    if "ADMINCORE_QA_LOGIN" in os.environ:
        operator = {"login": os.environ["ADMINCORE_QA_LOGIN"], "password": os.environ["ADMINCORE_QA_PASSWORD"]}
    else:
        config = configparser.ConfigParser(interpolation=None)
        config.read_string("[connection]\n" + Path("credentials.txt").read_text(encoding="utf-8-sig"))
        operator = config["operator"]
    http = requests.Session()
    http.headers["X-AdminCore-Api"] = "2"

    def api(method, path, body=None):
        response = http.request(method, origin + "/api/" + path, json=body, timeout=12, allow_redirects=False)
        assert response.ok, (method, path, response.status_code)
        return response.json() if response.content else None

    http.headers["Authorization"] = "Bearer " + api("POST", "auth/login", {
        "username": operator["login"], "password": operator["password"]})["token"]
    key = "editor-" + secrets.token_hex(3)
    first, second = key + "-01", key + "-02"
    people = ["Координатор лабораторії", "Диспетчер обладнання"]
    for username, name in zip((first, second), people):
        api("POST", "admin/users", {"username": username, "displayName": name,
            "password": secrets.token_urlsafe(28), "permissions": ["tasks.view"]})
    api("PUT", "admin/users/" + second, {"active": False})
    group_name = "Група лабораторії · " + key[-6:]
    group = api("POST", "admin/groups", {"name": group_name, "color": "#336fa0", "permissions": []})
    spare = api("POST", "admin/groups", {"name": "Читачі · " + key[-6:], "color": "#7653a8", "permissions": []})
    geom = []
    if evidence:
        evidence.mkdir(parents=True, exist_ok=True)

    def fresh_user():
        return next(u for u in api("GET", "admin/users") if u["username"] == first)

    def fresh_group():
        return next(g for g in api("GET", "admin/groups") if g["id"] == group["id"])

    try:
        with sync_playwright() as pw:
            browser = pw.chromium.launch()
            ctx = browser.new_context(viewport={"width": 1280, "height": 800}, color_scheme="light")
            page = ctx.new_page()
            errors = []
            page.on("pageerror", lambda e: errors.append(type(e).__name__))
            page.goto(origin)
            page.get_by_label("Ім’я користувача").fill(operator["login"])
            try: page.get_by_label("Пароль", exact=True).fill(operator["password"])
            except Exception: raise RuntimeError("Could not populate the protected field") from None
            page.get_by_role("button", name="Увійти", exact=True).click()
            expect(page.locator(".connection")).to_be_visible()
            page.evaluate("document.fonts.ready")
            form = page.locator(".user-form")
            state = form.locator(".edit-state")
            save = form.locator('button[type="submit"]')
            cancel = form.get_by_role("button", name="Скасувати зміни", exact=True)
            guard = page.get_by_role("dialog", name="Незбережені зміни")

            def nav(id):
                button = page.locator('[data-view="' + id + '"]')
                if not button.is_visible(): page.get_by_role("button",name="Меню",exact=True).click()
                button.click()

            def tab(index):
                form.locator(".tabs button").nth(index).click()

            def count(n, badges=None):
                expect(state).to_have_attribute("data-count", str(n))
                if badges is not None:
                    assert [int(x) for x in form.locator(".edit-counter").all_text_contents()] == badges
                if n: expect(save).to_be_enabled()
                else: expect(save).to_be_disabled()

            def profile():
                nav("@users")
                page.get_by_label("Пошук користувачів").fill(key)
                page.locator(".user-row").filter(has_text=first).click()
                expect(form.locator("h2")).to_have_text(people[0])

            def take(name):
                if evidence: page.screenshot(path=evidence / name, animations="disabled")

            def measure(width, height, theme, dpr=1):
                cdp = ctx.new_cdp_session(page)
                cdp.send("Emulation.setDeviceMetricsOverride", {
                    "mobile": False, "width": width, "height": height, "deviceScaleFactor": dpr})
                positions = []
                for i in range(3):
                    tab(i)
                    pane = form.locator(".editor-center")
                    footer = form.locator(".form-footer")
                    box = footer.bounding_box()
                    positions.append(round(box["y"], 2))
                    assert box["y"] + box["height"] <= height + 1
                    before = pane.evaluate("n=>n.clientHeight")
                    assert before > 38, (theme,width,height,before)
                    pane.evaluate("n=>n.scrollTop=n.scrollHeight")
                    assert abs(footer.bounding_box()["y"] - box["y"]) < 1
                    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth + 1")
                    if i == 1: assert pane.evaluate("n=>n.scrollHeight > n.clientHeight")
                    if i == 2:
                        select = form.locator("select[data-feature]").first
                        ok = select.evaluate("""n => {const s=getComputedStyle(n), c=document.createElement('canvas').getContext('2d');
                          c.font=s.font;return c.measureText(n.selectedOptions[0].text).width+parseFloat(s.paddingLeft)+22 <= n.clientWidth}""")
                        assert ok, (theme, width, "select too narrow")
                assert max(positions) - min(positions) < 1, (width,height,positions)
                geom.append({"theme":theme, "cssViewport":[width,height],"deviceScaleFactor":dpr,"profilePermissionsVisibilityY":positions})
                cdp.send("Emulation.clearDeviceMetricsOverride"); cdp.detach()

            profile(); count(0)
            inactive = page.locator(".user-row").filter(has_text=second)
            expect(inactive).to_contain_text(people[1])
            expect(inactive).to_contain_text("Користувач")
            expect(inactive).to_contain_text("Неактивний")
            for g in (group, spare):
                form.get_by_role("button",name="Додати групу").click()
                page.get_by_role("dialog").get_by_role("button",name=g["name"],exact=True).click()
                count(1,[1,0,0])
            for g in (group, spare):
                form.get_by_role("button",name="Вилучити з групи "+g["name"]).click()
            count(0)
            contact = form.get_by_label("Контакти", exact=True)
            contact.fill("Внутрішній 204"); count(1, [1,0,0])
            tab(1)
            permit = form.locator('[data-permission="tasks.create"]')
            permit.check(); count(2, [1,1,0])
            tab(2)
            feature = form.locator('[data-feature="tasks.create-entry"]')
            feature.select_option("hide"); count(3, [1,1,1])
            expect(form.get_by_role("dialog")).to_have_count(0)
            tab(0); contact.fill(""); count(2,[0,1,1]); contact.fill("Внутрішній 204")
            expect(page.locator(".user-row").filter(has_text=first)).not_to_contain_text("Неактивний")
            for dims in [(1280,800,1),(820,615,1),(390,625,1),(1024,560,1.25)]:
                measure(dims[0], dims[1],"light",dims[2])
            tab(0); take("web-admin-profile.png")
            tab(1); take("web-admin-permissions.png")
            tab(2); take("web-admin-visibility.png")
            assert fresh_user()["contact"] == "" and fresh_user()["featureVisibility"] == {}
            inactive.click()
            expect(guard).to_contain_text("3")
            guard.get_by_role("button",name="Залишитися").click(); count(3)
            nav("tasks"); expect(guard).to_be_visible()
            guard.get_by_role("button",name="Залишитися").click()
            page.get_by_role("button",name="Вийти",exact=True).click(); expect(guard).to_be_visible()
            guard.get_by_role("button",name="Залишитися").click()
            with page.expect_event("dialog") as beforeunload:
                page.evaluate("setTimeout(()=>location.reload(), 20)")
            assert beforeunload.value.type == "beforeunload"
            beforeunload.value.dismiss()
            count(3)
            # While the real update is pending, the form is locked and a second submit cannot send a duplicate.
            submits = []
            path = "**/api/admin/users/" + first
            def hold(route):
                if route.request.method == "PUT":
                    submits.append(route.request.post_data_json["revision"])
                    assert save.is_disabled() and cancel.is_disabled()
                    assert form.locator(".editor-center").evaluate("n=>n.inert")
                    form.evaluate("n => n.requestSubmit()")
                route.continue_()
            page.route(path, hold)
            save.click(); count(0)
            page.unroute(path,hold)
            record = fresh_user()
            assert len(submits) == 1 and record["contact"] == "Внутрішній 204" and record["featureVisibility"] == {"tasks.create-entry": False}
            assert record["permissions"] == ["tasks.create","tasks.view"]
            tab(0); contact.fill("Локальне значення")
            api("PUT", "admin/users/"+first, {"contact":"Інший адміністратор", "revision":record["revision"]})
            nav("@groups"); guard.get_by_role("button",name="Зберегти та перейти").click()
            expect(form.get_by_role("alert")).to_contain_text("Профіль змінився")
            expect(contact).to_have_value("Локальне значення"); count(1)
            page.get_by_role("button",name="Оновити поточний екран").click()
            expect(contact).to_have_value("Локальне значення")
            cancel.click(); count(0); expect(contact).to_have_value("Інший адміністратор")
            checkbox=form.get_by_label("Активний обліковий запис", exact=True)
            row=page.locator(".user-row").filter(has_text=first)
            checkbox.uncheck(); count(1); expect(row).not_to_contain_text("Неактивний")
            save.click(); count(0); expect(row).to_contain_text("Неактивний")
            assert not fresh_user()["active"]
            checkbox.check(); save.click(); count(0); expect(row).not_to_contain_text("Неактивний")
            assert fresh_user()["active"]
            contact.fill("Відкинути"); inactive.click()
            guard.get_by_role("button",name="Не зберігати").click()
            expect(form.locator("h2")).to_have_text(people[1]); count(0)
            assert fresh_user()["contact"] == "Інший адміністратор"

            nav("@profile"); page.get_by_role("radio",name="Темна",exact=True).check()
            profile()
            for dims in [(1440,900,1),(920,620,1),(390,625,1.25)]:
                measure(dims[0],dims[1],"dark",dims[2])
            nav("@groups")
            page.get_by_label("Пошук груп").fill(key[-6:])
            page.locator(".access-group-row").filter(has_text=group_name).click()
            name = form.get_by_label("Назва групи", exact=True)
            name.fill("Чергові лабораторії"); form.get_by_role("button",name="Бордо").click()
            tab(1); group_grant = form.locator('[data-permission="tasks.view"]')
            group_grant.check(); count(3,[2,1]); group_grant.uncheck(); count(2,[2,0]); group_grant.check()
            page.locator(".access-group-row").filter(has_text=spare["name"]).click()
            expect(guard).to_contain_text("3"); take("web-admin-guard-dark.png")
            guard.get_by_role("button",name="Залишитися").click()
            assert fresh_group()["permissions"] == []
            api("PUT","admin/groups/"+group["id"],{"name":group_name,"color":"#26777c","permissions":[],"revision":group["revision"]})
            nav("@users"); guard.get_by_role("button",name="Зберегти та перейти").click()
            expect(form.get_by_role("alert")).to_contain_text("Групу змінено"); count(3)
            cancel.click(); count(0); tab(0); expect(form.get_by_label("Колір тегу", exact=True)).to_have_value("#26777c")
            name.fill(spare["name"])
            save.click()
            expect(form.get_by_role("alert")).to_contain_text("вже існує")
            count(1); expect(name).to_have_value(spare["name"])
            name.fill("Архів лабораторії · "+key[-6:]); tab(1); group_grant.check()
            nav("@users"); guard.get_by_role("button",name="Зберегти та перейти").click()
            expect(page.get_by_label("Пошук користувачів")).to_be_visible()
            updated=fresh_group()
            assert updated["permissions"] == ["tasks.view"] and updated["name"].startswith("Архів")
            assert not errors, errors
            browser.close()
    finally:
        for g in (group,spare):
            current=next(x for x in api("GET","admin/groups") if x["id"] == g["id"])
            res=http.delete(origin+"/api/admin/groups/"+g["id"], headers={"X-Confirm-Group":g["id"],"X-Group-Revision":str(current["revision"])})
            assert res.status_code==204
        api("POST","auth/logout")
        http.close()
    print(json.dumps(geom,ensure_ascii=False))
    print("PASS real Chromium, exact cross-tab counts, stationary footer, readable select, native reload warning, three-way navigation, atomic writes, rejection/recovery, inactive directory and group revision.")


if __name__ == "__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("origin"); p.add_argument("--evidence",type=Path)
    args=p.parse_args();verify(args.origin.rstrip("/"),args.evidence)
