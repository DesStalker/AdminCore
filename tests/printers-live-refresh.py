"""Keep an actual admin Web form open while a second client submits a new observation."""
import argparse
import os
import sys
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", default="http://127.0.0.1:5080")
    args = parser.parse_args()
    target = urlsplit(args.server)
    if target.scheme != "https" and not(target.scheme == "http" and target.hostname in ("127.0.0.1","localhost")):
        raise ValueError("HTTPS required.")
    with sync_playwright() as p:
        browser = p.chromium.launch()
        page = browser.new_page(viewport={"width":1320,"height":980})
        received = []
        page.on("response", lambda r: received.append(r.status) if urlsplit(r.url).path.endswith("/printers/actions/list") else None)
        page.goto(args.server)
        page.get_by_label("Ім’я користувача").fill(os.environ["ADMINCORE_TEST_USERNAME"])
        page.get_by_label("Пароль",exact=True).fill(os.environ["ADMINCORE_TEST_PASSWORD"])
        page.get_by_role("button",name="Увійти").click()
        page.get_by_role("button",name="Моніторинг принтерів",exact=True).click()
        panel = page.locator("ac-printers")
        panel.locator('button[data-id="demo-lab-01"]').click()
        card = panel.locator(".facts")
        expect(card).to_have_attribute("data-id","demo-lab-01")
        began_fresh = card.get_by_text("Актуальні дані",exact=True).is_visible()
        panel.get_by_text("Змінити експлуатаційний стан",exact=True).click()
        draft = panel.get_by_label("Причина / коментар")
        marker = "Чернетка для перевірки оновлення"
        draft.fill(marker)
        draft.focus()
        print("Browser open with draft; initial fresh:", began_fresh, flush=True)
        expect(card.get_by_text("Дані застаріли",exact=True)).to_be_visible(timeout=345000)
        expect(card.get_by_text("Невідома",exact=True)).to_be_visible()
        expect(draft).to_have_value(marker)
        expect(draft).to_be_focused()
        print("READY observed stale; submit one simulator observation in a second client.",flush=True)
        expect(card.get_by_text("Актуальні дані",exact=True)).to_be_visible(timeout=240000)
        expect(card.get_by_text("Відповідає",exact=True)).to_be_visible()
        expect(draft).to_have_value(marker)
        expect(draft).to_be_focused()
        expect(card).to_have_attribute("data-id","demo-lab-01")
        assert len(received) >= 2 and all(code == 200 for code in received)
        page.get_by_role("button",name="Нотатки",exact=True).click()
        expect(page.locator("ac-notes")).to_be_visible()
        count = len(received)
        page.wait_for_timeout(16000)
        assert count == len(received), "Detached printer UI kept polling"
        page.get_by_role("button",name="Вийти").click()
        expect(page.get_by_role("button",name="Увійти")).to_be_visible()
        browser.close()
        print("PASS Auto-refresh, selected device, unsaved focused reason, stale/current indicators, detached polling")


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
        print(f"Live refresh check failed ({type(exc).__name__}, line {line}).",file=sys.stderr)
        sys.exit(1)
