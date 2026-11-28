"""Check installed Printer Monitoring in Chromium, both themes and cross-module form navigation."""
import argparse
import os
import re
import sys
from pathlib import Path
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", required=True)
    parser.add_argument("--printer", default="Демонстраційний принтер")
    parser.add_argument("--screenshots", type=Path)
    parser.add_argument("--submit-description", help="Explicitly submit the prefilled task after checking the draft")
    parser.add_argument("--expect-tasks-unavailable", action="store_true")
    args = parser.parse_args()
    uri = urlsplit(args.server)
    if uri.scheme != "https" and not (uri.scheme == "http" and uri.hostname in ("127.0.0.1","localhost")):
        raise ValueError("Expected HTTPS or loopback server.")
    with sync_playwright() as p:
        browser = p.chromium.launch()
        page = browser.new_page(viewport={"width":1370,"height":940}, color_scheme="light")
        uncaught = []
        page.on("pageerror", lambda error: uncaught.append(type(error).__name__))
        page.goto(args.server)
        page.get_by_label("Ім’я користувача").fill(os.environ["ADMINCORE_TEST_USERNAME"])
        page.get_by_label("Пароль", exact=True).fill(os.environ["ADMINCORE_TEST_PASSWORD"])
        page.get_by_role("button",name="Увійти").click()
        page.get_by_role("button",name="Printer Monitoring",exact=True).click()
        panel = page.locator("ac-printers")
        panel.get_by_role("button",name=args.printer,exact=False).click()
        expect(panel.get_by_role("heading",name=args.printer)).to_be_visible()
        expect(panel.locator(".source")).to_have_text("Симулятор")
        model=panel.locator('dl div:has(dt:text-is("Модель")) dd')
        pages=panel.locator('dl div:has(dt:text-is("Надруковані сторінки")) dd')
        expect(model).to_have_text(re.compile(r".+"))
        expect(pages).to_have_text(re.compile(r"^\d+$"))
        expect(panel.locator(".state-editor")).to_have_count(0)
        colors = []
        for theme in ("light","dark"):
            if page.locator("html").get_attribute("data-theme") != theme:
                page.get_by_role("button",name="Профіль і налаштування").click()
                page.get_by_role("radio",name="Світла" if theme=="light" else "Темна").check()
                page.get_by_role("button",name="Printer Monitoring",exact=True).click()
                panel.get_by_role("button",name=args.printer,exact=False).click()
            expect(page.locator("html")).to_have_attribute("data-theme",theme)
            page.evaluate("document.fonts.ready")
            page.wait_for_timeout(350)
            colors.append(panel.locator(".hero").evaluate("e => getComputedStyle(e).color"))
            if args.screenshots:
                args.screenshots.mkdir(exist_ok=True, parents=True)
                page.screenshot(path=args.screenshots / f"printers-web-{theme}.png", full_page=True)
        assert colors[0] != colors[1], "Plugin panel did not respond to theme"
        plugin_report = panel.locator(".hero-ctas button")
        if args.expect_tasks_unavailable:
            expect(plugin_report).to_have_count(0)
            expect(panel.get_by_text("Створення заявки тимчасово недоступне.")).to_be_visible()
            print("PASS Printers remains available with disabled Tasks, clear unavailable state")
        else:
            with page.expect_response(lambda r: urlsplit(r.url).path.endswith("/printers/actions/report-problem") and r.ok):
                plugin_report.click()
            tasks = page.locator("ac-tasks")
            expect(tasks.get_by_text("Нова заявка",exact=True)).to_be_visible()
            expect(tasks.get_by_role("button",name="Редагувати згадку "+args.printer)).to_be_visible()
            expect(tasks.get_by_text(args.printer,exact=False).first).to_be_visible()
            if args.submit_description:
                editor=tasks.get_by_label("Опис заявки")
                editor.focus();editor.press("End");page.keyboard.insert_text(" "+args.submit_description)
                with page.expect_response(lambda r: urlsplit(r.url).path.endswith("/tasks/actions/create") and r.ok) as created:
                    tasks.get_by_role("button",name="Створити заявку",exact=True).click()
                print("Created explicitly confirmed task", created.value.json()["id"])
            print("PASS Broker report and prefilled Tasks form")
        assert not uncaught, "Uncaught browser error"
        page.get_by_role("button",name="Вийти").click()
        expect(page.get_by_role("button",name="Увійти")).to_be_visible()
        browser.close()
    print("PASS Real Web login, installed simulator telemetry, light/dark, logout")


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        trace = exc.__traceback__
        line = None
        while trace:
            if trace.tb_frame.f_code.co_filename == __file__:
                line = trace.tb_lineno
            trace = trace.tb_next
        print(f"Printer browser check failed ({type(exc).__name__}, line {line}).", file=sys.stderr)
        sys.exit(1)
