import { ChangeSet, RecordEditor, difference, fieldContainer, grantDifference } from "./admin-editor.js";
import { action, dialog, element, icon, json, message, settingTitle, } from "./ui.js";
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
    const route = "/api/admin/groups";
    const [groups, modules] = await Promise.all([
        request(route).then(r => r.json()), request("/api/admin/modules").then(r => r.json()),
    ]);
    body.classList.add("admin-editor-page");
    const bar = element("div", "", "section-bar");
    const heading = element("h2", "Каталог груп"), count = element("span", "", "count");
    heading.append(count);
    const layout = element("div", "", "people-layout"), directory = element("section", "", "directory");
    const searchBox = element("label", "", "searchbox");
    searchBox.innerHTML = icon("search", 16);
    const search = element("input");
    search.type = "search";
    search.placeholder = "Знайти групу";
    search.setAttribute("aria-label", "Пошук груп");
    searchBox.append(search);
    const links = element("div", "", "user-links");
    directory.append(searchBox, links);
    const form = element("form", "", "user-form group-form surface");
    bar.append(heading, action("Створити групу", "button primary", () => void switchTo(undefined), "add"));
    body.replaceChildren(bar, layout);
    layout.append(directory, form);
    let selected;
    let tab = 0;
    let sequence = 0;
    let editor;
    async function switchTo(id) {
        if (id === selected || !await editor.confirmLeave())
            return;
        tab = 0;
        select(groups.find(g => g.id === id));
    }
    function drawList() {
        links.replaceChildren();
        count.textContent = String(groups.length);
        const q = search.value.trim().toLocaleLowerCase();
        const matching = groups.filter(g => g.name.toLocaleLowerCase().includes(q)).sort((a, b) => a.name.localeCompare(b.name, "uk"));
        for (const g of matching) {
            const row = action("", "user-row access-group-row", () => void switchTo(g.id));
            row.style.setProperty("--group-color", g.color);
            if (g.id === selected)
                row.setAttribute("aria-current", "true");
            const copy = element("span", "", "row-copy");
            copy.append(groupTag(g), element("small", "Учасники · " + g.memberCount + "   Дозволи · " + g.permissions.length));
            row.append(copy);
            links.append(row);
        }
        if (!matching.length)
            links.append(element("p", groups.length ? "Груп не знайдено." : "Груп поки немає.", "empty"));
    }
    function select(g, saved = false) {
        selected = g?.id;
        drawList();
        const identity = element("div", "", "identity");
        const tile = element("span", "", "avatar large");
        tile.innerHTML = icon("people", 23);
        if (g)
            tile.style.setProperty("--group-color", g.color);
        const title = element("div", "", "row-copy");
        title.append(element("h2", g?.name || "Нова група"), element("small", g ? "Учасники · " + g.memberCount : "Група доступу"));
        identity.append(tile, title);
        if (g) {
            const remove = action("Видалити", "button danger delete-group", () => void confirmDelete(g.id));
            identity.append(remove);
        }
        form.replaceChildren(identity);
        const settings = element("section", "", "form-pane"), rights = element("section", "", "form-pane");
        const changes = new ChangeSet();
        const name = element("input");
        name.required = true;
        name.maxLength = 80;
        name.value = g?.name || "";
        name.oninvalid = () => show(0);
        const nameLabel = element("label", "Назва групи");
        nameLabel.append(name);
        const color = element("input");
        color.type = "color";
        color.value = g?.color ?? "#80526d";
        const initialColor = color.value;
        const colorLabel = element("label", "Колір тегу");
        colorLabel.append(color);
        const fields = element("div", "", "group-fields");
        fields.append(nameLabel, colorLabel);
        const nameRow = fieldContainer(name), colorRow = fieldContainer(color);
        changes.watch(0, "Назва групи", nameRow, name, () => difference(g?.name ?? "", name.value.trim()));
        changes.watch(0, "Колір тегу", colorRow, color, () => difference(initialColor, color.value));
        const palette = element("div", "", "swatches");
        const preview = groupTag({ id: g?.id ?? "", name: "", color: color.value });
        function recolor() {
            preview.textContent = name.value.trim() || "Нова група";
            preview.style.setProperty("--group-color", color.value);
            for (const swatch of palette.querySelectorAll("button"))
                swatch.setAttribute("aria-pressed", String(swatch.value === color.value));
        }
        for (const [label, hex] of [["Бордо", "#983754"], ["Синій", "#336fa0"], ["Зелений", "#357658"], ["Бурштин", "#a06416"], ["Фіолетовий", "#7653a8"], ["Бірюзовий", "#26777c"]]) {
            const swatch = action("", "swatch", () => { color.value = hex; recolor(); editor.update(); });
            swatch.value = hex;
            swatch.style.setProperty("--swatch", hex);
            swatch.title = label;
            swatch.setAttribute("aria-label", label);
            palette.append(swatch);
        }
        color.oninput = name.oninput = recolor;
        recolor();
        settings.append(fields, palette, preview);
        const chosen = new Set(g?.permissions ?? []);
        for (const mod of modules) {
            const set = element("fieldset", "", "grant-group");
            const caption = element("legend", mod.name);
            caption.insertAdjacentHTML("afterbegin", icon(mod.icon ?? "module", 17));
            set.append(caption);
            for (const { id, title, description } of permissionRows(mod)) {
                const row = element("div", "", "toggle-row");
                const check = element("input");
                check.type = "checkbox";
                check.className = "switch";
                check.checked = chosen.has(id);
                check.dataset.permission = id;
                if (id === mod.permission)
                    row.classList.add("grant-base");
                check.onchange = () => { if (check.checked)
                    chosen.add(id);
                else
                    chosen.delete(id); };
                const copy = element("div", "", "row-copy");
                copy.append(settingTitle(check, title, description, id));
                const confirmed = element("small", g?.permissions.includes(id) ? "Надано групі" : "Не надано групі");
                confirmed.id = check.id + "-confirmed";
                check.setAttribute("aria-describedby", confirmed.id);
                copy.append(confirmed);
                row.append(copy, check);
                changes.watch(1, mod.name + " · " + title, row, check, () => grantDifference(g?.permissions.includes(id) ?? false, check.checked));
                set.append(row);
            }
            rights.append(set);
        }
        if (!modules.length)
            rights.append(element("p", "Встановлених модулів немає.", "empty"));
        editor = new RecordEditor(form, {
            title: g?.name || "Нова група",
            changes, sectionNames: ["Налаштування групи", "Дозволи"],
            persist: async () => {
                ++sequence;
                const record = await (await request(g ? route + "/" + g.id : route, json(g ? "PUT" : "POST", {
                    name: name.value.trim(), color: color.value, permissions: [...chosen], revision: g?.revision,
                }))).json();
                const index = groups.findIndex(x => x.id === record.id);
                if (index >= 0)
                    groups[index] = record;
                else
                    groups.push(record);
                select(record, true);
            },
            restore: async () => {
                await readCatalog();
                select(groups.find(x => x.id === selected) ?? (selected ? groups[0] : undefined));
            },
        }, g ? "Зберегти групу" : "Створити");
        function show(index) { tab = index; editor.show(index); }
        editor.tab("Налаштування", settings, () => show(0));
        editor.tab("Дозволи", rights, () => show(1));
        show(tab);
        editor.update(saved);
    }
    async function confirmDelete(id) {
        if (!await editor.confirmLeave())
            return;
        const g = groups.find(x => x.id === id);
        if (!g)
            return;
        const modal = dialog("Видалити групу «" + g.name + "»?");
        const warning = element("p", "Учасники одразу втратять дозволи, які надавала лише ця група. Їхні облікові записи та індивідуальні дозволи збережуться.");
        const status = element("p", "", "notice");
        status.setAttribute("role", "alert");
        const cancel = action("Скасувати", "button", () => modal.close());
        const accept = action("Видалити групу", "button destructive", async () => {
            accept.disabled = true;
            try {
                ++sequence;
                await request(route + "/" + g.id, { method: "DELETE", headers: { "X-Confirm-Group": g.id, "X-Group-Revision": String(g.revision) } });
                const index = groups.findIndex(x => x.id === id);
                if (index >= 0)
                    groups.splice(index, 1);
                modal.close();
                select(groups[0]);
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
    async function readCatalog() {
        const generation = ++sequence;
        const [fresh, catalog] = await Promise.all([
            request(route).then(r => r.json()), request("/api/admin/modules").then(r => r.json()),
        ]);
        if (!body.isConnected || generation !== sequence)
            return false;
        groups.splice(0, groups.length, ...fresh);
        modules.splice(0, modules.length, ...catalog);
        drawList();
        return true;
    }
    search.oninput = drawList;
    select(groups[0]);
    return {
        hasChanges: () => editor.hasChanges(),
        confirmLeave: () => editor.confirmLeave(),
        refresh: async () => {
            if (!editor.busy && await readCatalog() && !editor.hasChanges())
                select(groups.find(x => x.id === selected) ?? (selected ? groups[0] : undefined));
        },
    };
}
