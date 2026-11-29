import { action, dialog, element, icon, message, settingHint } from "./ui.js";
export function difference(before, after) {
    if (before !== after)
        return { before: before || "Не вказано", after: after || "Не вказано" };
}
export function grantDifference(before, after) {
    if (before !== after)
        return { before: before ? "Надано" : "Не надано", after: after ? "Буде надано" : "Буде відкликано" };
}
// The row, tab counter and navigation dialog all read the same comparison.
export class ChangeSet {
    fields = [];
    watch(tab, title, row, control, read, projection) {
        const host = row.querySelector(".setting-title, legend") ?? row;
        const existing = host.querySelector(".setting-info");
        const { help, tip } = existing
            ? { help: existing, tip: host.querySelector(".setting-tooltip") }
            : settingHint(title);
        if (!existing)
            host.append(help, tip);
        const normalLabel = help.getAttribute("aria-label");
        const description = control.getAttribute("aria-describedby") || "";
        const pencil = element("span", "", "change-marker");
        pencil.innerHTML = icon("edit", 14);
        help.append(pencil);
        const detail = element("span", "", "draft-detail");
        const transition = element("strong", "", "change-transition");
        const context = element("span", "", "grant-projection");
        detail.append(transition, context);
        tip.prepend(detail);
        this.fields.push({ tab, title, read, paint: (value, confirmed) => {
                const summary = value?.context ?? (confirmed ? undefined : projection?.());
                const explain = !!value || !!summary;
                row.toggleAttribute("data-changed", !!value);
                help.toggleAttribute("data-changed", !!value);
                help.classList.toggle("hint-reserved", !existing && !explain);
                help.setAttribute("aria-label", value ? "Незбережена зміна · " + title : normalLabel);
                detail.hidden = !explain;
                transition.hidden = !value;
                transition.textContent = value ? value.before + " → " + value.after : "";
                context.textContent = summary || "";
                context.hidden = !summary;
                const ids = [description, explain ? tip.id : ""].filter(Boolean).join(" ");
                if (ids)
                    control.setAttribute("aria-describedby", ids);
                else
                    control.removeAttribute("aria-describedby");
                if (!existing && !explain && tip.matches(":popover-open"))
                    tip.hidePopover();
            } });
    }
    read(paint = false, confirmed = false) {
        const changes = [];
        for (const field of this.fields) {
            const value = confirmed ? undefined : field.read();
            if (paint)
                field.paint(value, confirmed);
            if (value)
                changes.push({ ...value, tab: field.tab, title: field.title });
        }
        return changes;
    }
}
// Keep status text outside the label so the accessible name of its input stays stable.
export function fieldContainer(control) {
    const label = control.closest("label");
    const caption = element("span", label.firstChild.textContent, "field-caption");
    label.firstChild.replaceWith(caption);
    const wrapper = element("div", "", "editable-field");
    label.replaceWith(wrapper);
    wrapper.append(label);
    return wrapper;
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
    saveLabel;
    constructor(form, ops, saveLabel) {
        this.form = form;
        this.ops = ops;
        this.saveLabel = saveLabel;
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
    hasChanges = () => this.waiting || !!this.ops.awaitingRead?.() || this.ops.changes.read().length > 0;
    update(saved = false) {
        const awaiting = !!this.ops.awaitingRead?.();
        const changes = this.ops.changes.read(true, awaiting);
        const counts = this.ops.sectionNames.map((_, i) => changes.filter(x => x.tab === i).length);
        const total = changes.length;
        counts.forEach((n, i) => {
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
        this.notice.textContent = this.waiting ? "Триває запит…" : awaiting ? "Створено · очікуємо дані сервера" : total ? "Незбережені зміни · " + total :
            saved ? "Зміни збережено" : "Усі зміни збережено";
        this.submit.lastChild.textContent = awaiting ? "Оновити стан" : this.saveLabel;
        this.submit.disabled = this.waiting || (!total && !awaiting);
        this.cancel.disabled = this.waiting || !total;
    }
    async run(kind) {
        if (this.waiting)
            return false;
        if (kind === "persist" && !this.ops.awaitingRead?.() && !this.form.reportValidity())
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
        if (this.ops.awaitingRead?.())
            return this.run("persist");
        if (!this.hasChanges())
            return true;
        this.asking = true;
        try {
            const modal = dialog("Незбережені зміни");
            modal.classList.add("editor-guard");
            const changes = this.ops.changes.read();
            const header = modal.querySelector("header");
            const warning = element("span", "", "guard-icon");
            warning.innerHTML = icon("warning", 20);
            const subject = element("p", this.ops.title, "guard-subject");
            const heading = element("div", "", "guard-heading");
            heading.append(header.querySelector("h2"), subject);
            header.prepend(warning, heading);
            const details = element("details", "", "guard-details");
            const summary = element("summary", "Переглянути зміни");
            const count = element("span", String(changes.length), "edit-counter");
            count.setAttribute("aria-label", "Змінено параметрів · " + changes.length);
            summary.append(count);
            details.append(summary);
            const list = element("div", "", "guard-change-list");
            this.ops.sectionNames.forEach((name, i) => {
                const section = changes.filter(x => x.tab === i);
                if (!section.length)
                    return;
                list.append(element("h3", name));
                for (const change of section) {
                    const item = element("div", "", "guard-change");
                    item.append(element("strong", change.title), element("span", change.before + " → " + change.after, "change-transition"));
                    if (change.context)
                        item.append(element("small", change.context));
                    list.append(item);
                }
            });
            details.append(list);
            const buttons = element("div", "", "guard-buttons");
            const stay = action("Залишитися", "button", () => modal.close("stay"));
            buttons.append(stay, action("Не зберігати", "button danger", () => modal.close("discard")), action("Зберегти та перейти", "button primary", () => modal.close("save")));
            modal.append(details, buttons);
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
