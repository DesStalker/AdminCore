"""Exercise RC3 privacy, aggregate transitions, scoped queues and categorized input on a private restore."""
import argparse
import os
import secrets
from pathlib import Path
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


def verify(server, output):
    assert urlsplit(server).hostname in {"localhost", "127.0.0.1", "::1"}, "Requires an isolated local server"
    room = {"moduleId":"reference-fixture", "entityType":"room", "entityId":"lab-204"}
    printer = {"moduleId":"printers", "entityType":"printer", "entityId":"sim-archive-02"}
    with sync_playwright() as pw:
        http = pw.request.new_context(base_url=server, extra_http_headers={"X-AdminCore-Api":"2"})

        def request(verb, path, token=None, body=None, status=200):
            head = {"Authorization":"Bearer "+token} if token else {}
            if path.startswith(("modules/tasks/actions/", "broker/tasks/")):
                head["X-AdminCore-Module-Version"]=tasks_version
            result=http.fetch("/api/"+path,method=verb,headers=head,data=body,max_redirects=0)
            assert result.status==status, f"{verb} {path}: expected {status}, got {result.status}"
            return result.json() if result.body() else None

        admin_name=os.environ["ADMINCORE_TEST_USERNAME"]
        admin=request("POST","auth/login",body={"username":admin_name,"password":os.environ["ADMINCORE_TEST_PASSWORD"]})["token"]
        tasks_version=next(m["version"] for m in request("GET","modules",admin) if m["id"]=="tasks")
        users=[];tokens=[];tickets=[]
        def action(name, actor, body, status=200):
            return request("POST","modules/tasks/actions/"+name,actor,body,status)
        def metrics(key,actor,code=200):
            data=request("POST","broker/tasks/tasks.active-summary",actor,key,code)
            if code==200:
                assert set(data)=={"activeTickets","uniqueAuthors"}
                return data["activeTickets"],data["uniqueAuthors"]
        def add_user(grants):
            name="q3-"+secrets.token_hex(4);password=secrets.token_urlsafe(28)
            request("POST","admin/users",admin,{"username":name,"password":password,"permissions":grants},201)
            users.append(name)
            token=request("POST","auth/login",body={"username":name,"password":password})["token"];tokens.append(token)
            return token
        def update(ticket, **kwargs):
            t=action("get",admin,{"id":ticket})["ticket"]
            return action("update",admin,{"id":ticket,"status":t["status"],"assignee":t["assignee"],"revision":t["revision"],**kwargs})
        try:
            request("PUT","admin/modules/reference-fixture/enabled",admin,{"enabled":True})
            author=add_user(["tasks.view","tasks.create","printers.view","reference-fixture.view"])
            other=add_user(["tasks.view","printers.view"])
            no_tasks=add_user(["reference-fixture.view"])
            metrics(room,other,403);metrics(room,no_tasks,403);metrics({**room,"entityId":"missing"},author,404)
            assert metrics(room,author)==(0,0), "Fixture requires zero active room tickets at start"
            counted=metrics(printer,author)
            for actor,refs in [(author,[room,printer,room]),(author,[room]),(admin,[room])]:
                tickets.append(action("create",actor,{"description":"Огляд обладнання навчального корпусу","priority":"normal","references":refs})["id"])
            assert metrics(room,author)==(3,2) and metrics(printer,author)[0]==counted[0]+1
            t=tickets[0];action("get",author,{"id":tickets[2]},404)
            action("update",author,{"id":t,"revision":1,"priority":"high","status":"new","assignee":None},403)
            update(t,priority="high",status="in_progress",assignee=admin_name)
            action("update",admin,{"id":t,"revision":1,"priority":"low","status":"new","assignee":None},409)
            result=action("get",author,{"id":t});event=[e for e in result["history"] if e["kind"]=="priority"]
            assert len(event)==1 and (event[0]["before"],event[0]["after"])==("normal","high") and result["ticket"]["revision"]==2
            q=lambda actor,scope: {x["id"] for x in action("list",actor,{"scope":scope})["items"]}
            assert t in q(admin,"assigned") and t not in q(admin,"unassigned") and tickets[1] in q(admin,"unassigned")
            assert tickets[2] in q(admin,"authored") and t not in q(admin,"authored") and tickets[2] not in q(author,"unassigned")
            update(t,status="completed");assert metrics(room,author)==(2,2)
            update(tickets[1],status="completed");assert metrics(room,author)==(1,1)
            update(t,status="new");assert metrics(room,author)==(2,2)
            update(t,status="completed");update(tickets[2],status="completed")
            assert metrics(room,author)==(0,0) and metrics(printer,author)==counted
            print("PASS aggregate 0 -> 3/2 -> 2/2 -> 1/1 -> reopened 2/2 -> 0; multi-object and repeated references, private ticket detail, inaccessible object and no Tasks permission")
            print("PASS priority event with before/after, revision conflict, denied edits, assigned/unassigned/authored lists")
            if output:
                output.mkdir(parents=True,exist_ok=True)
                browser=pw.chromium.launch()
                for theme,width in [("light",860),("dark",1280)]:
                    page=browser.new_page(viewport={"width":width,"height":880},color_scheme=theme)
                    page.goto(server)
                    page.get_by_label("Ім’я користувача").fill(admin_name)
                    try:
                        page.get_by_label("Пароль",exact=True).fill(os.environ["ADMINCORE_TEST_PASSWORD"])
                    except Exception:
                        raise RuntimeError("Login form did not accept input") from None
                    page.get_by_role("button",name="Увійти").click()
                    def module_nav():
                        menu=page.get_by_role("button",name="Меню",exact=True)
                        if menu.is_visible() and menu.get_attribute("aria-expanded")=="false":menu.click()
                        page.get_by_role("button",name="Task Manager",exact=True).click()
                    module_nav();panel=page.locator("ac-tasks")
                    panel.get_by_role("button",name="Нова заявка").click()
                    editor=panel.get_by_label("Опис заявки")
                    high=panel.get_by_role("radio",name="Високий");high.check();expect(high).to_be_checked()
                    editor.fill("Перевірте обладнання @")
                    cat=panel.get_by_role("option",name="Приміщення",exact=True);expect(cat).to_be_visible()
                    expect(panel.get_by_role("option",name="Принтери",exact=True)).to_be_visible()
                    form=editor.bounding_box();menu=panel.get_by_role("listbox").bounding_box()
                    assert menu["height"]<225 and menu["y"]<form["y"]+form["height"]
                    if theme=="light":page.screenshot(path=output/"web-categories.png")
                    cat.click();expect(panel.get_by_role("option",name="Лабораторія 204")).to_be_visible()
                    editor.press("ArrowLeft");expect(cat).to_be_visible();editor.press("Escape")
                    expect(panel.get_by_role("listbox")).not_to_be_visible()
                    editor.press_sequentially("204");obj=panel.get_by_role("option",name="Лабораторія 204");expect(obj).to_be_visible()
                    editor.press("ArrowDown");editor.press("Enter");expect(panel.get_by_role("button",name="Редагувати згадку Лабораторія 204")).to_be_visible()
                    panel.get_by_role("button",name="До списку").click()
                    panel.get_by_role("button",name="Призначені мені").click()
                    panel.get_by_role("button",name=f"#{t} · Огляд обладнання навчального корпусу",exact=True).click()
                    comment=panel.get_by_label("Коментар",exact=True);start=comment.element_handle()
                    comment.fill("Уточнити час наступної перевірки")
                    page.get_by_role("button",name="Оновити поточний екран").click()
                    expect(comment).to_have_value("Уточнити час наступної перевірки");assert start.evaluate("e => e.isConnected")
                    panel.get_by_role("radio",name="Низький").check();panel.get_by_role("radio",name="У роботі").check()
                    if theme=="dark":
                        panel.get_by_role("button",name="Зберегти зміни").click()
                        expect(panel.get_by_text("Пріоритет · Високий → Низький",exact=True)).to_be_visible()
                        page.screenshot(path=output/"web-detail.png")
                    page.close()
                browser.close()
                print("PASS light/dark Chromium: categories, independent room, keyboard navigation, selection, coloured controls, refresh preserves representative draft, saved detail")
            request("PUT","admin/modules/tasks/enabled",admin,{"enabled":False})
            metrics(room,author,503)
            print("PASS disabled Tasks unavailable")
        finally:
            request("PUT","admin/modules/tasks/enabled",admin,{"enabled":True})
            for ticket in tickets:update(ticket,status="completed")
            for token in tokens:request("POST","auth/logout",token,status=204)
            for username in users:request("PUT","admin/users/"+username,admin,{"active":False})
            request("POST","auth/logout",admin,status=204);http.dispose()


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("--server",required=True);p.add_argument("--evidence",type=Path)
    args=p.parse_args();verify(args.server,args.evidence)
