"""Run the RC.4.1 Tasks upgrade and delivery scenarios in a fresh disposable PostgreSQL cluster.

Example on Windows (PowerShell):
python tests/rc41-events-api.py artifacts/rc4.1/local artifacts/rc4/modules artifacts/rc4.1/modules
"""
import argparse
import importlib.util
import json
from pathlib import Path
import secrets
import tempfile
import uuid

spec = importlib.util.spec_from_file_location("rc4_lab", Path(__file__).with_name("rc4-events-api.py"))
lab_tools = importlib.util.module_from_spec(spec)
spec.loader.exec_module(lab_tools)
check, until = lab_tools.check, lab_tools.until

KIND = "created_unassigned"
SUPPORT = ["tasks.view", "tasks.manage", "notifications.view"]


def exercise(lab, packages, legacy_sink):
    admin = lab.login("qaadmin", lab.admin_password)
    api = lab.api
    for name in ("Tasks", "Notifications", "Printers"):
        lab.install(admin, name)
    tasks_db = lab.moddb("tasks")
    inbox_db = lab.moddb("notifications")

    def action(token, operation, **values):
        return lab.action(token, "tasks", operation, values)

    def notify(token, operation, **values):
        return lab.action(token, "notifications", operation, values)

    def edit(name, **values):
        return api("PUT", "/api/admin/users/" + name, admin, values)

    passwords = {}

    def account(name, permissions, **extra):
        password = secrets.token_urlsafe(20)
        passwords[name] = password
        api("POST", "/api/admin/users", admin,
            dict(username=name, permissions=permissions, password=password, **extra), status=201)
        return lab.login(name, password)

    def create(token):
        return action(token, "create", priority="normal", description="Перевірка маршрутизації")["id"]

    def upgrade(module, path):
        result = api("PUT", f"/api/admin/modules/{module}/package", admin, path.read_bytes(), lab.versions[module])
        check(result["id"] == module and result["available"], "upgrade to " + path.name)
        lab.versions[module] = result["version"]

    def entries(token, ticket):
        return [item for item in notify(token, "list", limit=100)["items"] if item["objectId"] == str(ticket)]

    def set_enabled(enabled):
        api("PUT", "/api/admin/modules/notifications/enabled", admin, dict(enabled=enabled))

    def set_policy(mode, assignee=None):
        revision = action(admin, "assignment-settings")["revision"]
        action(admin, "set-assignment", revision=revision, mode=mode, assignee=assignee)

    def recipients(ticket):
        return set(lab.sql(inbox_db, f"SELECT recipient FROM inbox_messages WHERE source='tasks' AND object_id='{int(ticket)}'").splitlines())

    def settled():
        until(lambda: lab.sql(tasks_db, "SELECT count(*) FROM ac_event_outbox") == "0")

    author = account("requester", ["tasks.view", "tasks.create", "notifications.view"])
    worker = account("support", SUPPORT + ["tasks.create"])
    group = api("POST", "/api/admin/groups", admin,
                dict(name="Support test group", color="#800020", permissions=["tasks.manage"]), status=201)
    grouped = account("groupworker", ["tasks.view", "notifications.view"], groupIds=[group["id"]])
    outsider = account("other", ["tasks.view", "notifications.view"])
    account("nobase", ["tasks.manage", "notifications.view"])
    account("noinbox", ["tasks.view", "tasks.manage"])
    account("inactive", SUPPORT)
    edit("inactive", active=False)
    original = create(author)
    check(not entries(worker, original), "RC.4 manual ticket has no previous creation notification")
    upgrade("tasks", packages / "Tasks-1.4.1.acmod")
    check(action(author, "get", id=original)["ticket"]["assignee"] is None and not recipients(original),
          "upgrade preserves previous ticket and does not backfill")
    hybrid = create(author)
    until(lambda: entries(worker, hybrid))
    check(entries(worker, hybrid)[0]["personal"], "RC.4 sink handles new permission-selected personal events")
    if not legacy_sink:
        upgrade("notifications", packages / "Notifications-1.0.1.acmod")
    worker_types = notify(worker, "settings")["categories"]
    admin_types = notify(admin, "settings")["categories"]
    old_tasks = {"assigned","reassigned","unassigned","started","completed","reopened","commented"}
    check({t["kind"] for t in worker_types if t["source"] == "tasks"} == old_tasks | {KIND} and
          {t["kind"] for t in admin_types if t["source"] == "printers"} == {"planned","unavailable","repair","restored"},
          "eight Task Manager and four Printer Monitoring event categories")
    check(KIND not in {t["kind"] for t in notify(outsider, "settings")["categories"]},
          "ordinary ticket viewers cannot enable support-only category")
    lab.action(outsider, "notifications", "save-settings",
               dict(categories=[dict(source="tasks", kind=KIND, enabled=True)]), status=400)

    previous = lab.sql(tasks_db, "SELECT (SELECT count(*) FROM tickets), (SELECT count(*) FROM ticket_history)")
    lab.sql(tasks_db, """
        ALTER TABLE ac_event_outbox ADD CONSTRAINT qa_unavailable_outbox
        CHECK (kind <> 'created_unassigned')
    """)
    lab.action(author, "tasks", "create", dict(priority="normal", description="Must roll back"), status=503)
    lab.sql(tasks_db, "ALTER TABLE ac_event_outbox DROP CONSTRAINT qa_unavailable_outbox")
    check(lab.sql(tasks_db, "SELECT (SELECT count(*) FROM tickets), (SELECT count(*) FROM ticket_history)") == previous,
          "failed event write rolls back the new ticket and its history")

    set_enabled(False)
    manual = create(author)
    row = json.loads(lab.sql(tasks_db, f"SELECT row_to_json(o) FROM ac_event_outbox o WHERE object_id='{manual}'"))
    event_id = str(uuid.UUID(row["id"]))
    check(row["kind"] == KIND and row["recipients"] is None and row["actor"] == "requester",
          "manual create commits ticket and one permission-selected outbox row while sink is disabled")
    until(lambda: int(lab.sql(tasks_db, f"SELECT attempts FROM ac_event_outbox WHERE id='{event_id}'")) > 0)
    set_enabled(True)
    until(lambda: entries(worker, manual))
    settled()
    expected = {"qaadmin", "groupworker", "support"}
    check(recipients(manual) == expected, "delivery is restricted to active direct or group support staff with inbox access")
    received, = entries(worker, manual)
    check(received["title"] == "Нова заявка потребує опрацювання" and received["importance"] == "normal" and received["personal"],
          "localized support event is personal and normal importance")
    check(not entries(author, manual) and not entries(outsider, manual), "author and ordinary viewer receive no notification")
    lab.action(outsider, "notifications", "open", dict(id=received["id"]), status=404)
    group_message, = entries(grouped, manual)
    edit("groupworker", groupIds=[])
    check(not entries(grouped, manual), "losing inherited support permission immediately hides historic object")
    lab.action(grouped, "notifications", "open", dict(id=group_message["id"]), status=404)
    edit("groupworker", groupIds=[group["id"]])
    # Replay the same committed source event, as if its acknowledgement had been lost.
    original_row = json.dumps(row).replace("'", "''")
    lab.sql(tasks_db, f"""
        INSERT INTO ac_event_outbox(id,kind,object_id,actor,recipients,occurred_at)
        SELECT id,kind,object_id,actor,recipients,occurred_at
        FROM jsonb_populate_record(NULL::ac_event_outbox,'{original_row}'::jsonb)
    """)
    settled()
    check(len(entries(worker, manual)) == 1 and entries(worker, manual)[0]["id"] == received["id"] and
          recipients(manual) == expected, "redelivery of the same committed staff event preserves one inbox row per recipient")
    notify(worker, "save-settings", categories=[dict(source="tasks", kind=KIND, enabled=False)])
    muted_ticket = create(author)
    until(lambda: entries(grouped, muted_ticket))
    check(recipients(muted_ticket) == {"qaadmin", "groupworker"}, "support user can opt out of the new category")
    notify(worker, "save-settings", categories=[dict(source="tasks", kind=KIND, enabled=True)])
    own = create(worker)
    until(lambda: entries(grouped, own))
    check("support" not in recipients(own), "a worker who created a ticket does not receive their own staff alert")
    set_policy("fixed", "support")
    assigned = create(author)
    until(lambda: entries(worker, assigned))
    settled()
    check(recipients(assigned) == {"support"} and [m["kind"] for m in entries(worker, assigned)] == ["assigned"],
          "successful automatic assignment sends only the existing named personal event")
    for reason in ("permission", "deactivation"):
        edit("support", **({"permissions":["tasks.view","notifications.view"]} if reason == "permission" else {"active":False}))
        fallback = create(author)
        until(lambda: entries(grouped, fallback))
        check(action(author, "get", id=fallback)["ticket"]["assignee"] is None and
              recipients(fallback) == {"qaadmin","groupworker"} and [m["kind"] for m in entries(grouped, fallback)] == [KIND],
              reason + " fallback creates one unassigned support event")
        edit("support", permissions=SUPPORT, active=True)
    worker = lab.login("support", passwords["support"])

    # Scale the role-based audience past the named-recipient limit in this disposable cluster.
    lab.sql("admincore", """
        INSERT INTO core_accounts(username,password_hash,is_admin,permissions)
        SELECT 'bulk-'||n,'no-login-test',false,ARRAY['tasks.view','tasks.manage','notifications.view']
        FROM generate_series(1,130) AS staff(n)
    """)
    set_policy("manual")
    many = create(author)
    until(lambda: len(recipients(many)) == 133)
    check(len(recipients(many)) == 133, "all 133 eligible recipients receive the event without a named-recipient cutoff")
    notify(worker, "read", id=received["id"])
    check(not [m for m in notify(worker, "list", filter="unread", limit=100)["items"] if m["id"] == received["id"]]
          and entries(worker, manual)[0]["read"], "reading removes the item from unread but retains it in history")
    notify(worker, "read-all")
    check(notify(worker, "list", filter="unread")["total"] == 0 and notify(worker, "list")["total"] > 0,
          "mark all affects only unread state in the worker's own inbox")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("server", type=Path)
    parser.add_argument("rc4_packages", type=Path)
    parser.add_argument("packages", type=Path)
    parser.add_argument("--legacy-sink", action="store_true", help="Exercise RC.4 Notifications throughout")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="AdminCore-RC41-events-") as work:
        lab = lab_tools.Lab(args.server, args.rc4_packages, work)
        try:
            lab.start()
            exercise(lab, args.packages, args.legacy_sink)
        finally:
            lab.close()
