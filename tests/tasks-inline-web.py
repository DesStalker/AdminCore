"""Real Chromium and PostgreSQL integration for inline Task Manager references. Loopback only."""
import argparse
import os
from pathlib import Path
import secrets
from urllib.parse import urlsplit

import requests
from playwright.sync_api import expect, sync_playwright


def test(server, screenshots, dark):
    assert urlsplit(server).hostname in ("localhost","127.0.0.1","::1")
    http=requests.Session()
    http.headers["X-AdminCore-Api"]="2"
    def api(method, path, body=None, actor=None, module=None):
        headers={"Authorization":"Bearer "+actor} if actor else {}
        if module:headers["X-AdminCore-Module-Version"]=versions[module]
        response=http.request(method,server+"/api/"+path,headers=headers,json=body,timeout=10,allow_redirects=False)
        assert response.ok,f"{path} returned {response.status_code}"
        return response.json() if response.content else None
    admin=api("POST","auth/login",{"username":os.environ["ADMINCORE_TEST_USERNAME"],
        "password":os.environ["ADMINCORE_TEST_PASSWORD"]})["token"]
    versions={m["id"]:m["version"] for m in api("GET","modules",actor=admin)}
    short=secrets.token_hex(4);login="inline-"+short;password=secrets.token_urlsafe(24)
    api("POST","admin/users",{"username":login,"password":password,"displayName":"Перевірка редактора",
        "permissions":["tasks.view","tasks.create","printers.view","reference-fixture.view"]},admin)
    key="inline-"+short
    longname=("Лабораторія @ "+short+" ").ljust(99,"а")+"🖨️ Кольоровий"
    api("POST","modules/printers/actions/register",{"id":key,"name":longname,"source":"simulator"},admin,"printers")
    room="Лабораторія 204";printer="Кольоровий МФП"
    try:
        with sync_playwright() as pw:
            browser=pw.chromium.launch()
            context=browser.new_context(viewport={"width":1260,"height":840},permissions=["clipboard-read","clipboard-write"])
            page=context.new_page()
            errors=[];page.on("pageerror",lambda e:errors.append(e.name))
            page.goto(server)
            target_theme="dark" if dark else "light"
            if page.locator("html").get_attribute("data-theme")!=target_theme:
                page.get_by_role("button",name="Змінити тему").click()
            page.get_by_label("Ім’я користувача").fill(login)
            page.get_by_label("Пароль",exact=True).fill(password)
            page.get_by_role("button",name="Увійти").click()
            def module(name):page.get_by_role("button",name=name,exact=True).click()
            module("Task Manager")
            panel=page.locator("ac-tasks")
            panel.get_by_role("button",name="Нова заявка").click()
            editor=panel.get_by_role("textbox",name="Опис заявки",exact=True)
            menu=panel.get_by_role("listbox")
            chips=editor.locator(".mention-token")
            def choose(query,name,mouse=False):
                page.keyboard.insert_text("@"+query)
                option=panel.get_by_role("option",name=name,exact=True)
                expect(option).to_be_visible()
                if mouse:option.click()
                else:editor.press("Enter")
                expect(chips.filter(has_text=name).first).to_be_visible()
            # Select via category, pointer and keyboard, re-edit the first object, and use Escape on an ordinary @.
            page.keyboard.insert_text("У приміщенні ")
            page.keyboard.insert_text("@")
            panel.get_by_role("option",name="Приміщення",exact=True).click()
            expect(panel.get_by_role("option",name=room,exact=True)).to_be_visible()
            editor.press("Enter");expect(chips).to_have_count(1)
            editor.press("Backspace")
            expect(chips).to_have_count(0)
            expect(editor).to_have_text("У приміщенні @"+room)
            expect(panel.get_by_role("option",name=room,exact=True)).to_be_visible()
            editor.press("Enter");expect(chips).to_have_count(1)
            page.keyboard.insert_text(" не друкує ")
            choose("sim-color",printer,mouse=True)
            assert chips.nth(0).locator("path").get_attribute("d")!=chips.nth(1).locator("path").get_attribute("d"),"Provider icons must differ"
            page.keyboard.insert_text(" після заміни паперу.")
            if screenshots:
                screenshots.mkdir(parents=True,exist_ok=True);page.evaluate("document.fonts.ready")
                if not dark:page.screenshot(path=screenshots/"tasks-web-inline.png")
                chips.nth(1).click();expect(panel.get_by_role("option",name=printer,exact=True)).to_be_visible()
                if dark:page.screenshot(path=screenshots/"tasks-web-reopen.png")
                editor.press("Enter");expect(chips).to_have_count(2)
            # Replace a middle mention through the keyboard without retyping its suffix.
            chips.nth(1).click()
            for _ in printer:editor.press("Shift+ArrowLeft")
            page.keyboard.insert_text("204")
            expect(panel.get_by_role("option",name=room,exact=True)).to_be_visible()
            editor.press("Enter");expect(chips.nth(1)).to_have_text("@"+room)
            assert editor.text_content().endswith(" після заміни паперу.")
            chips.nth(1).click()
            for _ in room:editor.press("Shift+ArrowLeft")
            page.keyboard.insert_text("sim-color")
            expect(panel.get_by_role("option",name=printer,exact=True)).to_be_visible()
            editor.press("Enter");expect(chips.nth(1)).to_have_text("@"+printer)
            editor.press("Home");page.keyboard.insert_text("📎 ");editor.press("End")
            page.keyboard.insert_text("; повторно ")
            choose("204",room)
            expect(chips).to_have_count(3)
            # Back/forward deletion with selection selects and removes an entire object; undo restores its identity.
            editor.press("Shift+ArrowLeft")
            editor.press("Delete");expect(chips).to_have_count(2)
            editor.press("Control+z");expect(chips).to_have_count(3)
            editor.press("Control+y");expect(chips).to_have_count(2)
            editor.press("Control+z");expect(chips).to_have_count(3)
            editor.press("End");page.keyboard.insert_text(" ")
            choose(key,longname,mouse=True)
            editor.press("Backspace")
            expect(panel.get_by_role("option",name=longname,exact=True)).to_be_visible()
            expect(editor).to_contain_text("@"+longname);expect(chips).to_have_count(3)
            # Clicking another suggestion and undoing the plain edit never leaves an orphan ref.
            editor.press("Enter");expect(chips).to_have_count(4)
            editor.press("Shift+ArrowLeft");editor.press("Delete");expect(chips).to_have_count(3)
            editor.press("End");editor.press("Enter")
            await_text="Контакт: a@b.example <важливо>."
            page.evaluate("text=>navigator.clipboard.writeText(text)",await_text)
            editor.press("Control+v");expect(editor).to_contain_text(await_text)
            assert editor.text_content().endswith("\n"+await_text),"Paste landed before the requested newline"
            expect(menu).to_be_hidden();expect(chips).to_have_count(3)
            # Chromium's IME path commits real Unicode input at the insertion point.
            editor.press("End");session=context.new_cdp_session(page)
            session.send("Input.imeSetComposition",{"text":"入力","selectionStart":2,"selectionEnd":2})
            session.send("Input.insertText",{"text":"入力済"})
            expect(editor).to_contain_text("入力済")
            # Source name is never inferred from plain text pasted by a user.
            page.keyboard.insert_text(" Назва "+room+".")
            before=editor.text_content();expect(chips).to_have_count(3)
            panel.get_by_role("radio",name="Високий").check()
            page.get_by_role("button",name="Оновити поточний екран").click();expect(editor).to_have_text(before)
            panel.get_by_role("button",name="До списку").click()
            panel.get_by_role("button",name="Продовжити чернетку").click()
            expect(editor).to_have_text(before);expect(chips).to_have_count(3)
            expect(panel.get_by_role("radio",name="Високий")).to_be_checked()
            # Clicking the second mention and undoing its expansion retains the surrounding words.
            chips.nth(1).click();expect(chips).to_have_count(2)
            editor.press("Escape");expect(menu).to_be_hidden()
            editor.press("Control+z");expect(chips).to_have_count(3)
            assert editor.text_content()==before
            with page.expect_response(lambda r:r.url.endswith("/modules/tasks/actions/create") and r.ok) as response:
                panel.get_by_role("button",name="Створити заявку").click()
            ticket_id=response.value.json()["id"]
            expect(panel.locator(".prose .mention-token")).to_have_count(3)
            t=api("POST","modules/tasks/actions/get",{"id":ticket_id},admin,"tasks")["ticket"]
            assert t["description"]==before and t["priority"]=="high" and len(t["references"])==2
            assert [r["entityType"] for r in t["mentions"]]==["room","printer","room"]
            chars=t["description"].encode("utf-16-le")
            for span in t["mentions"]:
                ref=next(r for r in t["references"] if r["moduleId"]==span["moduleId"] and r["entityType"]==span["entityType"] and r["entityId"]==span["entityId"])
                assert chars[span["start"]*2:(span["start"]+span["length"])*2].decode("utf-16-le")=="@"+ref["displayName"]
                assert ref["icon"] in {"building","printer"}
            # A selected range crossing a prefilled chip should replace its structured identity.
            module("Printer Monitoring");monitor=page.locator("ac-printers")
            monitor.locator('button[data-id="sim-color-03"]').click()
            monitor.locator(".hero-ctas button").click()
            expect(chips).to_have_count(1);expect(chips).to_have_text("@"+printer)
            editor.press("Control+a");page.keyboard.insert_text("Звичайна заявка без посилань")
            expect(chips).to_have_count(0)
            with page.expect_response(lambda r:r.url.endswith("/modules/tasks/actions/create") and r.ok) as plain:
                panel.get_by_role("button",name="Створити заявку").click()
            saved=api("POST","modules/tasks/actions/get",{"id":plain.value.json()["id"]},admin,"tasks")["ticket"]
            assert saved["mentions"]==saved["references"]==[]
            assert not errors,errors
            page.get_by_role("button",name="Вийти").click();browser.close()
            print("PASS real Chromium picked two providers, Backspace/click reopened search, long Unicode name with @, repeated mentions, atomic delete/undo/redo, plain clipboard, IME, global refresh, draft reopen and Printer prefill")
            print("PASS saved PostgreSQL tickets contain three exact UTF-16 spans / two canonical references with icons and zero references after replacing prefill")
    finally:
        api("POST","auth/logout",actor=admin)


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("--server",required=True)
    p.add_argument("--screenshots",type=Path);p.add_argument("--dark",action="store_true")
    args=p.parse_args();test(args.server.rstrip("/"),args.screenshots,args.dark)
