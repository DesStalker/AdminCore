import { action, dialog, element, icon, initials, json, message, settingTitle, } from "./ui.js";
import { ChangeSet, RecordEditor, difference, fieldContainer, grantDifference } from "./admin-editor.js";
import { groupTag, permissionRows } from "./groups.js";
function input(parent, title, value = "", type = "text") {
    const label = element("label", title);
    const field = element("input");
    field.type = type;
    field.value = value;
    label.append(field);
    parent.append(label);
    return field;
}
function toggle(parent, title, checked, description = "", permissionId) {
    const row = element("div", "", "toggle-row"), copy = element("span", "", "row-copy");
    const field = element("input");
    field.type = "checkbox";
    field.className = "switch";
    field.checked = checked;
    copy.append(settingTitle(field, title, permissionId ? description : undefined, permissionId));
    if (description && !permissionId)
        copy.append(element("small", description));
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
        copy.append(element("small", "@" + p.username + " · " + (p.isAdmin ? "Адміністратор" : "Користувач")));
    head.append(copy);
    if (p)
        head.append(element("span", p.active ? "Активний" : "Неактивний", "badge " + (p.active ? "good" : "bad")));
    return head;
}
export async function accountsPanel(body, request) {
    body.classList.add("admin-editor-page");
    const [users, modules, groups, policy] = await Promise.all([
        request("/api/admin/users").then((r) => r.json()),
        request("/api/admin/modules").then((r) => r.json()),
        request("/api/admin/groups").then((r) => r.json()),
        request("/api/admin/access").then((r) => r.json()),
    ]);
    const layout = element("div", "", "people-layout"), directory = element("section", "", "directory"), form = element("form", "", "user-form surface");
    const toolbar = element("div", "", "section-bar");
    const heading = element("h2", "Облікові записи");
    const count = element("span", String(users.length), "count");
    heading.append(count);
    const create = action("Створити користувача", "button primary", () => void switchTo(undefined), "add");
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
    let editor;
    let updateAccessPreview;
    let sequence = 0;
    async function switchTo(username) {
        if (username === selected || !await editor.confirmLeave())
            return;
        activeTab = "Профіль";
        select(users.find(u => u.username === username));
    }
    let activeTab = "Профіль";
    function drawList() {
        links.replaceChildren();
        const q = search.value.trim().toLocaleLowerCase();
        for (const u of users.filter((p) => (p.username + " " + p.displayName + " " + p.workplace)
            .toLocaleLowerCase()
            .includes(q))) {
            const btn = action("", "user-row", () => void switchTo(u.username));
            btn.classList.toggle("inactive", !u.active);
            if (u.username === selected)
                btn.setAttribute("aria-current", "true");
            const copy = element("span", "", "row-copy");
            copy.append(element("strong", u.displayName || u.username), element("small", u.username + " · " + (u.isAdmin ? "Адміністратор" : "Користувач")));
            if (!u.active)
                copy.append(element("span", "Неактивний", "inactive-label"));
            btn.append(element("span", initials(u.displayName || u.username), "avatar"), copy);
            links.append(btn);
        }
        if (!links.childElementCount)
            links.append(element("p", "Користувачів не знайдено.", "empty"));
        count.textContent = String(users.length);
    }
    function select(user, saved = false) {
        selected = user?.username;
        drawList();
        form.replaceChildren(identity(user));
        if (!user)
            activeTab = "Профіль";
        const fieldsPane = element("section", "", "form-pane"), rightsPane = element("section", "", "form-pane"), visibilityPane = element("section", "", "form-pane");
        const tabNames = ["Профіль", "Дозволи", "Видимість"];
        const changes = new ChangeSet();
        const accessGroups = groups.slice();
        const show = (name) => {
            activeTab = name;
            editor.show(tabNames.indexOf(name));
        };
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
        for (const field of [login, name, place, contact, notes, pwd]) {
            const title = field.closest("label").textContent;
            const before = field.value.trim();
            const row = fieldContainer(field);
            changes.watch(0, title, row, field, () => field === pwd
                ? (pwd.value ? { before: user ? "Чинний пароль" : "Не задано", after: "Новий пароль задано" } : undefined)
                : difference(before, field.value.trim()));
        }
        for (const field of fields.querySelectorAll("input"))
            field.addEventListener("invalid", () => show("Профіль"));
        const accountStatus = element("div", "", "settings-block");
        fieldsPane.append(accountStatus);
        const active = toggle(accountStatus, "Активний обліковий запис", user?.active ?? true);
        active.disabled = !user;
        const admin = toggle(accountStatus, "Адміністратор платформи", user?.isAdmin ?? false, "Повний доступ до налаштувань, користувачів і модулів.");
        for (const [field, title, off, on] of [
            [active, "Стан облікового запису", "Неактивний", "Активний"],
            [admin, "Роль облікового запису", "Користувач", "Адміністратор"],
        ]) {
            const before = field.checked;
            const row = field.closest(".toggle-row");
            changes.watch(0, title, row, field, () => difference(before ? on : off, field.checked ? on : off));
        }
        const assignments = element("fieldset", "", "grant-group");
        assignments.append(element("legend", "Групи доступу"));
        const tags = element("div", "", "group-tags");
        const assigned = new Set(user?.groupIds ?? []);
        const initialGroups = new Set(assigned);
        const picker = element("div", "", "membership-picker");
        const add = action("Додати групу", "button", () => {
            const modal = dialog("Призначити групу");
            const search = element("input");
            search.type = "search";
            search.placeholder = "Знайти групу";
            search.setAttribute("aria-label", search.placeholder);
            const options = element("div", "", "group-options");
            const draw = () => {
                options.replaceChildren();
                for (const g of accessGroups.filter((x) => !assigned.has(x.id) && x.name.toLocaleLowerCase().includes(search.value.trim().toLocaleLowerCase()))) {
                    const option = action("", "group-option", () => {
                        assigned.add(g.id);
                        drawMembership();
                        editor.update();
                        modal.close();
                    });
                    option.setAttribute("aria-label", g.name);
                    option.append(groupTag(g));
                    options.append(option);
                }
                if (!options.childElementCount)
                    options.append(element("p", "Груп не знайдено.", "empty"));
            };
            search.oninput = draw;
            modal.append(search, options);
            draw();
            modal.showModal();
            search.focus();
        }, "add");
        picker.append(tags, add);
        assignments.append(picker);
        const groupNames = (ids) => accessGroups.filter(g => ids.has(g.id)).map(g => g.name).join(", ") || "Без груп";
        changes.watch(0, "Членство у групах", assignments, assignments, () => {
            if (initialGroups.size === assigned.size && [...initialGroups].every(id => assigned.has(id)))
                return;
            return { before: groupNames(initialGroups), after: groupNames(assigned) };
        });
        fieldsPane.append(assignments);
        function drawMembership() {
            tags.replaceChildren();
            for (const g of accessGroups.filter((g) => assigned.has(g.id))) {
                const tag = groupTag(g);
                const drop = action("×", "remove-tag", () => {
                    assigned.delete(g.id);
                    drawMembership();
                    editor.update();
                });
                drop.setAttribute("aria-label", "Вилучити з групи " + g.name);
                tag.append(drop);
                tags.append(tag);
            }
            if (!tags.childElementCount)
                tags.append(element("small", "Без груп", "muted"));
            add.hidden = !accessGroups.some((g) => !assigned.has(g.id));
            showSources();
        }
        const grants = new Map();
        rightsPane.append(element("h3", "Індивідуальні дозволи", "pane-heading"));
        const visibility = { ...user?.featureVisibility };
        const previews = [];
        const savedDirect = new Set(user?.permissions);
        const savedEffective = new Set(user?.effectivePermissions);
        function hasPermission(id, draft) {
            return draft ? grants.get(id)?.checked || accessGroups.some(g => assigned.has(g.id) && g.permissions.includes(id))
                : savedEffective.has(id);
        }
        function allowed(mod, id, draft) {
            return mod.enabled && mod.available && (draft ? active.checked : !!user?.active) && (Boolean(draft ? admin.checked : user?.isAdmin)
                || (!policy.restricted && Boolean(hasPermission(mod.permission, draft) && hasPermission(id, draft))));
        }
        function accessLabel(mod, id, draft) {
            const names = accessGroups.filter(g => (draft ? assigned : initialGroups).has(g.id) && g.permissions.includes(id)).map(g => g.name);
            if (draft ? grants.get(id)?.checked : savedDirect.has(id))
                names.unshift("Індивідуально");
            if (draft ? admin.checked : user?.isAdmin)
                names.unshift("Адміністратор");
            else if (policy.restricted)
                names.unshift("Користувацький доступ тимчасово обмежено");
            if (user && !(draft ? active.checked : user.active))
                names.unshift("Обліковий запис неактивний");
            if (!mod.enabled)
                names.unshift("Модуль вимкнено");
            else if (!mod.available)
                names.unshift("Модуль недоступний");
            return (allowed(mod, id, draft) ? "Доступ є" : "Доступу немає") + (names.length ? " · " + names.join(", ") : "");
        }
        function showSources() {
            for (const preview of previews)
                preview();
        }
        updateAccessPreview = () => { showSources(); editor.update(); };
        admin.addEventListener("change", showSources);
        active.addEventListener("change", showSources);
        for (const g of modules.sort((a, b) => a.name.localeCompare(b.name, "uk"))) {
            const group = element("fieldset", "", "grant-group"), legend = element("legend", g.name);
            legend.insertAdjacentHTML("afterbegin", icon(g.icon ?? "module", 17));
            group.append(legend);
            rightsPane.append(group);
            const operations = permissionRows(g);
            for (const { id: perm, title, description } of operations) {
                const base = perm === g.permission;
                const f = toggle(group, title, user?.permissions.includes(perm) ?? false, description, perm);
                f.dataset.permission = perm;
                const row = f.closest(".toggle-row");
                if (base)
                    row.classList.add("grant-base");
                grants.set(perm, f);
                const copy = row.querySelector(".row-copy");
                const source = element("small", "", "grant-origin");
                const accessChange = (force = false) => {
                    const confirmed = accessLabel(g, perm, false), proposed = accessLabel(g, perm, true);
                    if (force || confirmed !== proposed)
                        return "Підтверджено · " + confirmed + ". Після збереження · " + proposed;
                };
                copy.append(source);
                source.id = f.id + "-confirmed";
                f.setAttribute("aria-describedby", source.id);
                changes.watch(1, g.name + " · " + title, row, f, () => {
                    const direct = grantDifference(savedDirect.has(perm), f.checked);
                    if (direct)
                        return { before: "Прямий дозвіл: " + direct.before, after: direct.after,
                            context: accessChange(true) };
                }, accessChange);
                previews.push(() => {
                    source.textContent = accessLabel(g, perm, false);
                    source.classList.toggle("effective", allowed(g, perm, false));
                });
                f.onchange = () => {
                    const inheritedBase = admin.checked || accessGroups.some((x) => assigned.has(x.id) && x.permissions.includes(g.permission));
                    if (f.checked && !inheritedBase)
                        grants.get(g.permission).checked = true;
                    else if (!f.checked && base && !inheritedBase)
                        for (const { id } of operations)
                            grants.get(id).checked = false;
                    showSources();
                };
            }
        }
        visibilityPane.append(element("p", "Право виконувати дію задається у вкладці «Дозволи».", "muted"));
        for (const mod of modules.filter((m) => m.features?.length)) {
            const section = element("fieldset", "", "grant-group feature-group");
            section.append(element("legend", mod.name));
            for (const f of mod.features) {
                const row = element("div", "", "feature-row");
                const copy = element("span", "", "row-copy");
                const preview = element("small");
                const mode = element("select");
                copy.append(settingTitle(mode, f.displayName, f.description || "Визначає, чи бачить користувач цю функцію в модулі «" + mod.name + "».", f.id), preview);
                mode.dataset.feature = f.id;
                mode.add(new Option("За замовчуванням", "default"));
                mode.add(new Option("Показувати", "show"));
                mode.add(new Option("Приховати", "hide"));
                mode.value = visibility[f.id] == null ? "default" : visibility[f.id] ? "show" : "hide";
                const initialMode = mode.selectedOptions[0].text;
                mode.onchange = () => {
                    if (mode.value === "default")
                        delete visibility[f.id];
                    else
                        visibility[f.id] = mode.value === "show";
                    showSources();
                };
                const state = (draft) => !mod.enabled ? "Модуль вимкнено" : !mod.available ? "Модуль недоступний" :
                    policy.restricted && !(draft ? admin.checked : user?.isAdmin) ? "Користувацький доступ тимчасово обмежено" :
                        !allowed(mod, f.permission, draft) ? "Потрібен функціональний дозвіл" :
                            ((draft ? visibility[f.id] : user?.featureVisibility?.[f.id]) ?? f.defaultVisible) ? "Дозволено · показувати" : "Дозволено · приховувати";
                row.append(copy, mode);
                preview.id = mode.id + "-confirmed";
                mode.setAttribute("aria-describedby", preview.id);
                const visibilityChange = () => {
                    const confirmed = state(false), proposed = state(true);
                    if (confirmed !== proposed)
                        return "Підтверджено · " + confirmed + ". Після збереження · " + proposed;
                };
                changes.watch(2, mod.name + " · " + f.displayName, row, mode, () => {
                    const change = difference(initialMode, mode.selectedOptions[0].text);
                    if (change)
                        return { ...change, context: visibilityChange() };
                }, visibilityChange);
                previews.push(() => { preview.textContent = state(false); });
                section.append(row);
            }
            visibilityPane.append(section);
        }
        if (!previews.length)
            visibilityPane.append(element("p", "Встановлені модулі ще не оголосили керованих функцій.", "empty"));
        drawMembership();
        if (!modules.length)
            rightsPane.append(element("p", "Встановіть модуль, щоб призначити дозволи.", "empty"));
        const permissionValues = () => [
            ...(user?.permissions ?? []).filter(id => !grants.has(id)),
            ...Array.from(grants).filter(([, control]) => control.checked).map(([id]) => id),
        ];
        let createdLogin;
        const persist = async () => {
            ++sequence;
            let record;
            if (!createdLogin) {
                const data = {
                    username: login.value.trim(), displayName: name.value, workplace: place.value,
                    contact: contact.value, notes: notes.value, isAdmin: admin.checked, active: active.checked,
                    permissions: permissionValues(), groupIds: [...assigned], featureVisibility: visibility,
                    revision: user?.revision, password: pwd.value || undefined,
                };
                const response = await request("/api/admin/users" + (user ? "/" + encodeURIComponent(user.username) : ""), json(user ? "PUT" : "POST", data));
                if (user || response.headers.get("Content-Type")?.includes("application/json")) {
                    record = await response.json();
                    const index = users.findIndex(u => u.username === record.username);
                    if (index >= 0)
                        users[index] = record;
                    else
                        users.push(record);
                    select(record, true);
                    return;
                }
                // Legacy servers return an empty 201. A read retry must never issue a second POST.
                createdLogin = data.username.toLowerCase();
                pwd.value = "";
                pwd.required = false;
                for (const pane of [fieldsPane, rightsPane, visibilityPane])
                    pane.inert = true;
            }
            try {
                await readCatalog();
                const created = users.find(u => u.username === createdLogin);
                if (!created)
                    throw new Error("Відсутній запис.");
                select(created, true);
            }
            catch {
                throw new Error("Обліковий запис створено. Повторіть запит, щоб отримати його підтверджений стан.");
            }
        };
        editor = new RecordEditor(form, {
            title: user?.displayName || user?.username || "Новий обліковий запис", changes, sectionNames: tabNames, persist,
            awaitingRead: () => createdLogin !== undefined,
            restore: async () => {
                await readCatalog();
                select(users.find(u => u.username === (createdLogin ?? selected)));
            },
        }, user ? "Зберегти зміни" : "Створити");
        [fieldsPane, rightsPane, visibilityPane].forEach((pane, i) => editor.tab(tabNames[i], pane, () => show(tabNames[i])));
        show(activeTab);
        editor.update(saved);
    }
    async function readCatalog() {
        const generation = ++sequence;
        const [fresh, roles, catalog, access] = await Promise.all([
            request("/api/admin/users").then(r => r.json()), request("/api/admin/groups").then(r => r.json()),
            request("/api/admin/modules").then(r => r.json()), request("/api/admin/access").then(r => r.json()),
        ]);
        if (!body.isConnected || generation !== sequence)
            return false;
        users.splice(0, users.length, ...fresh);
        groups.splice(0, groups.length, ...roles);
        modules.splice(0, modules.length, ...catalog);
        if (policy.restricted !== access.restricted) {
            policy.restricted = access.restricted;
            updateAccessPreview();
        }
        drawList();
        return true;
    }
    search.oninput = drawList;
    select(users.find(u => u.active && !u.isAdmin) ?? users[0]);
    return {
        hasChanges: () => editor.hasChanges(),
        confirmLeave: () => editor.confirmLeave(),
        refresh: async () => {
            if (!editor.busy && await readCatalog() && !editor.hasChanges())
                select(users.find(u => u.username === selected));
        },
    };
}
export async function profilePanel(body, request, appearance) {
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
    const tags = element("div", "", "group-tags");
    for (const g of p.groups ?? [])
        tags.append(groupTag(g));
    if (!tags.childElementCount)
        tags.append(element("small", "Без груп", "muted"));
    dl.append(element("dt", "Групи доступу"), tags);
    box.append(identity(p), dl);
    const layout = element("div", "", "profile-stack");
    layout.append(box, appearance);
    body.replaceChildren(layout);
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
    let savedName = settings.platformName;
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
            savedName = value.value.trim();
            value.value = savedName;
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
    return async () => {
        const [latest, policy] = await Promise.all([
            request("/api/settings").then((r) => r.json()),
            request("/api/admin/access").then((r) => r.json()),
        ]);
        if (!body.isConnected)
            return;
        if (value.value === savedName)
            value.value = latest.platformName;
        savedName = latest.platformName;
        enabled.checked = policy.restricted;
    };
}
