"""Confirm a completed native RC.4 QA read against the same inbox in Chromium."""
import argparse
import json
import os
import secrets
import uuid
from pathlib import Path

import requests
from playwright.sync_api import expect, sync_playwright

ORIGIN = "http://127.0.0.1:51834"


def verify(result_path, evidence):
    native = json.loads(result_path.read_text(encoding="utf-8-sig"))
    run_id = uuid.UUID(native["runId"])
    username = "qa-bell-" + run_id.hex[:8]
    delivery = native["windowsDelivery"]
    message_id = str(uuid.UUID(delivery["message"]))
    task_id = str(delivery["task"])
    assert native["status"] == "passed" and delivery["source"] == "tasks"
    assert any(c["name"] == "native-center" and c["status"] == "passed" for c in native["checks"])
    evidence.mkdir(exist_ok=True, parents=True)
    http = requests.Session()
    http.headers["X-AdminCore-Api"] = "2"

    def api(method, path, data=None):
        response = http.request(method, ORIGIN + "/api/" + path, json=data, allow_redirects=False, timeout=15)
        response.raise_for_status()
        return response.json() if response.content else None

    session = api("POST", "auth/login", {"username": os.environ["ADMINCORE_QA_LOGIN"],
                                        "password": os.environ["ADMINCORE_QA_PASSWORD"]})
    http.headers["Authorization"] = "Bearer " + session["token"]
    account = next(u for u in api("GET", "admin/users") if u["username"] == username)
    assert not account["active"] and not account["isAdmin"] and not account["groupIds"]
    original = account["permissions"]
    password = secrets.token_urlsafe(32)
    path = "admin/users/" + username
    try:
        api("PUT", path, {"revision":account["revision"], "active":True,
                          "permissions":["tasks.view","notifications.view"], "password":password})
        with sync_playwright() as pw:
            browser = pw.chromium.launch(headless=True)
            page = browser.new_page(viewport={"width":1366,"height":820}, locale="uk-UA", color_scheme="light")
            errors, modifications = [], []
            page.on("pageerror", lambda err: errors.append(str(err)))
            def watch(request):
                if "/modules/notifications/actions/" in request.url and request.url.rsplit("/",1)[1] in ("open","read","read-all"):
                    modifications.append(request.url.rsplit("/",1)[1])
            page.on("request", watch)
            page.goto(ORIGIN)
            page.get_by_label("Ім’я користувача").fill(username)
            page.get_by_label("Пароль",exact=True).fill(password)
            page.get_by_role("button",name="Увійти",exact=True).click()
            bell = page.locator(".extension-trigger > button").first
            expect(bell).to_be_visible(timeout=20000)
            bell.click()
            pop = page.get_by_role("dialog",name="Сповіщення",exact=True)
            def listed(response, kind):
                return (response.url.endswith("/api/modules/notifications/actions/list")
                        and response.request.post_data_json == {"filter":kind,"offset":0,"limit":20})
            with page.expect_response(lambda r: listed(r,"all")) as all_response:
                pop.get_by_role("button",name="Уся історія",exact=True).click()
            assert all_response.value.ok
            all_items = all_response.value.json()
            match = next(i for i in all_items["items"] if i["id"] == message_id)
            assert match["read"] and match["kind"]==delivery["kind"] and str(match["objectId"])==task_id
            component = page.locator('.body ac-notifications[data-extension-instance="content"]')
            link = component.locator(f'button[data-focus="open-{message_id}"]')
            expect(link).to_be_visible()
            read_row = component.locator(f'article:not(.unread):has(button[data-focus="open-{message_id}"])')
            expect(read_row).to_have_count(1)
            expect(read_row.get_by_text(match["title"],exact=True)).to_be_visible()
            expect(read_row.locator(".mark")).to_have_count(0)
            page.screenshot(path=evidence / "web-read-after-desktop.png",animations="disabled")
            with page.expect_response(lambda r: listed(r,"unread")) as unread_response:
                component.get_by_role("button",name="Непрочитані",exact=True).click()
            assert unread_response.value.ok and all(i["id"] != message_id for i in unread_response.value.json()["items"])
            expect(component.get_by_role("button",name="Непрочитані",exact=True)).to_have_attribute("aria-pressed","true")
            expect(link).to_have_count(0)
            page.screenshot(path=evidence / "web-unread-after-desktop.png",animations="disabled")
            assert not errors and not modifications, (errors,modifications)
            browser.close()
    finally:
        restored = api("PUT",path,{"active":False,"permissions":original})
        assert not restored["active"] and set(restored["permissions"])==set(original)
        api("POST","auth/logout")
    proof={"nativeRun":str(run_id), "nativeCheck":"native-center", "account":username,
           "inboxId":message_id, "source":match["source"], "kind":match["kind"], "task":task_id,
           "browser":"Chromium Headless", "webAllRead":match["read"], "webReadRow":True,
           "webUnreadContainedMessage":False, "webReadMutations":modifications, "pageErrors":errors,
           "originalPermissionsRestored":True, "accountDeactivated":True}
    (evidence / "cross-client.json").write_text(json.dumps(proof,ensure_ascii=False,indent=2)+"\n", encoding="utf-8")
    print("PASS native read state visible in real Web history and excluded from unread; restored test account", flush=True)


if __name__ == "__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("native_result",type=Path)
    parser.add_argument("--evidence",type=Path,default=Path("docs/evidence/rc4/cross-client"))
    args=parser.parse_args()
    verify(args.native_result,args.evidence)
