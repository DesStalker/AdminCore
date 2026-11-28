"""Round-trip repeated occurrences and reject stale or mismatched snapshots on a restored instance."""
import argparse
import configparser
import json
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import Request, urlopen


def run(origin):
    assert urlsplit(origin).hostname in {"localhost", "127.0.0.1", "::1"}
    cfg = configparser.ConfigParser(interpolation=None)
    cfg.read_string("[connection]\n" + Path("credentials.txt").read_text(encoding="utf-8-sig"))
    headers = {"Content-Type": "application/json", "X-AdminCore-Api": "2"}

    def post(route, data, status=200):
        req = Request(origin + "/api/" + route, headers=headers, data=json.dumps(data).encode())
        try:
            with urlopen(req, timeout=12) as result:
                assert result.status == status, (route, result.status, status)
                return json.loads(result.read()) if status != 204 else None
        except HTTPError as error:
            assert error.code == status, (route, error.code, status)

    role = cfg["demo"]
    headers["Authorization"] = "Bearer " + post("auth/login", {"username": role["login"], "password": role["password"]})["token"]
    with urlopen(Request(origin + "/api/modules", headers=headers), timeout=12) as catalog:
        headers["X-AdminCore-Module-Version"] = next(m["version"] for m in json.load(catalog) if m["id"] == "tasks")
    actions = "modules/tasks/actions/"
    try:
        menu = post(actions + "reference-menu", {"moduleId": "printers", "entityType": "printer"})
        item = menu["items"][0]
        key = {k: item[k] for k in ("moduleId", "entityType", "entityId")}
        label = "@" + item["displayName"]
        prefix, between = "  📝 Перевірка ", " і ще раз\n"
        raw = prefix + label + between + label + "  "
        utf16 = lambda value: len(value.encode("utf-16-le")) // 2
        first = {**key, "start": utf16(prefix), "length": utf16(label)}
        second = {**key, "start": utf16(prefix + label + between), "length": utf16(label)}
        refs = [{**key, "displayName":"Назва від клієнта", "icon":"unknown", "spans":[{"start":0,"length":1}]}]
        draft = {"description": raw, "priority": "normal", "references": refs, "mentions": [first, second]}
        for change in (
            {"references": []}, {"mentions": []}, {"mentions": [second, first]},
            {"mentions": [first, first]}, {"mentions": [{**first, "start": first["start"] - 1}]},
            {"mentions": [{**first, "length": 0}]}, {"mentions": [{**first, "start": 2147483647}]},
            {"mentions": [{**first, "entityId":"another"}]}, {"description": raw.replace(label, "@інша назва")},
            {"mentions": None}, {"mentions": [first] * 101}
        ):
            post(actions + "create", {**draft, **change}, 400)
        ticket_id = post(actions + "create", draft)["id"]
        ticket = post(actions + "get", {"id": ticket_id})["ticket"]
        assert ticket["description"] == raw and ticket["mentions"] == draft["mentions"]
        assert len(ticket["references"]) == 1
        snapshot = ticket["references"][0]
        assert (snapshot["icon"], snapshot["displayName"]) == (item["icon"], item["displayName"])
        assert item["icon"] == "printer"
        legacy = post(actions + "create", {"description":"Опис без позицій", "priority":"normal", "references":[key]})
        old = post(actions + "get", {"id":legacy["id"]})["ticket"]
        assert old["mentions"] == [] and old["references"][0]["entityId"] == key["entityId"]
        print("PASS UTF-16, repeated object, whitespace, provider icon, eleven rejected mismatches, legacy references; ticket", ticket_id)
    finally:
        post("auth/logout", {}, 204)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("origin")
    run(parser.parse_args().origin.rstrip("/"))
