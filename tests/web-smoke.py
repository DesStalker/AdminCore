"""Exercise the deployed shell and installed Web Component in real Chromium."""
import argparse
import hashlib
import json
import os
import sys
import zipfile
from pathlib import Path
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", required=True)
    parser.add_argument("--import-package", type=Path, help="Install Notes on a pristine server using admin UI")
    parser.add_argument("--compare-package", type=Path, help="Compare served JS bytes with this local package")
    parser.add_argument("--write-note", help="Create a note through the Web Component")
    parser.add_argument("--expect-note", help="Find a previously saved note through the Web Component")
    parser.add_argument("--mobile", action="store_true", help="Use a narrow browser viewport")
    parser.add_argument("--screenshot", type=Path, help="Save the verified Notes view before logout")
    args = parser.parse_args()
    login = os.environ["ADMINCORE_TEST_USERNAME"]
    password = os.environ["ADMINCORE_TEST_PASSWORD"]
    results = []

    with sync_playwright() as playwright:
        browser = playwright.chromium.launch()
        page = browser.new_page(viewport={"width": 390 if args.mobile else 1280, "height": 850})
        page.set_default_timeout(15000)
        startup_errors = []
        assets = []
        page.on("pageerror", lambda error: startup_errors.append(type(error).__name__))

        def observe(response):
            if urlsplit(response.url).path == "/api/modules/notes/assets/web" and response.ok:
                assets.append(response)

        page.on("response", observe)
        page.goto(args.server, wait_until="domcontentloaded")
        page.get_by_label("Ім’я користувача").fill(login)
        try:
            page.get_by_label("Пароль", exact=True).fill(password)
        except Exception:
            # Playwright's fill error may echo its input value in the call log.
            raise RuntimeError("The browser could not fill the password field") from None
        with page.expect_response(lambda r: urlsplit(r.url).path == "/api/heartbeat" and r.ok) as beat:
            page.get_by_role("button", name="Увійти").click()
        assert beat.value.json()["profile"]["username"] == login
        def navigate(label):
            control = page.get_by_role("button", name=label, exact=True)
            if args.mobile and not control.is_visible():
                page.get_by_role("button", name="Меню", exact=True).click()
            control.click()
        results.append("login")

        if args.import_package:
            expect(page.get_by_text("Поки немає доступних модулів")).to_be_visible()
            navigate("Керування модулями")
            expect(page.get_by_text("Ще немає встановлених модулів.")).to_be_visible()
            page.get_by_role("button", name="Імпорт пакета").click()
            page.get_by_label("Пакет модуля").set_input_files(args.import_package)
            page.get_by_role("button", name="Імпортувати", exact=True).click()
            expect(page.get_by_text("Активний", exact=True)).to_be_visible(timeout=60000)
            results.append("pristine-shell-and-ui-import")

        navigate(page.locator('[data-view="notes"]').get_attribute("aria-label"))
        component = page.locator("ac-notes")
        expect(component.get_by_role("heading", name="Останні нотатки")).to_be_visible()
        assert assets, "Browser did not request the installed module's web asset"
        results.append("module-menu-and-component")
        package = args.compare_package or args.import_package
        if package:
            with zipfile.ZipFile(package) as archive:
                path = json.loads(archive.read("manifest.json"))["web"]
                expected = hashlib.sha256(archive.read(path)).digest()
            assert hashlib.sha256(assets[-1].body()).digest() == expected, "Served JS differs from package"
            results.append("package-asset-sha256")
        if args.write_note:
            component.get_by_label("Нова нотатка").fill(args.write_note)
            component.get_by_role("button", name="Зберегти").click()
            expect(component.get_by_text(args.write_note, exact=True).first).to_be_visible()
            results.append("web-note-created-and-read")
        if args.expect_note:
            global_refresh = page.get_by_role("button", name="Оновити поточний екран", exact=True)
            if global_refresh.count():
                global_refresh.click()
            else:
                component.get_by_role("button", name="Оновити список").click()
            expect(component.get_by_text(args.expect_note, exact=True).first).to_be_visible()
            results.append("existing-note-visible")
        assert page.evaluate("document.documentElement.scrollWidth <= window.innerWidth"), "Horizontal layout overflow"
        assert not startup_errors, "Uncaught browser errors: " + ", ".join(startup_errors)
        if args.screenshot:
            args.screenshot.parent.mkdir(exist_ok=True, parents=True)
            page.screenshot(path=args.screenshot, full_page=True)
        with page.expect_response(lambda res: urlsplit(res.url).path == "/api/auth/logout") as logged_out:
            navigate("Вийти")
        assert logged_out.value.status == 204, "Logout was not confirmed by server"
        expect(page.get_by_role("heading", name="Вхід до системи")).to_be_visible()
        results.append("server-logout")
        browser.close()
    print(json.dumps({"checks": results}, ensure_ascii=True))


if __name__ == "__main__":
    try:
        main()
    except Exception as failure:
        # Assertion snapshots can contain the live form values and access tokens.
        # Only report the error class and our own source line to the operator.
        trace = failure.__traceback__
        line = None
        while trace:
            if trace.tb_frame.f_code.co_filename == __file__:
                line = trace.tb_lineno
            trace = trace.tb_next
        print(f"Browser check failed ({type(failure).__name__}, web-smoke.py line {line}).", file=sys.stderr)
        sys.exit(1)
