"""Exercise the installed Tasks component inside the actual browser shell."""
import argparse
import os
import re
from playwright.sync_api import expect, sync_playwright


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("mode", choices=["create", "process", "read"])
    p.add_argument("--server", required=True)
    p.add_argument("--text", required=True)
    p.add_argument("--comment", default="")
    p.add_argument("--screenshot")
    p.add_argument("--dark", action="store_true")
    p.add_argument("--expect-printers-unavailable", action="store_true")
    args = p.parse_args()
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        page = browser.new_page(viewport={"width": 1290, "height": 930},
                                color_scheme="dark" if args.dark else "light")
        page.set_default_timeout(15000)
        page.goto(args.server)
        page.get_by_label("Ім’я користувача").fill(os.environ["ADMINCORE_TEST_USERNAME"])
        try:
            page.get_by_label("Пароль", exact=True).fill(os.environ["ADMINCORE_TEST_PASSWORD"])
        except Exception:
            raise RuntimeError("Cannot enter the test password") from None
        page.get_by_role("button", name="Увійти").click()
        page.get_by_role("button", name="Заявки", exact=True).click()
        module = page.locator("ac-tasks")
        if args.mode == "create":
            module.get_by_role("button", name="Нова заявка", exact=True).click()
            if args.expect_printers_unavailable:
                expect(module.get_by_text("Пошук принтерів недоступний. Заявку можна створити без принтера.")).to_be_visible()
                expect(module.get_by_role("button", name="Пошук принтера")).to_have_count(0)
            module.get_by_label("Опис заявки").fill(args.text)
            module.get_by_label("Пріоритет").select_option("high")
            module.get_by_role("button", name="Створити заявку").click()
        else:
            module.get_by_role("button", name=re.compile(re.escape(args.text))).first.click()
        heading = module.get_by_role("heading", name=re.compile(r"^Заявка #\d+$"))
        expect(heading).to_be_visible()
        expect(module.get_by_text(args.text, exact=True)).to_be_visible()
        if args.mode == "process":
            module.get_by_label("Новий статус").select_option("in_progress")
            module.get_by_label("Призначити").select_option(os.environ["ADMINCORE_TEST_USERNAME"])
            module.get_by_role("button", name="Зберегти зміни").click()
            expect(module.get_by_text("Статус · Нова → У роботі", exact=True)).to_be_visible()
            module.get_by_label("Коментар", exact=True).fill(args.comment)
            module.get_by_role("button", name="Додати коментар").click()
        if args.comment:
            expect(module.get_by_text(args.comment, exact=True)).to_be_visible()
        if args.mode in ("read", "create"):
            expect(module.get_by_role("button", name="Зберегти зміни")).to_have_count(0)
        if args.screenshot:
            page.screenshot(path=args.screenshot, full_page=True)
        print("PASS", args.mode, heading.inner_text())
        page.get_by_role("button", name="Вийти", exact=True).click()
        expect(page.get_by_role("heading", name="Вхід до системи")).to_be_visible()
        browser.close()


if __name__ == "__main__":
    main()
