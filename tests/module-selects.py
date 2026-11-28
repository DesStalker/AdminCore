"""Measure real task filters and printer controls in Chromium. Uses a disposable local restore."""
import argparse
import configparser
from pathlib import Path
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


def check(origin):
    assert urlsplit(origin).hostname in ("localhost", "127.0.0.1", "::1")
    cfg = configparser.ConfigParser(interpolation=None)
    cfg.read_string("[connection]\n" + Path("credentials.txt").read_text(encoding="utf-8-sig"))

    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        page = browser.new_page()
        page.goto(origin)
        page.get_by_label("Ім’я користувача").fill(cfg["operator"]["login"])
        try:
            page.get_by_label("Пароль", exact=True).fill(cfg["operator"]["password"])
        except Exception:
            raise RuntimeError("Could not populate the protected field") from None
        page.get_by_role("button", name="Увійти", exact=True).click()
        expect(page.locator(".connection")).to_be_visible()
        page.evaluate("document.fonts.ready")

        def navigate(module):
            link = page.locator('[data-view="' + module + '"]')
            if not link.is_visible(): page.get_by_role("button", name="Меню", exact=True).click()
            link.click()

        def longest(select):
            # Measure using the option's actual font. Reserve room for Chromium's native arrow.
            selected = select.evaluate("""n => {
              const ctx = document.createElement('canvas').getContext('2d'), style = getComputedStyle(n);
              ctx.font = style.font;
              const options = Array.from(n.options, o => ({value:o.value, width:ctx.measureText(o.text).width}));
              const longest = options.sort((a,b) => b.width - a.width)[0];
              return {value: longest.value, reserve: n.clientWidth - parseFloat(style.paddingLeft) - longest.width};
            }""")
            select.select_option(selected["value"])
            expect(select).to_have_value(selected["value"])
            assert selected["reserve"] >= 19, (width, selected)

        for width in (390, 600, 768, 780, 820, 860, 1280):
            page.set_viewport_size({"width":width, "height":800})
            navigate("tasks")
            task_filters = page.locator("ac-tasks .filters select")
            expect(task_filters).to_have_count(2)
            for control in task_filters.all(): longest(control)

            navigate("printers")
            monitor = page.locator("ac-printers")
            filters = monitor.locator(".strip button")
            expect(filters).to_have_count(5)
            for button in filters.all():
                button.click()
                expect(button).to_have_attribute("aria-pressed", "true")
                assert button.evaluate("n => n.scrollWidth <= n.clientWidth + 1"), (width, button.inner_text())
            filters.first.click()
            monitor.locator(".devices button[data-id]").first.click()
            for form, label in [("source", "Зареєструвати принтер"), ("state", "Змінити експлуатаційний стан")]:
                details = monitor.locator("details").filter(has=page.locator("summary").filter(has_text=label))
                if not details.evaluate("n => n.open"): details.locator("summary").click()
                longest(details.locator("select"))
            if width == 768:
                source = monitor.locator('select[name="source"]')
                source.press("Home")
                source.press("Alt+ArrowDown")
                assert source.evaluate("n => n.matches(':open')")
                source.press("End")
                source.press("Enter")
                assert not source.evaluate("n => n.matches(':open')")
                expect(source).to_have_value("simulator")
        page.get_by_role("button",name="Вийти",exact=True).click()
        browser.close()
    print("PASS 28 select measurements, all five filter labels/counts and native keyboard popup.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("origin")
    check(parser.parse_args().origin)
