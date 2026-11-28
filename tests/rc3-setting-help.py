"""Check the rendered settings controls in Chromium against a restored AdminCore instance."""
import argparse
import configparser
from pathlib import Path
from urllib.parse import urlsplit
from playwright.sync_api import sync_playwright, expect


def verify(origin, evidence):
    assert urlsplit(origin).hostname in ("localhost", "127.0.0.1", "::1")
    cfg = configparser.ConfigParser(interpolation=None)
    cfg.read_string("[connection]\n" + Path("credentials.txt").read_text(encoding="utf-8-sig"))
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        for theme in ("light", "dark"):
            page = browser.new_page(viewport={"width": 1280, "height": 900}, color_scheme=theme)
            page.goto(origin)
            page.get_by_label("Ім’я користувача").fill(cfg["operator"]["login"])
            try:
                page.get_by_label("Пароль", exact=True).fill(cfg["operator"]["password"])
            except Exception:
                raise AssertionError("Could not fill password") from None
            page.get_by_role("button", name="Увійти").click()
            page.get_by_role("button", name="Користувачі та дозволи", exact=True).click()
            page.locator(".user-row").filter(has_text=cfg["demo"]["login"]).first.click()
            form = page.locator(".user-form")
            def tab(name):
                form.get_by_role("button", name=name, exact=True).click()

            tab("Дозволи")
            row = form.locator('[data-permission="tasks.create"]').locator("..")
            hint = row.get_by_role("button")
            tooltip = row.get_by_role("tooltip", include_hidden=True)
            expect(tooltip).to_be_hidden()
            expect(row.locator(".grant-origin")).to_contain_text("Доступ")
            hint.focus()
            expect(tooltip).to_be_visible()
            expect(tooltip).to_contain_text("Подання заявки")
            page.keyboard.press("Escape")
            expect(tooltip).to_be_hidden()
            hint.hover()
            expect(tooltip).to_be_visible()
            if evidence:
                evidence.mkdir(parents=True, exist_ok=True)
                form.screenshot(path=evidence / ("web-settings-" + theme + ".png"))
            tab("Видимість")
            feature = form.locator('[data-feature="tasks.create-entry"]')
            parent = feature.locator("..")
            trigger = parent.get_by_role("button")
            trigger.focus()
            expect(parent.get_by_role("tooltip")).to_contain_text("tasks.create-entry")
            page.keyboard.press("Tab")
            expect(feature).to_be_focused()
            original = feature.input_value()
            feature.select_option("hide" if original != "hide" else "show")
            cancel = form.get_by_role("button", name="Скасувати зміни", exact=True)
            save = form.get_by_role("button", name="Зберегти зміни", exact=True)
            expect(cancel).to_be_enabled()
            for width in (1280, 768, 480):
                page.set_viewport_size({"width": width, "height": 900})
                a, b = cancel.bounding_box(), save.bounding_box()
                assert abs(a["height"] - b["height"]) < 0.5 and abs(a["y"] - b["y"]) < 0.5, (theme, width, a, b)
                print(theme, width, "save/cancel", a["height"], "px", flush=True)
            cancel.click()
            expect(form.locator('[data-feature="tasks.create-entry"]')).to_have_value(original)
            expect(cancel).to_be_disabled()
            page.set_viewport_size({"width": 1280, "height": 900})
            page.get_by_role("button", name="Групи доступу", exact=True).click()
            page.get_by_role("button", name="Створити групу", exact=True).click()
            modal = page.locator(".group-form")
            modal.get_by_role("button", name="Дозволи", exact=True).click()
            group_row = modal.locator('[data-permission="tasks.create"]').locator("..")
            group_row.get_by_role("button").focus()
            expect(group_row.get_by_role("tooltip")).to_contain_text("tasks.create")
            page.keyboard.press("Escape")
            expect(modal).to_be_visible()
            expect(group_row.get_by_role("tooltip", include_hidden=True)).to_be_hidden()
            page.close()
        browser.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("origin")
    parser.add_argument("--evidence", type=Path)
    args = parser.parse_args()
    verify(args.origin, args.evidence)
