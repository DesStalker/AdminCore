"""Verify the protected installer with native Linux, an isolated DB and headless Chromium.

From Windows, pass a published linux-x64 server, the released Setup and an evidence directory.
Requires WSL Ubuntu with PostgreSQL, ASP.NET Core, curl and OpenSSL, plus Python Requests and Playwright.
The fixture creates its own temporary cluster and generates credentials for this run only.
"""
import argparse
import hashlib
import json
from pathlib import Path
import secrets
import socket
import subprocess
from urllib.parse import urlsplit

import requests
from playwright.sync_api import expect, sync_playwright


NAME = "AdminCore-Desktop-2.1.0-win-x64-Setup.exe"
FILE = "/downloads/desktop"
META = "/api/distribution/desktop"
API = {"X-AdminCore-Api": "2"}


def fingerprint(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def headers(token):
    return dict(API, Authorization="Bearer " + token)


def call(origin, method, path, status, token=None, body=None):
    result = requests.request(method, origin + path, headers=headers(token) if token else API,
                              json=body, allow_redirects=False, timeout=20)
    assert result.status_code == status, (method, path, result.status_code, status)
    return result


def login(origin, name, password):
    return call(origin, "POST", "/api/auth/login", 200, body=dict(username=name, password=password)).json()["token"]


def uncached(result):
    control = {directive.strip().lower() for directive in result.headers.get("Cache-Control", "").split(",")}
    assert {"private", "no-store"} <= control, (result.status_code, control)


def denied(origin, status, hdr, etag):
    checks = 0
    for path in (META, FILE):
        for method, extra in (("GET", {}), ("HEAD", {}), ("GET", {"Range": "bytes=0-31"}),
                              ("GET", {"If-None-Match": etag})):
            result = requests.request(method, origin + path, headers=hdr | extra, allow_redirects=False, timeout=15)
            assert result.status_code == status, (method, path, result.status_code, status)
            assert "Content-Disposition" not in result.headers and "Content-Range" not in result.headers
            assert not result.content.startswith(b"MZ") and len(result.content) < 1024
            uncached(result)
            checks += 1
    return checks


def unavailable(origin, operator, cause):
    result = call(origin, "GET", META, 200, operator)
    info = result.json()
    assert info["available"] is False and info["sha256"] is None and info["size"] is None
    uncached(result)
    uncached(call(origin, "GET", FILE, 404, operator))
    denied(origin, 401, API, '"private"')
    print("PASS", cause, "is withheld from authenticated users, anonymous requests remain protected", flush=True)


def api_cases(origin, operator, demo, expected):
    token = login(origin, "demo", demo)
    etag = '"' + expected["sha256"] + '"'
    result = {
        "anonymous": denied(origin, 401, {}, etag),
        "anonymousWithApiVersion": denied(origin, 401, API, etag),
        "authenticatedWithoutVersion": denied(origin, 426, {"Authorization": "Bearer " + token}, etag),
        "incompatibleVersion": denied(origin, 426, headers(token) | {"X-AdminCore-Api": "99"}, etag),
    }
    for user in (token, operator):
        response = call(origin, "GET", META, 200, user)
        assert response.json() == expected
        uncached(response)
        head = call(origin, "HEAD", FILE, 200, user)
        uncached(head)
        assert head.headers["ETag"] == etag and int(head.headers["Content-Length"]) == expected["size"]
        assert "attachment" in head.headers["Content-Disposition"]
        block = requests.get(origin + FILE, headers=headers(user) | {"Range": "bytes=0-31"}, timeout=15)
        uncached(block)
        assert block.status_code == 206 and len(block.content) == 32 and block.content.startswith(b"MZ")
        assert block.headers["Content-Range"] == f"bytes 0-31/{expected['size']}"
    paths = ["/" + NAME, "/downloads/" + NAME, "/desktop-download/" + NAME, "/wwwroot/" + NAME,
             "/desktop-download/" + NAME + ".sha256", "/downloads/private-staging-marker.txt"]
    for path in paths:
        call(origin, "GET", path, 404)
    call(origin, "PUT", "/api/admin/access", 200, operator, {"restricted": True})
    try:
        result["restrictedOrdinaryUser"] = denied(origin, 503, headers(token), etag)
        assert call(origin, "GET", META, 200, operator).json() == expected
        uncached(call(origin, "HEAD", FILE, 200, operator))
    finally:
        call(origin, "PUT", "/api/admin/access", 200, operator, {"restricted": False})
    call(origin, "POST", "/api/auth/logout", 204, token)
    result["loggedOut"] = denied(origin, 401, headers(token), etag)
    token = login(origin, "demo", demo)
    new_password = secrets.token_urlsafe(24)
    call(origin, "PUT", "/api/admin/users/demo", 200, operator, {"password": new_password})
    result["revokedByPasswordReset"] = denied(origin, 401, headers(token), etag)
    token = login(origin, "demo", new_password)
    call(origin, "PUT", "/api/admin/users/demo", 200, operator, {"active": False})
    result["deactivated"] = denied(origin, 401, headers(token), etag)
    print("PASS anonymous, conditional, range, no-cache, version, access restrictions, logout and administrative revocation", flush=True)
    return {"deniedRequestsPerCase": result, "alternativePublicPaths404": paths,
            "authenticatedHeadAndRange": ["demo", "operator"], "restrictedOperatorAllowed": True}


def web_user(browser, origin, user, password, expected, out):
    context = browser.new_context(viewport={"width": 1220, "height": 760}, locale="uk-UA")
    page = context.new_page()
    protected, errors = [], []

    def observe(req):
        url = urlsplit(req.url)
        if url.path in (FILE, META):
            request_headers = req.all_headers()
            protected.append((url.path, bool(url.query), request_headers.get("authorization", "").startswith("Bearer "),
                              request_headers.get("x-admincore-api")))

    page.on("request", observe)
    page.on("pageerror", lambda error: errors.append(str(error)))
    page.goto(origin, wait_until="networkidle")
    sign_in = page.get_by_role("button", name="Увійти")
    expect(sign_in).to_be_visible()
    expect(page.get_by_text("Завантажити Desktop", exact=False)).to_have_count(0)
    expect(page.locator('a[href*="downloads/desktop"]')).to_have_count(0)
    assert not protected
    if user == "demo":
        page.screenshot(path=out / "login.png", animations="disabled")
    page.get_by_label("Ім’я користувача").fill(user)
    page.get_by_label("Пароль", exact=True).fill(password)
    with page.expect_response(lambda r: urlsplit(r.url).path == "/api/auth/login" and r.ok) as logged_in:
        sign_in.click()
    session = logged_in.value.json()
    assert session["isAdmin"] == (user == "operator") and session["permissions"] == []
    card = page.locator(".desktop-download")
    button = card.get_by_role("button", name="Завантажити Desktop")
    expect(page.get_by_role("heading", name="Мій простір")).to_be_visible()
    expect(card.get_by_text("Windows x64 · v2.1.0")).to_be_visible()
    with page.expect_download() as downloaded:
        button.click()
    file = downloaded.value
    size = file.path().stat().st_size
    assert size == expected["size"] and file.suggested_filename == NAME and fingerprint(file.path()) == expected["sha256"]
    assert urlsplit(file.url).scheme == "blob" and "?" not in file.url
    assert {r[0] for r in protected} == {META, FILE} and all(r[1:] == (False, True, "2") for r in protected)
    card.get_by_text("SHA-256", exact=True).click()
    expect(card.get_by_text(expected["sha256"], exact=True)).to_be_visible()
    if user == "demo":
        page.screenshot(path=out / "workspace-download.png", animations="disabled")
        # Exercise the browser-side integrity check with an explicitly substituted response.
        unexpected = []
        page.on("download", lambda _: unexpected.append(True))
        page.route("**" + FILE, lambda route: route.fulfill(body=b"test-corrupt", content_type="application/octet-stream"))
        button.click()
        expect(card.get_by_role("status")).to_contain_text("Контрольна сума")
        assert not unexpected
        page.unroute("**" + FILE)
    page.get_by_role("button", name="Вийти").click()
    expect(sign_in).to_be_visible()
    expect(page.get_by_text("Завантажити Desktop", exact=False)).to_have_count(0)
    denied(origin, 401, headers(session["token"]), '"' + expected["sha256"] + '"')
    assert not errors, errors
    context.close()
    print(f"PASS Chromium {user}: anonymous login form, authenticated SHA-verified file, logout", flush=True)
    return {"username": user, "admin": user == "operator", "permissions": [], "browserDownload": NAME,
            "sha256": expected["sha256"], "size": size, "bearerHeader": True, "apiVersion": 2,
            "urlQuery": False, "anonymousMetadataRequests": 0, "loggedOutRequestsRejected": 8, "pageErrors": errors}


def linux_path(path):
    return subprocess.check_output(["wsl", "-d", "Ubuntu", "--exec", "wslpath", "-a", str(path.resolve())],
                                   encoding="utf8").strip()


def run(args):
    args.out.mkdir(parents=True, exist_ok=True)
    assert args.installer.name == NAME
    expected = dict(available=True, version="2.1.0", platform="Windows x64", fileName=NAME,
                    size=args.installer.stat().st_size, sha256=fingerprint(args.installer))
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    origin = f"http://127.0.0.1:{port}"
    command = ["wsl", "-d", "Ubuntu", "-u", "root", "--exec", "bash",
               linux_path(Path(__file__).with_name("desktop-distribution-lab.sh")),
               linux_path(args.server), linux_path(args.installer), str(port)]
    operator_password, demo_password = secrets.token_urlsafe(24), secrets.token_urlsafe(24)
    with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as lab:
        def advance(command, reply):
            lab.stdin.write((command + "\n").encode())
            lab.stdin.flush()
            assert lab.stdout.readline().decode().strip() == reply, "Disposable Linux fixture failed to advance"
        try:
            advance(operator_password, "initialized")
            advance("absent", "ready absent")
            operator = login(origin, "operator", operator_password)
            unavailable(origin, operator, "absent Setup")
            advance("corrupt", "ready corrupt")
            unavailable(origin, operator, "checksum mismatch")
            advance("valid", "ready valid")
            assert call(origin, "GET", "/api/version", 200).json()["version"] == "2.1.1"
            call(origin, "POST", "/api/admin/users", 201, operator,
                 {"username": "demo", "password": demo_password, "permissions": []})
            with sync_playwright() as playwright:
                browser = playwright.chromium.launch(headless=True)
                runs = [web_user(browser, origin, user, password, expected, args.out)
                        for user, password in (("demo", demo_password), ("operator", operator_password))]
                chromium = browser.version
                browser.close()
            api = api_cases(origin, operator, demo_password, expected)
            call(origin, "POST", "/api/auth/logout", 204, operator)
        finally:
            lab.stdin.close()
            lab.wait(timeout=60)
    assert lab.returncode == 0
    record = {"server": "2.1.1 · native Linux x64 in WSL Ubuntu, disposable PostgreSQL cluster",
              "browser": "Chromium " + chromium + " (headless)", "desktop": expected, "ui": runs, "api": api,
              "missingAndMismatchedSetup": "available=false, 404 for authenticated users, 401 without login",
              "browserIntegrityFailure": "An explicitly substituted invalid response was rejected before saving"}
    (args.out / "results.json").write_text(json.dumps(record, indent=2, ensure_ascii=False) + "\n", encoding="utf8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("server", type=Path)
    parser.add_argument("installer", type=Path)
    parser.add_argument("out", type=Path)
    run(parser.parse_args())
