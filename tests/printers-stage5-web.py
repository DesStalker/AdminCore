"""Exercise the installed Stage 5 printer catalog in Chromium using a seeded simulator fleet."""
import argparse
import os
from pathlib import Path
import sys
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server",required=True)
    parser.add_argument("--screens",type=Path)
    parser.add_argument("--admin",action="store_true")
    parser.add_argument("--archive-recovery",action="store_true")
    args=parser.parse_args()
    uri=urlsplit(args.server)
    if uri.scheme!="https" and not(uri.scheme=="http" and uri.hostname in ("127.0.0.1","localhost")):
        raise ValueError("HTTPS required")
    with sync_playwright() as browser_api:
        browser=browser_api.chromium.launch()
        page=browser.new_page(viewport={"width":1450,"height":1010},color_scheme="light")
        failures=[]
        page.on("pageerror",lambda e:failures.append(type(e).__name__))
        page.goto(args.server)
        page.get_by_label("Ім’я користувача").fill(os.environ["ADMINCORE_TEST_USERNAME"])
        page.get_by_label("Пароль",exact=True).fill(os.environ["ADMINCORE_TEST_PASSWORD"])
        page.get_by_role("button",name="Увійти").click()
        page.get_by_role("button",name="Printer Monitoring",exact=True).click()
        mod=page.locator("ac-printers")
        expect(mod.get_by_role("heading",name="Printer Monitoring")).to_be_visible()
        expect(mod.locator(".device")).to_have_count(4)
        select=lambda id:mod.locator(f'button[data-id="{id}"]').click()
        select("sim-archive-02")
        facts=mod.locator(".facts")
        if args.archive_recovery:
            expect(facts.locator(".hero .signal")).to_have_text("Готовий до друку")
            expect(facts.locator(".source")).to_have_text("Симулятор")
            expect(facts.get_by_role("meter")).to_have_attribute("aria-valuenow","46")
            if args.screens:
                args.screens.mkdir(parents=True,exist_ok=True)
                page.evaluate("document.fonts.ready")
                page.wait_for_timeout(350)
                page.screenshot(path=args.screens/"web-recovery-oci.png",full_page=True)
            page.get_by_role("button",name="Вийти").click()
            browser.close()
            print("PASS browser confirmed selected archive printer recovered with its own toner data")
            return
        expect(facts.locator(".hero .signal")).to_have_text("Заминання паперу")
        expect(facts.locator(".source")).to_have_text("Симулятор")
        expect(facts.get_by_role("meter")).to_have_attribute("aria-valuenow","46")
        if args.screens:args.screens.mkdir(parents=True,exist_ok=True)
        for mode in ["light","dark"]:
            if page.locator("html").get_attribute("data-theme")!=mode:
                page.get_by_role("button",name="Профіль і налаштування").click()
                page.get_by_role("radio",name="Світла" if mode=="light" else "Темна").check()
                page.get_by_role("button",name="Printer Monitoring",exact=True).click()
                select("sim-archive-02")
            expect(page.locator("html")).to_have_attribute("data-theme",mode)
            page.evaluate("document.fonts.ready")
            page.wait_for_timeout(350)
            if args.screens:page.screenshot(path=args.screens/f"web-{mode}.png", full_page=True)
        mod.locator('[data-filter="bad"]').click()
        expect(mod.locator(".device")).to_have_count(2)
        mod.locator('[data-filter="warn"]').click()
        mod.get_by_label("Пошук принтера").fill("304")
        expect(mod.locator(".device")).to_have_count(1)
        select("sim-color-03")
        expect(facts.get_by_role("meter")).to_have_attribute("aria-valuenow","9")
        mod.get_by_label("Пошук принтера").fill("")
        mod.locator('[data-filter="all"]').click()
        select("sim-hall-04")
        expect(facts.get_by_text("Плановий простій",exact=True).first).to_be_visible()
        expect(facts.get_by_text("Немає відповіді",exact=True)).to_be_visible()
        page.set_viewport_size({"width":390,"height":844})
        expect(facts.locator(".source")).to_be_visible()
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
        if args.screens:page.screenshot(path=args.screens/"web-mobile.png",full_page=True)
        page.set_viewport_size({"width":1450,"height":1010})
        if args.admin:
            mod.get_by_text("Змінити експлуатаційний стан",exact=True).click()
            draft=mod.get_by_label("Причина / коментар")
            draft.fill("Незбережена чернетка")
            draft.focus()
            with page.expect_response(lambda r: urlsplit(r.url).path.endswith("/printers/actions/list") and r.ok,timeout=25000):
                pass
            expect(draft).to_have_value("Незбережена чернетка")
            expect(draft).to_be_focused()
            print("PASS Live polling preserved the focused admin draft")
        else:
            expect(mod.locator(".state-editor")).to_have_count(0)
            select("sim-color-03")
            facts.locator(".hero-ctas button").click()
            form=page.locator("ac-tasks")
            expect(form.get_by_text("Кольоровий МФП",exact=False).first).to_be_visible()
            print("PASS Real broker navigation with correct selected printer")
        assert not failures, "Uncaught page error"
        page.get_by_role("button",name="Вийти").click()
        browser.close()
    print("PASS Installed fleet, status filters, live details, toner, both themes and mobile width")


if __name__=="__main__":
    try: main()
    except Exception as error:
        trace=error.__traceback__;line=None
        while trace:
            if trace.tb_frame.f_code.co_filename==__file__:line=trace.tb_lineno
            trace=trace.tb_next
        print(f"Printer Web failed ({type(error).__name__}, line {line}).",file=sys.stderr)
        sys.exit(1)
