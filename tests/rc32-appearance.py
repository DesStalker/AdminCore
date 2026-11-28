"""Check the rendered Web theme controls with a persistent Chromium profile."""
import argparse
import configparser
from pathlib import Path
from tempfile import TemporaryDirectory
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


def verify(origin, evidence):
    cfg = configparser.ConfigParser(interpolation=None)
    cfg.read_string("[connection]\n" + Path("credentials.txt").read_text(encoding="utf-8-sig"))
    url = urlsplit(origin)
    assert url.hostname in ("localhost", "127.0.0.1", "::1") or origin == cfg["connection"]["server"].rstrip("/") and url.scheme == "https"

    def open_profile(page):
        account = cfg["demo"]
        page.get_by_label("Ім’я користувача").fill(account["login"])
        try:
            page.get_by_label("Пароль", exact=True).fill(account["password"])
        except Exception:
            raise RuntimeError("Cannot populate the password field") from None
        page.get_by_role("button", name="Увійти").click()
        page.get_by_role("button", name="Профіль і налаштування").click()
        expect(page.get_by_role("radiogroup", name="Тема оформлення")).to_be_visible()
        expect(page.get_by_role("button", name="Змінити тему")).to_have_count(0)

    with TemporaryDirectory(prefix="admincore-theme-") as storage, sync_playwright() as pw:
        for first_launch in (True, False):
            ctx = pw.chromium.launch_persistent_context(storage, viewport={"width":1280,"height":800}, color_scheme="light")
            page = ctx.pages[0]
            page.goto(origin)
            html = page.locator("html")
            if first_launch:
                switch = page.get_by_role("button", name="Змінити тему")
                switch.click()
                expect(html).to_have_attribute("data-theme","dark")
                switch.click()
            else:
                expect(html).to_have_attribute("data-theme","dark")
            open_profile(page)
            light = page.get_by_role("radio",name="Світла")
            dark = page.get_by_role("radio",name="Темна")
            if first_launch:
                expect(light).to_be_checked()
                light.focus()
                light.press("ArrowRight")
                expect(dark).to_be_checked()
                expect(html).to_have_attribute("data-theme","dark")
                for width in (1440, 390, 1080):
                    page.set_viewport_size({"width":width,"height":760})
                    for label in (light, dark):
                        choice = label.locator("..")
                        box = choice.bounding_box()
                        assert box and box["width"] > 75 and box["x"] >= 0 and box["x"] + box["width"] <= width
                        assert choice.locator(".theme-preview").is_visible()
                    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
                if evidence:
                    evidence.mkdir(exist_ok=True, parents=True)
                    page.locator(".appearance-section").screenshot(path=evidence/"web-appearance-dark.png")
                light.check()
                expect(html).to_have_attribute("data-theme","light")
                dark.check()
            else:
                expect(dark).to_be_checked()
            page.get_by_role("button", name="Вийти").click()
            expect(page.get_by_role("button", name="Увійти")).to_be_visible()
            ctx.close()
    print("PASS login theme, native radios via keyboard and pointer, three widths, persistent theme after browser restart.")


if __name__ == "__main__":
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("origin")
    args.add_argument("--evidence", type=Path)
    opt = args.parse_args()
    verify(opt.origin.rstrip("/"), opt.evidence)
