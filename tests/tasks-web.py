"""Exercise the installed Tasks component inside the actual browser shell."""
import argparse
import os
import re
from playwright.sync_api import expect, sync_playwright


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("mode", choices=["create", "process", "read", "queue", "inspect"])
    p.add_argument("--server", required=True)
    p.add_argument("--text", default="")
    p.add_argument("--query", default="")
    p.add_argument("--priority", choices=["high", "normal", "low"])
    p.add_argument("--status", choices=["new", "in_progress", "completed"])
    p.add_argument("--width", type=int, default=1290)
    p.add_argument("--height", type=int, default=900)
    p.add_argument("--draft-check", action="store_true")
    p.add_argument("--comment", default="")
    p.add_argument("--screenshot")
    p.add_argument("--dark", action="store_true")
    p.add_argument("--expect-printers-unavailable", action="store_true")
    args = p.parse_args()
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        page = browser.new_page(viewport={"width": args.width, "height": args.height},
                                color_scheme="dark" if args.dark else "light")
        page.set_default_timeout(15000)
        page.goto(args.server)
        page.get_by_label("Ім’я користувача").fill(os.environ["ADMINCORE_TEST_USERNAME"])
        try:
            page.get_by_label("Пароль", exact=True).fill(os.environ["ADMINCORE_TEST_PASSWORD"])
        except Exception:
            raise RuntimeError("Cannot enter the test password") from None
        page.get_by_role("button", name="Увійти").click()
        expect(page.get_by_role("button", name="Увійти")).not_to_be_visible()
        def navigation(label):
            button = page.get_by_role("button", name=label, exact=True)
            drawer = page.get_by_role("button", name="Меню", exact=True)
            if drawer.is_visible() and drawer.get_attribute("aria-expanded") == "false":
                drawer.click()
            button.click()

        navigation("Task Manager")
        module = page.locator("ac-tasks")
        if args.mode == "queue":
            if args.draft_check:
                module.get_by_role("button", name="Нова заявка").click()
                module.get_by_label("Опис заявки").fill("Чернетка для перевірки")
                module.get_by_role("radio", name="Високий").check()
                module.get_by_role("button", name="До списку").click()
                module.get_by_role("button", name="Продовжити чернетку").click()
                expect(module.get_by_label("Опис заявки")).to_have_value("Чернетка для перевірки")
                expect(module.get_by_role("radio", name="Високий")).to_be_checked()
                module.get_by_role("button", name="До списку").click()
            if args.query:
                module.get_by_label("Пошук", exact=True).fill(args.query)
                module.get_by_label("Пошук", exact=True).press("Enter")
            if args.status:
                module.get_by_label("Статус").select_option(args.status)
            if args.priority:
                module.get_by_label("Пріоритет").select_option(args.priority)
            rows = module.locator("tbody tr")
            expect(rows.first).to_be_visible()
            if args.text:
                expect(rows.filter(has_text=args.text).first).to_be_visible()
            if args.status:
                expect(module.locator(f"tbody tr:not(:has(.badge.{args.status}))")).to_have_count(0)
            if args.priority:
                expect(module.locator(f"tbody tr:not(:has(.badge.{args.priority}))")).to_have_count(0)
            expect(module.locator("table")).not_to_have_attribute("aria-busy", "true")
            assert page.evaluate("document.documentElement.scrollWidth <= window.innerWidth"), "Page overflows horizontally"
            assert module.evaluate("m => m.shadowRoot.querySelector('.queue').scrollWidth <= m.clientWidth + 1"), "Queue overflows horizontally"
            if args.screenshot:
                page.screenshot(path=args.screenshot)
            print("PASS queue", rows.count(), "visible rows", args.width, "px")
            navigation("Вийти")
            browser.close()
            return
        if args.mode == "create":
            module.get_by_role("button", name="Нова заявка").click()
            if args.expect_printers_unavailable:
                module.get_by_label("Опис заявки").fill("@sim-archive")
                expect(module.get_by_text("Доступних збігів немає.")).to_be_visible()
            module.get_by_label("Опис заявки").fill(args.text)
            module.get_by_role("radio", name="Високий").check()
            module.get_by_role("button", name="Створити заявку").click()
        else:
            module.get_by_role("button", name=re.compile(re.escape(args.text))).first.click()
        heading = module.get_by_role("heading", name=re.compile(r"^Заявка #\d+$"))
        expect(heading).to_be_visible()
        expect(module.get_by_text(args.text, exact=True)).to_be_visible()
        if args.mode == "process":
            original_comment = module.get_by_label("Коментар", exact=True).element_handle()
            if args.draft_check:
                module.get_by_label("Коментар", exact=True).fill(args.comment)
                page.get_by_role("button", name="Оновити поточний екран").click()
                expect(module.get_by_label("Коментар", exact=True)).to_have_value(args.comment)
            module.get_by_role("radio", name="У роботі").check()
            module.get_by_role("radio", name="Високий").check()
            module.get_by_label("Відповідальний", exact=True).select_option(os.environ["ADMINCORE_TEST_USERNAME"])
            module.get_by_role("button", name="Зберегти зміни").click()
            expect(module.get_by_text("Статус · Нова → У роботі", exact=True)).to_be_visible()
            if args.draft_check:
                expect(module.get_by_label("Коментар", exact=True)).to_have_value(args.comment)
            module.get_by_label("Коментар", exact=True).fill(args.comment)
            module.get_by_role("button", name="Додати коментар").click()
            expect(module.get_by_text("Коментар додано.", exact=True)).to_be_visible()
            assert original_comment.evaluate("e => e.isConnected"), "Comment editor remounted on save"
        if args.comment:
            expect(module.get_by_text(args.comment, exact=True)).to_be_visible()
        if args.mode in ("read", "create"):
            expect(module.get_by_role("button", name="Зберегти зміни")).to_have_count(0)
        if args.screenshot:
            page.screenshot(path=args.screenshot, full_page=True)
        print("PASS", args.mode, heading.inner_text())
        navigation("Вийти")
        expect(page.get_by_role("heading", name="Вхід до системи")).to_be_visible()
        browser.close()


if __name__ == "__main__":
    main()
