"""Check the public Windows installer on an isolated server and in headless Chromium.

For 'browser', supply ADMINCORE_QA_LOGIN and ADMINCORE_QA_PASSWORD for the named
test installation. 'availability' runs a temporary Windows server with its own WSL DB.
"""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import tempfile
from urllib.parse import urlsplit

import requests
from playwright.sync_api import expect, sync_playwright


NAME = "AdminCore-Desktop-2.1.0-win-x64-Setup.exe"
FILE = "/downloads/desktop"
META = "/api/distribution/desktop"


def fingerprint(file):
    with file.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def unavailable(origin):
    result = requests.get(origin + META, timeout=10)
    result.raise_for_status()
    info = result.json()
    assert not info["available"] and info["sha256"] is None and info["size"] is None
    assert requests.get(origin + FILE, timeout=10).status_code == 404
    with sync_playwright() as p:
        browser = p.chromium.launch(headless=True)
        page = browser.new_page()
        page.goto(origin)
        expect(page.get_by_text("Інсталятор Desktop тимчасово недоступний.")).to_be_visible()
        expect(page.get_by_role("link", name="Завантажити Desktop для Windows")).to_have_count(0)
        browser.close()


def availability(args):
    spec = importlib.util.spec_from_file_location("event_lab", Path(__file__).with_name("rc4-events-api.py"))
    event_lab = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(event_lab)
    with tempfile.TemporaryDirectory(prefix="admincore-download-") as tmp:
        root = Path(tmp)
        dist = root / "release"
        dist.mkdir()
        lab = event_lab.Lab(args.server, root, root)
        os.environ["AdminCore__DesktopDistribution"] = str(dist)
        try:
            lab.start()
            origin = "http://127.0.0.1:" + lab.http
            unavailable(origin)
            print("PASS absent installer returns 404 and a readable login fallback", flush=True)
            lab.shutdown()
            shutil.copyfile(args.installer, dist / NAME)
            checksum = dist / (NAME + ".sha256")
            checksum.write_text("0" * 64 + "\n", encoding="ascii")
            lab.launch()
            unavailable(origin)
            print("PASS mismatched checksum prevents download and login remains available", flush=True)
            lab.shutdown()
            checksum.write_text(fingerprint(args.installer) + "\n", encoding="ascii")
            canary = "private-staging-marker.txt"
            (dist / canary).write_text("distribution scope", encoding="ascii")
            lab.launch()
            assert requests.get(origin + META, timeout=10).json()["available"]
            for path in ("/desktop-download/" + NAME, "/downloads/" + NAME + ".sha256", "/downloads/" + canary):
                assert requests.get(origin + path, timeout=10).status_code == 404
            print("PASS checksum, private neighboring file and staging path are not published", flush=True)
            web(args, origin, "qaadmin", lab.admin_password, expected_modules=False)
        finally:
            lab.close()
            del os.environ["AdminCore__DesktopDistribution"]


def web(args, origin, username, password, expected_modules):
    url = urlsplit(origin)
    if url.path not in ("", "/") or url.hostname not in ("127.0.0.1", "localhost"):
        raise ValueError("Use the loopback endpoint of an isolated test installation.")
    origin = origin.rstrip("/")
    expected = fingerprint(args.installer)
    size = args.installer.stat().st_size
    public = requests.Session()
    data = public.get(origin + META, timeout=15).json()
    assert data == dict(available=True, version="2.1.0", platform="Windows x64", fileName=NAME, size=size, sha256=expected)
    headers = public.head(origin + FILE, timeout=15).headers
    assert int(headers["Content-Length"]) == size and 'attachment' in headers["Content-Disposition"]
    assert headers["ETag"] == f'"{expected}"' and headers["X-Content-Type-Options"] == "nosniff"
    block = public.get(origin + FILE, headers={"Range": "bytes=0-31"}, timeout=15)
    with args.installer.open("rb") as setup:
        assert block.status_code == 206 and block.content == setup.read(32)
    print("PASS same-origin anonymous metadata, HEAD, SHA-256 validator and byte-range download", flush=True)
    args.out.mkdir(parents=True, exist_ok=True)
    with sync_playwright() as p:
        browser = p.chromium.launch(headless=True)
        context = browser.new_context(viewport={"width": 1220, "height": 760}, locale="uk-UA", color_scheme="light")
        page = context.new_page()
        errors = []
        page.on("pageerror", lambda error: errors.append(str(error)))
        page.goto(origin)
        login_link = page.get_by_role("link", name="Завантажити Desktop для Windows")
        expect(login_link).to_be_visible()
        page.screenshot(path=args.out / "login-download.png", animations="disabled")

        def download(link):
            with page.expect_download() as result:
                link.click()
            file = result.value
            assert file.url == origin + FILE and file.suggested_filename == NAME
            assert fingerprint(file.path()) == expected

        download(login_link)
        print("PASS Chromium downloaded the complete accepted installer before login", flush=True)
        page.get_by_label("Ім’я користувача").fill(username)
        page.get_by_label("Пароль", exact=True).fill(password)
        with page.expect_response(lambda response: urlsplit(response.url).path == "/api/heartbeat" and response.ok) as heartbeat:
            page.get_by_role("button", name="Увійти").click()
        catalog = [m for m in heartbeat.value.json()["modules"] if m.get("showInMenu") is not False]
        expect(page.get_by_role("heading", name="Мій простір")).to_be_visible()
        expect(page.get_by_text("Windows x64 · v2.1.0", exact=True)).to_be_visible()
        modules = page.locator(".home-module")
        if expected_modules:
            expect(modules.first).to_be_visible()
        expect(modules).to_have_count(len(catalog))
        module_list = modules.all_text_contents()
        assert sorted(module_list) == sorted(m["name"] + "v" + m["version"] for m in catalog)
        card = page.locator(".desktop-download")
        download(card.get_by_role("link", name="Завантажити Desktop"))
        card.get_by_text("SHA-256", exact=True).click()
        expect(card.get_by_text(expected, exact=True)).to_be_visible()
        page.screenshot(path=args.out / "workspace-download.png", animations="disabled")
        if catalog:
            module = catalog[0]
            modules.filter(has_text=module["name"]).click()
            expect(page.locator(".body " + module["webTag"])).to_be_visible()
            page.locator('[data-view="@home"]').click()
        page.set_viewport_size({"width": 390, "height": 720})
        for dark in (False, True):
            if dark:
                page.get_by_role("button", name="Меню").click()
                page.locator('[data-view="@profile"]').click()
                page.get_by_role("radio", name="Темна", exact=True).check()
                page.get_by_role("button", name="Меню").click()
                page.locator('[data-view="@home"]').click()
            expect(card.get_by_role("link", name="Завантажити Desktop")).to_be_visible()
            assert page.evaluate("document.documentElement.scrollWidth <= window.innerWidth")
        page.screenshot(path=args.out / "workspace-mobile-dark.png", full_page=True, animations="disabled")
        assert not errors, errors
        context.close()
        browser.close()
    record = dict(browser="Chromium Headless", origin=origin, metadata=data, downloads=2,
                  moduleButtons=module_list, widths=[1220, 390], themes=["light", "dark"], pageErrors=errors)
    (args.out / "download.json").write_text(json.dumps(record, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print("PASS authenticated workspace, actual download, module navigation, checksum and 390px light/dark layout", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="scenario", required=True)
    isolated = sub.add_parser("availability")
    isolated.add_argument("server", type=Path)
    browser = sub.add_parser("browser")
    browser.add_argument("origin")
    for item in (isolated, browser):
        item.add_argument("installer", type=Path)
        item.add_argument("out", type=Path)
    args = parser.parse_args()
    assert args.installer.name == NAME
    if args.scenario == "availability":
        availability(args)
    else:
        web(args, args.origin, os.environ["ADMINCORE_QA_LOGIN"], os.environ["ADMINCORE_QA_PASSWORD"], expected_modules=True)
