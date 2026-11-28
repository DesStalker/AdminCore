import { action, dialog, element, icon, message } from "./ui.js";
export function changedKeys(before, after) {
    let differences = 0;
    for (const key of new Set([...before.keys(), ...after.keys()]))
        if (before.get(key) !== after.get(key))
            differences++;
    return differences;
}
export function changedMembers(before, after) {
    const previous = new Set(before);
    const current = new Set(after);
    return [...previous].filter(x => !current.has(x)).length + [...current].filter(x => !previous.has(x)).length;
}
// A session belongs to one selected record and its original server revision.
// Session callbacks rebuild from the server response after save or a fresh read after cancel.
export class RecordEditor {
    form;
    ops;
    tabs = element("div", "", "tabs");
    center = element("div", "", "editor-center");
    footer = element("footer", "", "form-footer");
    notice = element("p", "", "edit-state");
    error = element("p", "", "edit-error");
    submit;
    cancel;
    badges = [];
    pages = [];
    waiting = false;
    asking = false;
    constructor(form, ops, saveLabel) {
        this.form = form;
        this.ops = ops;
        this.notice.setAttribute("role", "status");
        this.error.setAttribute("role", "alert");
        this.error.hidden = true;
        this.center.append(this.error);
        this.submit = element("button", saveLabel, "button primary");
        this.submit.type = "submit";
        this.submit.insertAdjacentHTML("afterbegin", icon("check", 16));
        this.cancel = action("Скасувати зміни", "button", () => void this.run("restore"), "close");
        const actions = element("div", "", "form-actions");
        actions.append(this.cancel, this.submit);
        this.footer.append(this.notice, actions);
        form.oninput = form.onchange = () => this.update();
        form.onsubmit = event => { event.preventDefault(); void this.run("persist"); };
        form.append(this.tabs, this.center, this.footer);
    }
    tab(name, pane, activate) {
        const button = action(name, "tab", activate);
        const badge = element("span", "", "edit-counter");
        badge.hidden = true;
        button.setAttribute("aria-label", name);
        button.append(badge);
        this.badges.push(badge);
        this.pages.push(pane);
        this.tabs.append(button);
        this.center.append(pane);
    }
    show(index) {
        this.pages.forEach((page, i) => {
            page.hidden = i !== index;
            this.tabs.children[i].setAttribute("aria-pressed", String(i === index));
        });
        this.center.scrollTop = 0;
    }
    get busy() { return this.waiting; }
    hasChanges = () => this.waiting || this.ops.counts().some(n => n > 0);
    update(saved = false) {
        const counts = this.ops.counts();
        let total = 0;
        counts.forEach((n, i) => {
            total += n;
            if (!this.badges[i])
                return;
            this.badges[i].textContent = String(n);
            this.badges[i].hidden = !n;
            const tab = this.tabs.children[i];
            if (n)
                tab.setAttribute("aria-description", "Змінено параметрів · " + n);
            else
                tab.removeAttribute("aria-description");
        });
        this.notice.dataset.state = this.waiting ? "busy" : total ? "dirty" : "clean";
        this.notice.dataset.count = String(total);
        this.notice.textContent = this.waiting ? "Триває запит…" : total ? "Незбережені зміни · " + total :
            saved ? "Зміни збережено" : "Усі зміни збережено";
        this.submit.disabled = this.cancel.disabled = this.waiting || !total;
    }
    async run(kind) {
        if (this.waiting)
            return false;
        if (kind === "persist" && !this.form.reportValidity())
            return false;
        this.waiting = true;
        this.error.hidden = true;
        this.center.inert = this.tabs.inert = true;
        this.update();
        try {
            await this.ops[kind]();
            return true;
        }
        catch (failure) {
            const detail = message(failure);
            this.error.textContent = /Профіль змінився|Групу змінено/.test(detail)
                ? detail + " Скасуйте локальні зміни, щоб відкрити актуальну версію." : detail;
            this.error.hidden = false;
            this.center.scrollTop = 0;
            return false;
        }
        finally {
            this.waiting = false;
            this.center.inert = this.tabs.inert = false;
            this.update();
        }
    }
    async confirmLeave() {
        if (this.waiting || this.asking)
            return false;
        if (!this.hasChanges())
            return true;
        this.asking = true;
        try {
            const modal = dialog("Незбережені зміни");
            modal.classList.add("editor-guard");
            const counts = this.ops.counts();
            modal.append(element("p", "Запис «" + this.ops.title + "». Змінено параметрів · " + counts.reduce((a, b) => a + b, 0)));
            const items = element("ul", "", "guard-counts");
            this.tabs.querySelectorAll("button").forEach((tab, i) => {
                if (!counts[i])
                    return;
                const item = element("li", tab.firstChild?.textContent ?? "");
                item.append(element("span", String(counts[i]), "edit-counter"));
                items.append(item);
            });
            const buttons = element("div", "", "guard-buttons");
            const stay = action("Залишитися", "button", () => modal.close("stay"));
            buttons.append(stay, action("Не зберігати", "button danger", () => modal.close("discard")), action("Зберегти та перейти", "button primary", () => modal.close("save")));
            modal.append(items, buttons);
            const choice = new Promise(resolve => modal.addEventListener("close", () => resolve(modal.returnValue), { once: true }));
            modal.showModal();
            stay.focus();
            const result = await choice;
            return result === "discard" || (result === "save" && await this.run("persist"));
        }
        finally {
            this.asking = false;
        }
    }
}
