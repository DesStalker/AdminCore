function element(tag, text = "", cls = "") {
    const node = document.createElement(tag);
    node.textContent = text;
    node.className = cls;
    return node;
}
function input(parent, title, value = "", type = "text") {
    const label = element("label", title);
    const field = element("input");
    field.type = type;
    field.value = value;
    label.append(field);
    parent.append(label);
    return field;
}
function checkbox(parent, title, checked) {
    const label = element("label", "", "check");
    const field = element("input");
    field.type = "checkbox";
    field.checked = checked;
    label.append(field, element("span", title));
    parent.append(label);
    return field;
}
function json(method, value) {
    return { method, body: JSON.stringify(value), headers: { "Content-Type": "application/json" } };
}
export async function accountsPanel(body, request) {
    const [users, groups] = await Promise.all([
        request("/api/admin/users").then(r => r.json()), request("/api/admin/modules").then(r => r.json())
    ]);
    const layout = element("div", "", "people-layout");
    const list = element("section", "", "panel people-list");
    const form = element("form", "", "panel user-form");
    layout.append(list, form);
    body.replaceChildren(layout);
    const create = element("button", "Створити користувача", "button primary");
    create.type = "button";
    list.append(create);
    const links = element("div", "", "user-links");
    list.append(links);
    function select(user) {
        form.replaceChildren(element("h2", user ? (user.displayName || user.username) : "Новий обліковий запис"));
        const fields = element("div", "", "form-grid");
        form.append(fields);
        const login = input(fields, "Логін", user?.username);
        login.required = true;
        login.readOnly = !!user;
        login.autocomplete = "off";
        const displayName = input(fields, "Ім’я", user?.displayName);
        const workplace = input(fields, "Робоче місце / кабінет", user?.workplace);
        const contact = input(fields, "Контакти", user?.contact);
        const notes = input(fields, "Примітки", user?.notes);
        const password = input(fields, user ? "Новий пароль (за потреби)" : "Пароль", "", "password");
        password.autocomplete = "new-password";
        password.minLength = 12;
        password.required = !user;
        const access = element("fieldset");
        access.append(element("legend", "Обліковий запис"));
        form.append(access);
        const admin = checkbox(access, "Адміністратор платформи", user?.isAdmin ?? false);
        const active = checkbox(access, "Активний обліковий запис", user?.active ?? true);
        active.disabled = !user;
        form.append(element("h3", "Дозволи модулів"));
        const grants = new Map();
        for (const g of groups) {
            const box = element("fieldset");
            box.append(element("legend", g.name));
            form.append(box);
            const permissions = new Set([g.permission, ...Object.values(g.actionPermissions), ...Object.values(g.capabilityPermissions)]);
            const words = { view: "Перегляд", use: "Використання", create: "Створення", manage: "Керування", ingest: "Приймання даних" };
            for (const p of permissions) {
                const title = words[p.split(".").at(-1)] ?? p;
                const field = checkbox(box, title + " · " + p, user?.permissions.includes(p) ?? false);
                grants.set(p, field);
                field.onchange = () => {
                    const base = grants.get(g.permission);
                    if (p !== g.permission && field.checked)
                        base.checked = true;
                    if (p === g.permission && !field.checked)
                        for (const grant of permissions)
                            grants.get(grant).checked = false;
                };
            }
        }
        const status = element("p", "", "feedback");
        status.setAttribute("role", "status");
        const submit = element("button", user ? "Зберегти зміни" : "Створити", "button primary");
        form.append(submit, status);
        form.onsubmit = async (e) => {
            e.preventDefault();
            submit.disabled = true;
            const permissions = [...(user?.permissions ?? []).filter(p => !grants.has(p)), ...[...grants].filter(([, f]) => f.checked).map(([p]) => p)];
            const data = { username: login.value, displayName: displayName.value, workplace: workplace.value, contact: contact.value, notes: notes.value,
                isAdmin: admin.checked, active: active.checked, permissions, revision: user?.revision, password: password.value || undefined };
            try {
                await request("/api/admin/users" + (user ? "/" + encodeURIComponent(user.username) : ""), json(user ? "PUT" : "POST", data));
                password.value = "";
                const fresh = await (await request("/api/admin/users")).json();
                users.splice(0, users.length, ...fresh);
                drawList();
                select(users.find(u => u.username === login.value.toLowerCase()));
                const feedback = form.querySelector(".feedback");
                feedback.textContent = "Збережено.";
            }
            catch (err) {
                status.textContent = err instanceof Error ? err.message : String(err);
            }
            finally {
                submit.disabled = false;
            }
        };
    }
    function drawList() {
        links.replaceChildren();
        for (const u of users) {
            const link = element("button", "", "user-row");
            link.type = "button";
            link.append(element("strong", u.displayName || u.username), element("small", u.username + " · " + (!u.active ? "Деактивовано" : u.isAdmin ? "Адміністратор" : "Користувач")));
            link.onclick = () => select(u);
            links.append(link);
        }
    }
    drawList();
    select(users[0]);
    create.onclick = () => select();
}
export async function profilePanel(body, request, switchTheme) {
    const p = await (await request("/api/profile")).json();
    const info = element("section", "", "panel");
    info.append(element("h2", p.displayName || p.username));
    const table = element("dl", "", "profile-values");
    info.append(table);
    for (const [name, value] of [["Логін", p.username], ["Тип облікового запису", p.isAdmin ? "Адміністратор" : "Користувач"],
        ["Робоче місце", p.workplace], ["Контакти", p.contact], ["Примітки", p.notes]]) {
        table.append(element("dt", name), element("dd", value || "—"));
    }
    const theme = element("button", "Змінити тему", "button");
    theme.onclick = switchTheme;
    info.append(theme);
    body.replaceChildren(info);
    if (p.isAdmin) {
        const form = element("form", "", "panel user-form");
        body.append(form);
        form.append(element("h2", "Системні налаштування"));
        const value = input(form, "Назва платформи", (await (await request("/api/settings")).json()).platformName);
        value.maxLength = 100;
        value.required = true;
        const submit = element("button", "Зберегти назву", "button primary");
        const status = element("p", "", "feedback");
        form.append(submit, status);
        form.onsubmit = async (e) => {
            e.preventDefault();
            submit.disabled = true;
            try {
                await request("/api/admin/settings/platform-name", json("PUT", { value: value.value }));
                status.textContent = "Збережено.";
            }
            catch (err) {
                status.textContent = err instanceof Error ? err.message : String(err);
            }
            finally {
                submit.disabled = false;
            }
        };
    }
}
