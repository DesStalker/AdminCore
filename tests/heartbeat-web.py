"""Wait for the native heartbeat test's local permission and account changes."""
import os
import sys
from pathlib import Path
from playwright.sync_api import expect, sync_playwright

server, state = sys.argv[1], Path(sys.argv[2])
with sync_playwright() as pw:
    browser = pw.chromium.launch()
    page = browser.new_page()
    page.goto(server)
    page.get_by_label("Ім’я користувача").fill(os.environ["ADMINCORE_TEST_USERNAME"])
    try:
        page.get_by_label("Пароль", exact=True).fill(os.environ["ADMINCORE_TEST_PASSWORD"])
    except Exception:
        raise RuntimeError("Cannot fill local test credential") from None
    page.get_by_role("button", name="Увійти").click()
    menu = page.get_by_role("button", name="Заявки", exact=True)
    menu.click()
    expect(page.locator("ac-tasks").get_by_role("heading", name="Список заявок")).to_be_visible()
    (state / "ready").touch()
    expect(menu).to_have_count(0, timeout=50000)
    expect(page.locator(".account")).to_have_text("Heartbeat Updated")
    expect(page.get_by_role("heading", name="Поки немає доступних модулів")).to_be_visible()
    (state / "revoked").touch()
    expect(page.get_by_role("heading", name="Вхід до системи")).to_be_visible(timeout=55000)
    browser.close()
