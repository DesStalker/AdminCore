"""Run the group editor and an already-open employee browser on a disposable restore."""
import argparse
import configparser
import secrets
from pathlib import Path
from urllib.parse import urlsplit

from playwright.sync_api import sync_playwright, expect


def run(origin, evidence):
    assert urlsplit(origin).hostname in ("localhost","127.0.0.1","::1")
    config=configparser.ConfigParser(interpolation=None)
    config.read_string("[connection]\n"+Path("credentials.txt").read_text(encoding="utf-8-sig"))
    suffix=secrets.token_hex(3)
    login="rc2-web-"+suffix
    password=secrets.token_urlsafe(20)
    group="Диспетчери · "+suffix
    def fill_password(field,value):
        try: field.fill(value)
        except Exception: raise RuntimeError("Could not fill the protected password field") from None
    with sync_playwright() as pw:
        browser=pw.chromium.launch()
        def page_for(user,pwd):
            context=browser.new_context(viewport={"width":1320,"height":900},color_scheme="light")
            page=context.new_page()
            page.goto(origin)
            page.locator('.login input[autocomplete="username"]').fill(user)
            fill_password(page.locator('.login input[type="password"]'),pwd)
            page.get_by_role("button",name="Увійти",exact=True).click()
            expect(page.locator(".connection")).to_be_visible()
            return page
        admin=page_for(config["operator"]["login"],config["operator"]["password"])
        def nav(title):
            admin.get_by_role("button",name=title,exact=True).click()
        nav("Групи доступу"); nav("Створити групу")
        group_form=admin.locator(".group-form")
        modal=admin.get_by_role("dialog")
        group_form.get_by_label("Назва групи").fill(group)
        group_form.get_by_label("Колір тегу").fill("#32795b")
        group_form.get_by_role("button",name="Дозволи",exact=True).click()
        group_form.locator('[data-permission="tasks.view"]').check()
        group_form.locator('[data-permission="tasks.create"]').check()
        group_form.get_by_role("button",name="Створити",exact=True).click()
        expect(group_form.get_by_role("status")).to_have_attribute("data-count","0")
        nav("Користувачі та дозволи"); nav("Створити користувача")
        form=admin.locator(".user-form")
        form.get_by_label("Логін",exact=True).fill(login)
        form.get_by_label("Ім’я",exact=True).fill("Диспетчер приймальні")
        fill_password(form.get_by_label("Пароль",exact=True),password)
        form.get_by_role("button",name="Додати групу",exact=True).click()
        picker=admin.get_by_role("dialog")
        picker.get_by_role("searchbox").fill(group)
        picker.get_by_role("button",name=group,exact=True).click()
        form.get_by_role("button",name="Дозволи",exact=True).click()
        form.locator('[data-permission="notes.use"]').check()
        form.get_by_role("button",name="Створити",exact=True).click()
        expect(form.get_by_role("status")).to_have_text("Зміни збережено")
        form.get_by_role("button",name="Дозволи",exact=True).click()
        field=form.locator('[data-permission="tasks.create"]')
        expect(field).not_to_be_checked()
        expect(field.locator("..")).to_contain_text("Доступ є · "+group)
        if evidence:
            evidence.mkdir(parents=True,exist_ok=True)
            admin.screenshot(path=evidence/"web-permission-sources.png")
        employee=page_for(login,password)
        expect(employee.locator('[data-view="tasks"]')).to_have_count(1)
        expect(employee.locator('[data-view="@groups"]')).to_have_count(0)
        form.get_by_role("button",name="Профіль",exact=True).click()
        form.get_by_label("Робоче місце / кабінет").fill("Незбережена зміна")
        nav("Оновити поточний екран")
        expect(form.get_by_label("Робоче місце / кабінет")).to_have_value("Незбережена зміна")
        nav("Групи доступу")
        row=admin.locator(".access-group-row").filter(has_text=group)
        admin.get_by_role("dialog").get_by_role("button",name="Не зберігати").click()
        row.click()
        group_form.get_by_role("button",name="Дозволи",exact=True).click()
        group_form.locator('[data-permission="tasks.view"]').uncheck()
        group_form.get_by_role("button",name="Зберегти групу").click()
        expect(employee.locator('[data-view="tasks"]')).to_have_count(0,timeout=24000)
        expect(employee.locator('[data-view="notes"]')).to_have_count(1)
        group_form.get_by_role("button",name="Видалити",exact=True).click()
        modal.get_by_role("button",name="Скасувати").click()
        expect(row).to_have_count(1)
        group_form.get_by_role("button",name="Видалити",exact=True).click()
        modal.get_by_role("button",name="Видалити групу").click()
        expect(row).to_have_count(0)
        browser.close()
    print("Browser group creation, color, assignment, sources, draft refresh, live revocation and confirmed deletion passed.")


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("origin"); parser.add_argument("--evidence",type=Path)
    options=parser.parse_args()
    run(options.origin,options.evidence)
