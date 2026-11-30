"""Verify the native QA read in Chromium for RC.4 or its RC.4.1 compact popover."""
import argparse
import json
import os
import secrets
import uuid
from pathlib import Path

import requests
from playwright.sync_api import expect, sync_playwright

def verify(result_path, evidence):
    native = json.loads(result_path.read_text(encoding="utf-8-sig"))
    run_id = uuid.UUID(native["runId"])
    username = "qa-bell-" + run_id.hex[:8]
    delivery = native["windowsDelivery"]
    compact = delivery["kind"] == "created_unassigned"
    origin = "http://127.0.0.1:51835" if compact else "http://127.0.0.1:51834"
    evidence = evidence or Path("docs/evidence/" + ("rc4.1" if compact else "rc4") + "/cross-client")
    message_id = str(uuid.UUID(delivery["message"]))
    task_id = str(delivery["task"])
    assert native["status"] == "passed" and delivery["source"] == "tasks"
    native_check = "separate-read-and-open" if compact else "native-center"
    assert any(c["name"] == native_check and c["status"] == "passed" for c in native["checks"])
    evidence.mkdir(exist_ok=True, parents=True)
    http = requests.Session()
    http.headers["X-AdminCore-Api"] = "2"

    def api(method, path, data=None):
        response = http.request(method, origin + "/api/" + path, json=data, allow_redirects=False, timeout=15)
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
        needed=["tasks.view","notifications.view"]
        if compact: needed.append("tasks.manage")
        api("PUT", path, {"revision":account["revision"], "active":True,
                          "permissions":needed, "password":password})
        with sync_playwright() as pw:
            browser = pw.chromium.launch(headless=True)
            page = browser.new_page(viewport={"width":1366,"height":820}, locale="uk-UA", color_scheme="light")
            errors, modifications = [], []
            page.on("pageerror", lambda err: errors.append(str(err)))
            def watch(request):
                if "/modules/notifications/actions/" in request.url and request.url.rsplit("/",1)[1] in ("open","read","read-all"):
                    modifications.append(request.url.rsplit("/",1)[1])
            page.on("request", watch)
            page.goto(origin)
            page.get_by_label("Ім’я користувача").fill(username)
            page.get_by_label("Пароль",exact=True).fill(password)
            page.get_by_role("button",name="Увійти",exact=True).click()
            bell = page.locator('.extension-trigger > button[aria-label^="Сповіщення"]')
            expect(bell).to_be_visible(timeout=20000)
            pop = page.get_by_role("dialog",name="Сповіщення",exact=True)
            def listed(response, kind, limit=20, offset=0):
                return (response.url.endswith("/api/modules/notifications/actions/list")
                        and response.request.post_data_json == {"filter":kind,"offset":offset,"limit":limit})
            if compact:
                with page.expect_response(lambda r:listed(r,"unread",24)) as unread_batch:
                    bell.click()
                assert unread_batch.value.ok and all(x["id"]!=message_id for x in unread_batch.value.json()["items"])
                expect(pop.locator(f'button[data-focus="open-{message_id}"]')).to_have_count(0)
                page.screenshot(path=evidence/"bell-after-native-read.png",animations="disabled")
            else:
                bell.click()
            with page.expect_response(lambda r: listed(r,"all")) as all_response:
                pop.get_by_role("button",name="Уся історія сповіщень" if compact else "Уся історія",exact=True).click()
            assert all_response.value.ok
            all_items = all_response.value.json()
            component = page.locator('.body ac-notifications[data-extension-instance="content"]')
            match = next((i for i in all_items["items"] if i["id"] == message_id),None)
            for offset in range(20,all_items["total"],20):
                if match: break
                with page.expect_response(lambda r:listed(r,"all",offset=offset)) as later:
                    component.get_by_role("button",name="Далі",exact=True).click()
                assert later.value.ok
                match=next((i for i in later.value.json()["items"] if i["id"]==message_id),None)
            assert match, "The native-read message was missing from all pages of real history"
            assert match["read"] and match["kind"]==delivery["kind"] and str(match["objectId"])==task_id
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
    proof={"nativeRun":str(run_id), "nativeCheck":native_check, "account":username,
           "inboxId":message_id, "source":match["source"], "kind":match["kind"], "task":task_id,
           "browser":"Chromium Headless", "webAllRead":match["read"], "webReadRow":True,
           "webUnreadContainedMessage":False, "webReadMutations":modifications, "pageErrors":errors,
           "originalPermissionsRestored":True, "accountDeactivated":True}
    if compact: proof["nativeReadExcludedFromBell"]=True
    (evidence / "cross-client.json").write_text(json.dumps(proof,ensure_ascii=False,indent=2)+"\n", encoding="utf-8")
    print("PASS native read state visible in real Web history and excluded from unread; restored test account", flush=True)


if __name__ == "__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("native_result",type=Path)
    parser.add_argument("--evidence",type=Path)
    args=parser.parse_args()
    verify(args.native_result,args.evidence)
