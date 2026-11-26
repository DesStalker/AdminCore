"""Exercise rendered admin screens on the local acceptance installation."""
import argparse
import os
import secrets
from pathlib import Path
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


def run():
    args = argparse.ArgumentParser()
    args.add_argument("--server", default="http://127.0.0.1:5080")
    args.add_argument("--evidence", type=Path)
    opts = args.parse_args()
    if urlsplit(opts.server).hostname not in ("localhost", "127.0.0.1", "::1"):
        raise ValueError("Use a local fixture. This test creates a disposable account.")
    if opts.evidence:
        opts.evidence.mkdir(parents=True, exist_ok=True)
    def capture(page, name):
        if opts.evidence:
            page.screenshot(path=opts.evidence / (name+".png"), animations="disabled")
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), name+" horizontal overflow"
    fixture="qa-web-"+secrets.token_hex(4)
    with sync_playwright() as pw:
        browser=pw.chromium.launch()
        page=browser.new_page(viewport={"width":1320,"height":850}, color_scheme="light")
        errors=[]
        page.on("pageerror", lambda e: errors.append(type(e).__name__))
        page.goto(opts.server)
        page.evaluate("document.fonts.ready")
        capture(page,"login-light")
        page.get_by_role("button",name="Змінити тему").click()
        capture(page,"login-dark")
        page.get_by_label("Ім’я користувача").fill(os.environ["AC_WEB_TEST_USER"])
        try:
            page.get_by_label("Пароль",exact=True).fill(os.environ["AC_WEB_TEST_PASSWORD"])
        except Exception:
            raise RuntimeError("Could not fill test credential") from None
        page.get_by_role("button",name="Увійти").click()
        people=page.get_by_role("button",name="Користувачі та дозволи",exact=True)
        people.click()
        page.get_by_label("Пошук користувачів").fill("demo")
        page.locator(".user-row").filter(has_text="demo").first.click()
        page.get_by_role("button",name="Дозволи",exact=True).click()
        for theme in ("dark","light"):
            expect(page.locator("html")).to_have_attribute("data-theme",theme)
            expect(page.locator(".grant-group").first).to_be_visible()
            capture(page,"permissions-"+theme)
            page.get_by_role("button",name="Змінити тему",exact=True).click()
        page.get_by_label("Пошук користувачів").fill("")
        page.get_by_role("button",name="Створити користувача").click()
        form=page.locator(".user-form")
        form.get_by_label("Логін").fill(fixture)
        form.get_by_label("Ім’я",exact=True).fill("Перевірка інтерфейсу")
        form.get_by_label("Робоче місце / кабінет").fill("Навчальна лабораторія")
        form.get_by_label("Пароль",exact=True).fill(secrets.token_urlsafe(22))
        form.get_by_role("button",name="Дозволи",exact=True).click()
        grant=form.locator('[data-permission="tasks.create"]');grant.check()
        expect(form.locator('[data-permission="tasks.view"]')).to_be_checked()
        form.get_by_role("button",name="Створити",exact=True).click()
        expect(form.get_by_role("status")).to_have_text("Збережено.")
        expect(grant).to_be_checked()
        form.get_by_role("button",name="Профіль",exact=True).click()
        form.get_by_label("Активний обліковий запис").uncheck()
        form.get_by_role("button",name="Зберегти зміни").click()
        expect(page.locator(".user-row").filter(has_text=fixture)).to_contain_text("Деактивовано")
        for label,selector,stem in [
            ("Керування модулями",".registry-row","packages"),
            ("Налаштування системи",".settings-card","settings"),
            ("Профіль і налаштування",".profile-values","profile"),
            (page.locator('[data-view="notes"]').get_attribute("aria-label"),"ac-notes li","notes")
        ]:
            page.get_by_role("button",name=label,exact=True).click()
            expect(page.locator(selector).first).to_be_visible()
            for theme in ("dark","light"):
                capture(page,stem+"-"+theme)
                page.get_by_role("button",name="Змінити тему",exact=True).click()
        page.set_viewport_size({"width":390,"height":760})
        page.get_by_role("button",name="Меню",exact=True).click()
        page.get_by_role("button",name="Керування модулями",exact=True).click()
        expect(page.locator(".registry-row").first).to_be_visible()
        capture(page,"packages-narrow")
        page.get_by_role("button",name="Імпорт пакета").click()
        expect(page.get_by_role("dialog")).to_be_visible()
        expect(page.get_by_label("Пакет модуля")).to_be_visible()
        page.keyboard.press("Escape")
        page.get_by_role("button",name="Меню",exact=True).click()
        page.get_by_role("button",name="Вийти").click()
        expect(page.get_by_role("heading",name="Вхід до системи")).to_be_visible()
        assert not errors,errors
        browser.close()
    print("PASS real Chromium admin CRUD, search/grants, both themes on five screens, narrow view, modal, logout.")


if __name__=="__main__":
    run()
