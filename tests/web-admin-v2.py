"""Exercise the current admin forms and both themes against the local development server."""
import os
import secrets
import sys
from pathlib import Path
from playwright.sync_api import expect, sync_playwright


def run():
    fixture = "qa-web-" + secrets.token_hex(4)
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        page = browser.new_page(viewport={"width": 1440, "height": 960}, color_scheme="light")
        page.goto("http://127.0.0.1:5080")
        page.get_by_label("Ім’я користувача").fill(os.environ["AC_WEB_TEST_USER"])
        page.get_by_label("Пароль", exact=True).fill(os.environ["AC_WEB_TEST_PASSWORD"])
        page.get_by_role("button", name="Увійти").click()
        people = page.get_by_role("button", name="Користувачі та дозволи")
        expect(people).to_be_visible()
        people.click()
        page.get_by_role("button", name="Створити користувача").click()
        form = page.locator(".user-form")
        form.get_by_label("Логін").fill(fixture)
        form.get_by_label("Ім’я", exact=True).fill("Перевірка інтерфейсу")
        form.get_by_label("Робоче місце / кабінет").fill("Навчальна лабораторія")
        form.get_by_label("Пароль", exact=True).fill(secrets.token_urlsafe(22))
        form.get_by_label("Перегляд · tasks.view").check()
        form.get_by_role("button", name="Створити", exact=True).click()
        expect(form.get_by_role("status")).to_have_text("Збережено.")
        expect(form.get_by_label("Перегляд · tasks.view")).to_be_checked()
        page.get_by_role("button", name="Змінити тему", exact=True).click()
        expect(page.locator("html")).to_have_attribute("data-theme", "dark")
        target = Path("docs/evidence/stages-2-4")
        target.mkdir(parents=True, exist_ok=True)
        page.screenshot(path=target / "web-permissions-dark.png")
        form.get_by_label("Активний обліковий запис").uncheck()
        form.get_by_role("button", name="Зберегти зміни").click()
        expect(page.locator(".user-row").filter(has_text=fixture)).to_contain_text("Деактивовано")
        page.get_by_role("button", name="Профіль і налаштування").click()
        expect(page.get_by_role("heading", name="Системні налаштування")).to_be_visible()
        page.get_by_role("button", name="Змінити тему", exact=True).first.click()
        expect(page.locator("html")).to_have_attribute("data-theme", "light")
        page.get_by_role("button", name="Вийти").click()
        expect(page.get_by_role("heading", name="Вхід до системи")).to_be_visible()
        browser.close()
    print("PASS Web administrator created and deactivated a user, edited a module grant, opened profile/settings and switched both themes.")


if __name__ == "__main__":
    try:
        run()
    except Exception as exc:
        print("Web administration check failed:", type(exc).__name__, file=sys.stderr)
        sys.exit(1)
