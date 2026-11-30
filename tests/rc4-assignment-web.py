"""Open the assignment settings in a real headless browser on a disposable RC.4 server."""
import argparse
from pathlib import Path
import runpy
import secrets
import tempfile

from playwright.sync_api import expect, sync_playwright


def exercise(lab, screenshot):
    lab.start()
    admin=lab.login("qaadmin",lab.admin_password)
    lab.install(admin,"Tasks")
    password=secrets.token_urlsafe(24)
    lab.api("POST","/api/admin/users",admin, dict(username="support",displayName="Ірина Савчук",
            password=password,permissions=["tasks.view","tasks.manage"]),status=201)
    lab.api("POST","/api/admin/users",admin, dict(username="author",password=password,
            permissions=["tasks.view","tasks.create"]),status=201)
    author=lab.login("author",password)
    with sync_playwright() as pw:
        browser=pw.chromium.launch(headless=True)
        page=browser.new_page(viewport={"width":1240,"height":780},locale="uk-UA",color_scheme="light")
        page.goto("http://127.0.0.1:"+lab.http)
        page.get_by_label("Ім’я користувача").fill("support")
        page.get_by_label("Пароль",exact=True).fill(password)
        page.get_by_role("button",name="Увійти",exact=True).click()
        module=page.locator("ac-tasks")
        module.get_by_role("button",name="Правила призначення").click()
        mode=module.get_by_label("Режим призначення")
        expect(mode).to_have_value("manual")
        mode.select_option("fixed")
        who=module.get_by_label("Відповідальний",exact=True)
        if who.count()==1 and who.evaluate("node => node.tagName")== "SELECT":
            who.select_option("support")
        else:
            module.locator(".staff-fallback summary").click()
            module.get_by_role("radio",name="Ірина Савчук (support)").check()
        module.get_by_role("button",name="Зберегти",exact=True).click()
        expect(module.get_by_role("status")).to_have_text("Правило збережено.")
        ticket=lab.action(author,"tasks","create",dict(description="Перевірка призначення",priority="normal"))
        detail=lab.action(author,"tasks","get",ticket)
        assert detail["ticket"]["assignee"]=="support" and detail["history"][-1]["kind"]=="auto_assignee"
        module.get_by_role("button",name="До списку").click()
        module.get_by_role("button",name="Правила призначення").click()
        expect(mode).to_have_value("fixed")
        page.evaluate("document.fonts.ready")
        screenshot.parent.mkdir(parents=True,exist_ok=True)
        page.screenshot(path=screenshot,animations="disabled")
        mode.select_option("manual")
        module.get_by_role("button",name="Зберегти",exact=True).click()
        expect(module.get_by_role("status")).to_have_text("Правило збережено.")
        q=lab.action(author,"tasks","create",dict(description="Ручне призначення",priority="normal"))
        assert lab.action(author,"tasks","get",q)["ticket"]["assignee"] is None
        browser.close()
        print("PASS headless Web manager saved fixed and manual modes; new tickets obeyed each rule.")


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("server",type=Path)
    parser.add_argument("packages",type=Path)
    parser.add_argument("screenshot",type=Path)
    args=parser.parse_args()
    Lab=runpy.run_path(str(Path(__file__).with_name("rc4-events-api.py")))["Lab"]
    with tempfile.TemporaryDirectory(prefix="AdminCore-RC4-Assignment-") as store:
        lab=Lab(args.server,args.packages,store)
        try:
            exercise(lab,args.screenshot)
        finally:
            lab.close()
