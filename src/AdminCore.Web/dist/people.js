import { action, dialog, element, icon, initials, json, message, } from "./ui.js";
function input(parent, title, value = "", type = "text") {
    const label = element("label", title);
    const field = element("input");
    field.type = type;
    field.value = value;
    label.append(field);
    parent.append(label);
    return field;
}
function toggle(parent, title, checked, description = "") {
    const row = element("label", "", "toggle-row"), copy = element("span", "", "row-copy");
    copy.append(element("strong", title));
    if (description)
        copy.append(element("small", description));
    const field = element("input");
    field.type = "checkbox";
    field.className = "switch";
    field.checked = checked;
    field.setAttribute("aria-label", title);
    row.append(copy, field);
    parent.append(row);
    return field;
}
function identity(p) {
    const head = element("div", "", "identity");
    head.append(element("span", p ? initials(p.displayName || p.username) : "+", "avatar large"));
    const copy = element("div", "", "row-copy");
    copy.append(element("h2", p ? p.displayName || p.username : "Новий обліковий запис"));
    if (p)
        copy.append(element("small", "@" + p.username));
    head.append(copy);
    if (p)
        head.append(element("span", p.active ? "Активний" : "Деактивовано", "badge " + (p.active ? "good" : "quiet")));
    return head;
}
export async function accountsPanel(body, request) {
    const [users, groups] = await Promise.all([
        request("/api/admin/users").then((r) => r.json()),
        request("/api/admin/modules").then((r) => r.json()),
    ]);
    const layout = element("div", "", "people-layout"), directory = element("section", "", "directory"), form = element("form", "", "user-form surface");
    const toolbar = element("div", "", "section-bar");
    const heading = element("h2", "Облікові записи");
    const count = element("span", String(users.length), "count");
    heading.append(count);
    const create = action("Створити користувача", "button primary", () => select(undefined), "add");
    toolbar.append(heading, create);
    const searchbox = element("label", "", "searchbox");
    searchbox.innerHTML = icon("search", 16);
    const search = element("input");
    search.type = "search";
    search.placeholder = "Знайти користувача";
    search.setAttribute("aria-label", "Пошук користувачів");
    searchbox.append(search);
    const links = element("div", "", "user-links");
    directory.append(searchbox, links);
    layout.append(directory, form);
    body.replaceChildren(toolbar, layout);
    let selected;
    let activeTab = "Профіль";
    function drawList() {
        links.replaceChildren();
        const q = search.value.trim().toLocaleLowerCase();
        for (const u of users.filter((p) => (p.username + " " + p.displayName + " " + p.workplace)
            .toLocaleLowerCase()
            .includes(q))) {
            const btn = action("", "user-row", () => {
                activeTab = "Профіль";
                select(u);
            });
            if (u.username === selected)
                btn.setAttribute("aria-current", "true");
            const copy = element("span", "", "row-copy");
            copy.append(element("strong", u.displayName || u.username), element("small", u.username +
                " · " +
                (!u.active
                    ? "Деактивовано"
                    : u.isAdmin
                        ? "Адміністратор"
                        : "Користувач")));
            btn.append(element("span", initials(u.displayName || u.username), "avatar"), copy);
            links.append(btn);
        }
        if (!links.childElementCount)
            links.append(element("p", "Користувачів не знайдено.", "empty"));
        count.textContent = String(users.length);
    }
    function select(user) {
        selected = user?.username;
        drawList();
        form.replaceChildren(identity(user));
        if (!user)
            activeTab = "Профіль";
        const tabs = element("div", "", "tabs");
        const fieldsPane = element("section", "", "form-pane"), rightsPane = element("section", "", "form-pane");
        const show = (name) => {
            activeTab = name;
            fieldsPane.hidden = name !== "Профіль";
            rightsPane.hidden = name === "Профіль";
            for (const b of tabs.querySelectorAll("button"))
                b.setAttribute("aria-pressed", String(b.textContent?.trim() === name));
        };
        for (const label of ["Профіль", "Дозволи"])
            tabs.append(action(label, "tab", () => show(label)));
        form.append(tabs, fieldsPane, rightsPane);
        const fields = element("div", "", "form-grid");
        fieldsPane.append(fields);
        const login = input(fields, "Логін", user?.username);
        login.required = true;
        login.maxLength = 64;
        login.readOnly = !!user;
        login.autocomplete = "off";
        const name = input(fields, "Ім’я", user?.displayName);
        name.maxLength = 120;
        const place = input(fields, "Робоче місце / кабінет", user?.workplace);
        place.maxLength = 160;
        const contact = input(fields, "Контакти", user?.contact);
        contact.maxLength = 240;
        const notes = input(fields, "Примітки", user?.notes);
        notes.maxLength = 1600;
        const pwd = input(fields, user ? "Новий пароль (за потреби)" : "Пароль", "", "password");
        pwd.autocomplete = "new-password";
        pwd.minLength = 12;
        pwd.maxLength = 256;
        pwd.required = !user;
        for (const field of fields.querySelectorAll("input"))
            field.addEventListener("invalid", () => show("Профіль"));
        const accountStatus = element("div", "", "settings-block");
        fieldsPane.append(accountStatus);
        const active = toggle(accountStatus, "Активний обліковий запис", user?.active ?? true);
        active.disabled = !user;
        const admin = toggle(accountStatus, "Адміністратор платформи", user?.isAdmin ?? false, "Повний доступ до налаштувань, користувачів і модулів.");
        const grants = new Map();
        for (const g of groups.sort((a, b) => a.name.localeCompare(b.name, "uk"))) {
            const group = element("fieldset", "", "grant-group"), legend = element("legend", g.name);
            legend.insertAdjacentHTML("afterbegin", icon(g.icon ?? "module", 17));
            group.append(legend);
            rightsPane.append(group);
            const names = new Set([
                g.permission,
                ...Object.values(g.actionPermissions),
                ...Object.values(g.capabilityPermissions),
            ]);
            const words = {
                view: "Перегляд",
                use: "Використання",
                create: "Створення",
                manage: "Керування",
                ingest: "Приймання телеметрії",
            };
            for (const perm of names) {
                const base = perm === g.permission;
                const f = toggle(group, base ? "Доступ до модуля" : (words[perm.split(".").at(-1)] ?? perm), user?.permissions.includes(perm) ?? false, perm);
                f.title = perm;
                f.dataset.permission = perm;
                if (base)
                    f.closest("label").classList.add("grant-base");
                grants.set(perm, f);
                f.onchange = () => {
                    if (f.checked)
                        grants.get(g.permission).checked = true;
                    else if (base)
                        for (const p of names)
                            grants.get(p).checked = false;
                };
            }
        }
        if (!groups.length)
            rightsPane.append(element("p", "Встановіть модуль, щоб призначити дозволи.", "empty"));
        const footer = element("div", "", "form-footer");
        const status = element("p", "", "notice");
        status.setAttribute("role", "status");
        const save = element("button", user ? "Зберегти зміни" : "Створити", "button primary");
        save.type = "submit";
        footer.append(status, save);
        form.append(footer);
        show(activeTab);
        form.onsubmit = async (e) => {
            e.preventDefault();
            save.disabled = true;
            const permissions = [
                ...(user?.permissions ?? []).filter((p) => !grants.has(p)),
                ...[...grants].filter(([, f]) => f.checked).map(([p]) => p),
            ];
            const data = {
                username: login.value,
                displayName: name.value,
                workplace: place.value,
                contact: contact.value,
                notes: notes.value,
                isAdmin: admin.checked,
                active: active.checked,
                permissions,
                revision: user?.revision,
                password: pwd.value || undefined,
            };
            try {
                await request("/api/admin/users" +
                    (user ? "/" + encodeURIComponent(user.username) : ""), json(user ? "PUT" : "POST", data));
                pwd.value = "";
                const fresh = await (await request("/api/admin/users")).json();
                users.splice(0, users.length, ...fresh);
                if (!save.isConnected) {
                    drawList();
                    return;
                }
                select(users.find((p) => p.username === login.value.toLowerCase()));
                form.querySelector("[role=status]").textContent = "Збережено.";
            }
            catch (err) {
                status.textContent = message(err);
            }
            finally {
                save.disabled = false;
            }
        };
    }
    search.oninput = drawList;
    select(users.find((u) => u.active && !u.isAdmin) ?? users[0]);
}
export async function profilePanel(body, request) {
    const p = await (await request("/api/profile")).json();
    const box = element("section", "", "surface profile");
    const dl = element("dl", "", "profile-values");
    for (const [key, value] of [
        ["Обліковий запис", p.username],
        ["Роль", p.isAdmin ? "Адміністратор платформи" : "Користувач"],
        ["Робоче місце", p.workplace],
        ["Контакти", p.contact],
        ["Примітки", p.notes],
        ["Сервер", location.host],
    ])
        dl.append(element("dt", key), element("dd", value || "Не вказано"));
    box.append(identity(p), dl);
    body.replaceChildren(box);
}
export async function settingsPanel(body, request, renamed) {
    const [settings, access] = await Promise.all([
        request("/api/settings").then((r) => r.json()),
        request("/api/admin/access").then((r) => r.json()),
    ]);
    const panel = element("div", "", "settings-stack");
    const form = element("form", "", "surface settings-card");
    form.append(element("h2", "Назва робочого простору"));
    const value = input(form, "Назва платформи", settings.platformName);
    value.required = true;
    value.maxLength = 100;
    const status = element("p", "", "notice");
    status.setAttribute("role", "status");
    const save = element("button", "Зберегти назву", "button");
    form.append(save, status);
    form.onsubmit = async (e) => {
        e.preventDefault();
        save.disabled = true;
        try {
            await request("/api/admin/settings/platform-name", json("PUT", { value: value.value }));
            renamed(value.value.trim());
            status.textContent = "Збережено.";
        }
        catch (err) {
            status.textContent = message(err);
        }
        finally {
            save.disabled = false;
        }
    };
    const section = element("section", "", "surface settings-card");
    section.append(element("h2", "Доступ до платформи"));
    const enabled = toggle(section, "Обмежити користувацький доступ", access.restricted, "Під час технічних робіт звичайні користувачі та Collector призупиняють роботу. Адміністратори зберігають доступ.");
    const result = element("p", "", "notice");
    result.setAttribute("role", "status");
    section.append(result);
    enabled.onchange = () => {
        const desired = enabled.checked;
        enabled.checked = !desired;
        const modal = dialog(desired ? "Обмежити доступ?" : "Відновити доступ?");
        modal.append(element("p", desired
            ? "Сервер одразу призупинить запити звичайних користувачів і приймання нових звітів Collector."
            : "Користувачі та Collector зможуть знову підключитися."));
        const apply = action(desired ? "Обмежити доступ" : "Відновити доступ", "button primary", async () => {
            apply.disabled = true;
            try {
                const updated = await (await request("/api/admin/access", json("PUT", { restricted: desired }))).json();
                enabled.checked = updated.restricted;
                result.textContent = updated.restricted
                    ? "Доступ обмежено."
                    : "Доступ відновлено.";
                modal.close();
            }
            catch (err) {
                modal.querySelector(".notice").textContent = message(err);
            }
            finally {
                apply.disabled = false;
            }
        });
        const feedback = element("p", "", "notice");
        feedback.setAttribute("role", "alert");
        modal.append(feedback, apply);
        modal.showModal();
    };
    panel.append(form, section);
    body.replaceChildren(panel);
}
