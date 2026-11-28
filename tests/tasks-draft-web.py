"""Exercise the Task Manager draft and actual navigation guard in Chromium on a local restore."""
import argparse
import os
from pathlib import Path
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


def run(server, evidence):
    assert urlsplit(server).hostname in {"localhost","127.0.0.1","::1"}
    with sync_playwright() as playwright:
        browser=playwright.chromium.launch()
        page=browser.new_page(viewport={"width":1190,"height":790})
        page.goto(server)
        page.get_by_label("Ім’я користувача").fill(os.environ["ADMINCORE_TEST_USERNAME"])
        try:
            page.get_by_label("Пароль",exact=True).fill(os.environ["ADMINCORE_TEST_PASSWORD"])
        except Exception:
            raise RuntimeError("Cannot populate the password field") from None
        page.get_by_role("button",name="Увійти").click()
        tasks=page.get_by_role("button",name="Task Manager",exact=True)
        notes=page.get_by_role("button",name="Notes",exact=True)
        panel=page.locator("ac-tasks")
        new=panel.get_by_role("button",name="Нова заявка")
        badge=panel.get_by_text("Чернетка",exact=True)
        editor=panel.get_by_role("textbox",name="Опис заявки")
        stay=page.get_by_role("button",name="Продовжити редагування")
        leave=page.get_by_role("button",name="Вийти без збереження")
        tasks.click();new.click();expect(badge).to_be_hidden()
        panel.get_by_role("radio",name="Високий").check();expect(badge).to_be_visible()
        panel.get_by_role("radio",name="Звичайний").check();expect(badge).to_be_hidden()
        notes.click();expect(panel).to_have_count(0)
        tasks.click();new.click()
        text="Плановий огляд друку після заміни картриджа"
        editor.fill(text);expect(badge).to_be_visible()
        badge.focus()
        assert "перезавантаження" in badge.get_attribute("aria-description")
        assert badge.evaluate("e=>e.parentElement.querySelector('h2').textContent")== "Нова заявка"
        if evidence:
            evidence.mkdir(exist_ok=True,parents=True)
            badge.hover()
            assert "перезавантаження" in badge.evaluate("e=>getComputedStyle(e,'::after').content")
            page.screenshot(path=evidence/"tasks-web-draft.png")
        panel.get_by_role("button",name="До списку").click()
        recover=panel.get_by_role("button",name="Продовжити чернетку");expect(recover).to_be_visible()
        notes.click();expect(stay).to_be_visible();stay.click();recover.click()
        expect(editor).to_have_text(text)
        # Chromium requires a real user activation to display a beforeunload confirmation.
        dialogs=[]
        def dismiss(dialog):
            dialogs.append(dialog.type);dialog.dismiss()
        page.once("dialog",dismiss)
        page.evaluate("setTimeout(()=>location.reload(),0)")
        page.wait_for_function("document.visibilityState==='visible'")
        expect(editor).to_have_text(text)
        for _ in range(30):
            if dialogs:break
            page.wait_for_timeout(50)
        assert dialogs==["beforeunload"],dialogs
        notes.click();leave.click();expect(panel).to_have_count(0)
        tasks.click();new.click();expect(badge).to_be_hidden();expect(editor).to_have_text("")
        panel.get_by_role("button",name="До списку").click()
        ticket=panel.locator("button.ticket").first;ticket.click()
        comment=panel.locator("textarea")
        comment.fill("Незбережений коментар техніка")
        panel.get_by_role("button",name="До списку").click();notes.click();stay.click()
        ticket.click();expect(comment).to_have_value("Незбережений коментар техніка")
        comment.fill("");notes.click();expect(panel).to_have_count(0)
        browser.close()
        print("PASS actual Web draft badge, reset, internal restore, blocked refresh, keep and discard on module change.")


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server",required=True)
    parser.add_argument("--evidence",type=Path)
    args=parser.parse_args()
    run(args.server,args.evidence)
