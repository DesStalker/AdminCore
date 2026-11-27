import { action, dialog, element, json, message, settingTitle, } from "./ui.js";
export function groupTag(g) {
    const tag = element("span", g.name, "group-tag");
    tag.style.setProperty("--group-color", g.color);
    return tag;
}
const permissionNames = {
    view: "Перегляд",
    use: "Використання",
    create: "Створення",
    manage: "Керування",
    ingest: "Приймання телеметрії",
};
export function permissionRows(m) {
    return [
        ...new Set([
            m.permission,
            ...Object.values(m.actionPermissions),
            ...Object.values(m.capabilityPermissions),
        ]),
    ].map(id => {
        const meta = m.permissionLabels?.[id];
        const base = id === m.permission;
        const title = meta?.displayName ?? (base ? "Доступ до модуля" : permissionNames[id.split(".").at(-1)] ?? id);
        const description = meta?.description || (base
            ? "Надає доступ до модуля «" + m.name + "» та дій, які використовують цей дозвіл."
            : "Дозволяє виконувати дію «" + title + "» за наявності доступу до модуля «" + m.name + "».");
        return { id, title, description };
    });
}
export async function groupsPanel(body, request) {
    const [groups, modules] = await Promise.all([
        request("/api/admin/groups").then((r) => r.json()),
        request("/api/admin/modules").then((r) => r.json()),
    ]);
    const list = element("div", "", "registry-list");
    const filter = element("input", "", "group-filter");
    filter.type = "search";
    filter.placeholder = "Знайти групу";
    filter.setAttribute("aria-label", "Пошук груп");
    filter.oninput = () => draw();
    const bar = element("div", "", "section-bar");
    const count = element("span", "", "count");
    const heading = element("h2", "Групи доступу");
    heading.append(count);
    const feedback = element("p", "", "notice");
    feedback.setAttribute("role", "status");
    const route = "/api/admin/groups";
    function announce(text) {
        feedback.textContent = text;
        feedback.className = "notice saved";
    }
    function edit(g) {
        const modal = dialog(g ? "Редагувати групу" : "Створити групу");
        const form = element("form", "", "dialog-form");
        const name = element("input");
        name.required = true;
        name.maxLength = 80;
        name.value = g?.name ?? "";
        const label = element("label", "Назва групи");
        label.append(name);
        const color = element("input");
        color.type = "color";
        color.value = g?.color ?? "#80526d";
        const tint = element("label", "Колір тегу");
        tint.append(color);
        const fields = element("div", "", "group-fields");
        fields.append(label, tint);
        const palette = element("div", "", "swatches");
        const preview = groupTag({ id: g?.id ?? "", name: name.value || "Нова група", color: color.value });
        function recolor() {
            preview.textContent = name.value || "Нова група";
            preview.style.setProperty("--group-color", color.value);
            for (const swatch of palette.querySelectorAll("button"))
                swatch.setAttribute("aria-pressed", String(swatch.value === color.value));
        }
        for (const [label, hex] of [["Бордо", "#983754"], ["Синій", "#336fa0"], ["Зелений", "#357658"], ["Бурштин", "#a06416"], ["Фіолетовий", "#7653a8"], ["Бірюзовий", "#26777c"]]) {
            const swatch = action("", "swatch", () => { color.value = hex; recolor(); });
            swatch.value = hex;
            swatch.style.setProperty("--swatch", hex);
            swatch.title = label;
            swatch.setAttribute("aria-label", label);
            palette.append(swatch);
        }
        color.oninput = recolor;
        name.oninput = recolor;
        recolor();
        form.append(preview, fields, palette);
        const chosen = new Set(g?.permissions ?? []);
        for (const mod of modules) {
            const set = element("fieldset", "", "grant-group");
            set.append(element("legend", mod.name));
            for (const { id, title, description } of permissionRows(mod)) {
                const row = element("div", "", "toggle-row");
                const copy = element("span", "", "row-copy");
                row.append(copy);
                const check = element("input");
                check.type = "checkbox";
                check.className = "switch";
                check.checked = chosen.has(id);
                copy.append(settingTitle(check, title, description, id));
                check.dataset.permission = id;
                check.onchange = () => check.checked ? chosen.add(id) : chosen.delete(id);
                row.append(check);
                set.append(row);
            }
            form.append(set);
        }
        const status = element("p", "", "notice");
        status.setAttribute("role", "alert");
        const save = element("button", "Зберегти групу", "button primary");
        save.type = "submit";
        const footer = element("div", "", "dialog-save");
        footer.append(status, save);
        form.append(footer);
        form.onsubmit = async (e) => {
            e.preventDefault();
            if (save.disabled)
                return;
            save.disabled = true;
            try {
                const saved = await (await request(g ? route + "/" + g.id : route, json(g ? "PUT" : "POST", {
                    name: name.value,
                    color: color.value,
                    permissions: [...chosen],
                    revision: g?.revision,
                }))).json();
                if (g)
                    groups.splice(groups.indexOf(g), 1, saved);
                else
                    groups.push(saved);
                modal.close();
                draw();
                announce("Групу збережено.");
            }
            catch (err) {
                status.textContent = message(err);
            }
            finally {
                save.disabled = false;
            }
        };
        modal.append(form);
        modal.showModal();
        name.focus();
    }
    function remove(g) {
        const modal = dialog("Видалити групу «" + g.name + "»?");
        const warning = element("p", "Учасники одразу втратять дозволи, які надавала лише ця група. Їхні облікові записи та індивідуальні дозволи збережуться.");
        const status = element("p", "", "notice");
        status.setAttribute("role", "alert");
        const cancel = action("Скасувати", "button", () => modal.close());
        const accept = action("Видалити групу", "button destructive", async () => {
            accept.disabled = true;
            try {
                await request(route + "/" + g.id, {
                    method: "DELETE",
                    headers: {
                        "X-Confirm-Group": g.id,
                        "X-Group-Revision": String(g.revision),
                    },
                });
                groups.splice(groups.indexOf(g), 1);
                modal.close();
                draw();
                announce("Групу видалено.");
            }
            catch (err) {
                status.textContent = message(err);
            }
            finally {
                accept.disabled = false;
            }
        });
        const actions = element("div", "", "row-tools");
        actions.append(cancel, accept);
        modal.append(warning, status, actions);
        modal.showModal();
        cancel.focus();
    }
    function draw() {
        list.replaceChildren();
        count.textContent = String(groups.length);
        const query = filter.value.trim().toLocaleLowerCase();
        const matching = groups.filter((g) => g.name.toLocaleLowerCase().includes(query)).sort((a, b) => a.name.localeCompare(b.name, "uk"));
        if (groups.length && !matching.length)
            list.append(element("p", "Груп не знайдено.", "empty"));
        for (const g of matching) {
            const row = element("article", "", "access-group-row");
            const summary = element("div", "", "row-copy");
            summary.append(groupTag(g), element("small", "Учасники: " + g.memberCount + "  ·  Дозволи: " + g.permissions.length));
            const controls = element("div", "", "row-tools");
            controls.append(action("Редагувати", "button", () => edit(g)), action("Видалити", "button danger", () => remove(g)));
            row.style.setProperty("--group-color", g.color);
            row.append(summary, controls);
            list.append(row);
        }
        if (!groups.length)
            list.append(element("p", "Груп поки немає. Створіть групу, щоб призначати однакові дозволи кільком користувачам.", "empty"));
    }
    bar.append(heading, action("Створити групу", "button primary", () => edit(), "add"));
    body.replaceChildren(bar, filter, list, feedback);
    draw();
}
