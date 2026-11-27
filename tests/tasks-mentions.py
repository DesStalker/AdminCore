"""Exercise the installed mention editor with real keyboard and pointer input."""
import argparse
import os
from urllib.parse import urlparse
from playwright.sync_api import expect, sync_playwright


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", required=True)
    parser.add_argument("--object", action="append", required=True, metavar="QUERY=DISPLAY_NAME")
    parser.add_argument("--text", default="Потрібна допомога з обладнанням")
    parser.add_argument("--screenshot")
    parser.add_argument("--dark", action="store_true")
    parser.add_argument("--save", action="store_true", help="Create one ticket on a disposable loopback instance")
    args = parser.parse_args()
    if args.save and urlparse(args.server).hostname not in ("localhost", "127.0.0.1", "::1"):
        parser.error("--save requires a local rehearsal server")
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        page = browser.new_page(viewport={"width": 1250, "height": 850}, color_scheme="dark" if args.dark else "light")
        page.goto(args.server)
        page.get_by_label("Ім’я користувача").fill(os.environ["ADMINCORE_TEST_USERNAME"])
        try:
            page.get_by_label("Пароль", exact=True).fill(os.environ["ADMINCORE_TEST_PASSWORD"])
        except Exception:
            raise RuntimeError("Could not fill the protected password field") from None
        page.get_by_role("button", name="Увійти").click()
        page.get_by_role("button", name="Task Manager", exact=True).click()
        panel = page.locator("ac-tasks")
        panel.get_by_role("button", name="Нова заявка").click()
        editor = panel.get_by_label("Опис заявки")
        editor.fill(args.text + ":")
        panel.get_by_role("radio", name="Високий").check()
        for index, pair in enumerate(args.object):
            query, label = pair.split("=", 1)
            editor.focus()
            editor.press("End")
            editor.press("Space")
            editor.press_sequentially("@" + query)
            option = panel.get_by_role("option").filter(has_text=label)
            expect(option).to_be_visible()
            if index == len(args.object)-1 and args.screenshot:
                page.screenshot(path=args.screenshot)
            if index == 0:
                expect(panel.get_by_role("option").first).to_contain_text(label)
                editor.press("Enter")
            else:
                option.click()
            expect(panel.get_by_role("button", name="Редагувати згадку "+label)).to_be_visible()
        panel.get_by_role("button", name="До списку").click()
        panel.get_by_role("button", name="Продовжити чернетку").click()
        expect(panel.get_by_role("radio", name="Високий")).to_be_checked()
        expect(panel.get_by_role("button", name="Редагувати згадку", exact=False)).to_have_count(len(args.object))
        if args.save:
            panel.get_by_role("button", name="Створити заявку").click()
            expect(panel.get_by_role("heading", name="Опис заявки")).to_be_visible()
            for pair in args.object:
                expect(panel.locator(".prose .mention-token").filter(has_text=pair.split("=", 1)[1])).to_be_visible()
        print("PASS", len(args.object), "explicitly selected references; recovered draft and priority", "saved" if args.save else "read-only")
        page.get_by_role("button", name="Вийти").click()
        browser.close()


if __name__ == "__main__":
    main()
