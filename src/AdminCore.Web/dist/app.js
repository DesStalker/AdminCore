import { accountsPanel, profilePanel } from "./people.js";
const apiVersion = 2;
function toggleTheme() {
    const next = document.documentElement.dataset.theme === "dark" ? "light" : "dark";
    document.documentElement.dataset.theme = next;
    localStorage.setItem("admincore.theme", next);
}
document.documentElement.dataset.theme = localStorage.getItem("admincore.theme") ??
    (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");
const brand = '<div class="brand"><span class="brand-mark" aria-hidden="true"><i></i><i></i><i></i><i></i></span>AdminCore</div>';
function message(error) {
    return error instanceof Error ? error.message : "Не вдалося виконати дію.";
}
function button(label, css, press) {
    const result = document.createElement("button");
    result.type = "button";
    result.textContent = label;
    result.className = css;
    result.addEventListener("click", press);
    return result;
}
class AdminCoreShell extends HTMLElement {
    session;
    modules = [];
    webComponents = new Map();
    view = "";
    generation = 0;
    polling = false;
    profile;
    timer = 0;
    connectedCallback() {
        this.showLogin();
        this.timer = window.setInterval(() => void this.heartbeat(), 15000);
    }
    disconnectedCallback() { clearInterval(this.timer); }
    async heartbeat() {
        const session = this.session;
        if (!session || this.polling)
            return;
        this.polling = true;
        try {
            const beat = await (await this.request("/api/heartbeat")).json();
            if (session !== this.session)
                return;
            if (beat.apiVersion !== apiVersion) {
                this.showLogin("Потрібно оновити сторінку.");
                return;
            }
            const changed = JSON.stringify(this.modules) !== JSON.stringify(beat.modules) ||
                JSON.stringify(this.profile) !== JSON.stringify(beat.profile);
            this.profile = beat.profile;
            session.isAdmin = beat.profile.isAdmin;
            session.permissions = beat.profile.permissions;
            if (changed)
                await this.loadModules(this.view);
        }
        catch (e) {
            if (session === this.session)
                this.feedback(e);
        }
        finally {
            this.polling = false;
        }
    }
    async request(path, options = {}) {
        const headers = new Headers(options.headers);
        const session = this.session;
        headers.set("X-AdminCore-Api", String(apiVersion));
        if (session)
            headers.set("Authorization", "Bearer " + session.token);
        let res;
        try {
            res = await fetch(path, { ...options, headers, cache: "no-store", redirect: "error" });
        }
        catch {
            throw new Error("Не вдалося з’єднатися із сервером. Перевірте підключення.");
        }
        if (res.ok)
            return res;
        if (res.status === 401 && session && session === this.session) {
            this.showLogin("Сеанс завершився. Увійдіть знову.");
        }
        const detail = await res.json().catch(() => ({}));
        const fallback = res.status === 401 ? "Перевірте ім’я користувача та пароль." : "Помилка сервера (HTTP " + res.status + ").";
        throw new Error([detail.detail, detail.message, detail.error, detail.title].find(x => typeof x === "string") ?? fallback);
    }
    json(method, data) {
        return { method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(data) };
    }
    showLogin(reason = "") {
        this.generation++;
        this.session = undefined;
        this.profile = undefined;
        this.modules = [];
        this.view = "";
        this.innerHTML = '<main class="login"><section class="login-inner">' + brand +
            '<form><h1>Вхід до системи</h1><label>Ім’я користувача<input name="username" autocomplete="username" required autofocus></label><label>Пароль<input name="password" type="password" autocomplete="current-password" required></label><p class="feedback" role="alert"></p><button class="button primary" type="submit">Увійти</button></form></section></main>';
        const theme = button("Змінити тему", "theme-login", toggleTheme);
        this.querySelector(".login-inner").append(theme);
        const form = this.querySelector("form");
        const feedback = form.querySelector(".feedback");
        feedback.textContent = reason;
        form.addEventListener("submit", async (event) => {
            event.preventDefault();
            const submit = form.querySelector("button");
            if (submit.disabled)
                return;
            submit.disabled = true;
            feedback.textContent = "";
            try {
                const version = await (await this.request("/api/version")).json();
                if (version.apiVersion !== apiVersion)
                    throw new Error("Ця версія вебклієнта несумісна з API сервера.");
                const fields = new FormData(form);
                const credentials = this.json("POST", {
                    username: fields.get("username"), password: fields.get("password")
                });
                form.querySelector('input[name="password"]').value = "";
                fields.delete("password");
                const login = await (await this.request("/api/auth/login", credentials)).json();
                if (login.apiVersion !== apiVersion)
                    throw new Error("Сервер використовує несумісну версію API.");
                this.session = login;
                this.profile = await (await this.request("/api/profile")).json();
                await this.loadModules();
            }
            catch (e) {
                this.session = undefined;
                feedback.textContent = message(e);
            }
            finally {
                submit.disabled = false;
            }
        });
    }
    async loadModules(prefer = "") {
        const session = this.session;
        const req = await this.request("/api/modules");
        const modules = await req.json();
        if (!session || session !== this.session)
            return;
        this.modules = modules.filter(m => m.available && m.enabled && m.apiVersion <= apiVersion);
        this.drawShell();
        if (prefer === "@admin" && session.isAdmin)
            await this.openAdmin();
        else if (prefer === "@users" && session.isAdmin)
            await this.openPeople();
        else if (prefer === "@profile")
            await this.openProfile();
        else {
            const item = this.modules.find(m => m.id === prefer) ?? this.modules[0];
            if (item)
                await this.openModule(item);
            else
                this.startView("", "Робочий простір").innerHTML = '<section class="panel"><h2>Поки немає доступних модулів</h2><p class="muted">Після встановлення модуля та надання дозволу він з’явиться у меню.</p></section>';
        }
    }
    drawShell() {
        this.innerHTML = '<div class="layout"><aside class="rail">' + brand +
            '<div><div class="nav-caption">Модулі</div><nav aria-label="Модулі"></nav></div><div class="admin-nav"></div></aside><div class="workspace"><header class="topbar"><span class="topbar-title">Робочий простір</span><span class="account"></span><button class="signout">Вийти</button></header><main class="content"><div class="page-head"><h1></h1><button class="button refresh">Оновити</button></div><p class="feedback" role="alert"></p><div class="body"></div></main></div></div>';
        this.querySelector(".account").textContent = this.profile?.displayName || this.session.username;
        const theme = button("Змінити тему", "button theme", toggleTheme);
        this.querySelector(".topbar").prepend(theme);
        const signout = this.querySelector(".signout");
        signout.addEventListener("click", async () => {
            signout.disabled = true;
            try {
                await this.request("/api/auth/logout", { method: "POST" });
                this.showLogin();
            }
            catch {
                this.showLogin("Локальний сеанс завершено. Сервер не підтвердив вихід.");
            }
        });
        this.querySelector(".refresh").addEventListener("click", async () => {
            try {
                await this.loadModules(this.view);
            }
            catch (e) {
                this.feedback(e);
            }
        });
        const nav = this.querySelector("nav");
        for (const module of this.modules)
            this.addNav(nav, module.id, module.name, () => void this.openModule(module));
        if (!this.modules.length)
            nav.innerHTML = '<span class="nav-empty">Немає модулів</span>';
        if (this.session.isAdmin) {
            const target = this.querySelector(".admin-nav");
            target.innerHTML = '<div class="nav-caption">Адміністрування</div><nav aria-label="Адміністрування"></nav>';
            this.addNav(target.querySelector("nav"), "@admin", "Керування модулями", () => void this.openAdmin());
            this.addNav(target.querySelector("nav"), "@users", "Користувачі та дозволи", () => void this.openPeople());
        }
        const personal = document.createElement("nav");
        personal.className = "personal";
        personal.setAttribute("aria-label", "Обліковий запис");
        this.addNav(personal, "@profile", "Профіль і налаштування", () => void this.openProfile());
        this.querySelector(".rail").append(personal);
    }
    addNav(parent, id, label, press) {
        const link = button(label, "nav-button", press);
        const mark = document.createElement("span");
        mark.className = "nav-symbol";
        mark.setAttribute("aria-hidden", "true");
        link.prepend(mark);
        link.dataset.view = id;
        parent.append(link);
    }
    startView(id, name) {
        this.generation++;
        this.view = id;
        this.querySelector("h1").textContent = name;
        this.querySelector(".feedback").textContent = "";
        this.querySelectorAll(".nav-button").forEach(link => {
            if (link.dataset.view === id)
                link.setAttribute("aria-current", "page");
            else
                link.removeAttribute("aria-current");
        });
        const body = this.querySelector(".body");
        body.replaceChildren();
        return body;
    }
    feedback(error) {
        const node = this.querySelector(".content .feedback");
        if (node)
            node.textContent = message(error);
    }
    async registerComponent(module, base) {
        const tag = module.webTag;
        const source = module.id + "/" + module.version;
        const cached = this.webComponents.get(tag);
        if (cached) {
            if (cached.source !== source)
                throw new Error("Версія модуля змінилася. Перезавантажте сторінку.");
            return cached.ready;
        }
        if (customElements.get(tag))
            throw new Error("Ім’я вебкомпонента вже зайняте.");
        const ready = (async () => {
            const response = await this.request(base + "/assets/web", { headers: { "X-AdminCore-Module-Version": module.version } });
            const blob = URL.createObjectURL(new Blob([await response.text()], { type: "text/javascript" }));
            try {
                await import(blob);
            }
            finally {
                URL.revokeObjectURL(blob);
            }
            if (!customElements.get(tag))
                throw new Error("Пакет не зареєстрував свій вебкомпонент.");
        })();
        this.webComponents.set(tag, { source, ready });
        try {
            await ready;
        }
        catch (e) {
            this.webComponents.delete(tag);
            throw e;
        }
    }
    async openModule(module, context = null) {
        const body = this.startView(module.id, module.name);
        const generation = this.generation;
        const session = this.session;
        const base = "/api/modules/" + encodeURIComponent(module.id);
        body.textContent = "Завантаження інтерфейсу…";
        try {
            await this.registerComponent(module, base);
            if (generation !== this.generation)
                return;
            const panel = document.createElement(module.webTag);
            panel.client = { context, can: p => !!session && (session.isAdmin || session.permissions.includes(p)),
                hasCapability: (id, cap) => {
                    const m = this.modules.find(x => x.id === id);
                    return !!session && !!m && m.capabilities.includes(cap) && (session.isAdmin || session.permissions.includes(m.capabilityPermissions?.[cap] ?? m.permission));
                },
                navigate: async (id, data) => {
                    if (!this.session || this.session !== session || generation !== this.generation)
                        throw new Error("Форму закрито.");
                    const target = this.modules.find(m => m.id === id);
                    if (!target)
                        throw new Error("Цільовий модуль недоступний.");
                    await this.openModule(target, data);
                }, invoke: async (action, input = {}) => {
                    if (!session || session !== this.session)
                        throw new Error("Сеанс завершився.");
                    const response = await this.request(base + "/actions/" + encodeURIComponent(action), {
                        method: "POST", headers: { "Content-Type": "application/json", "X-AdminCore-Module-Version": module.version }, body: JSON.stringify(input)
                    });
                    return await response.json();
                } };
            body.replaceChildren(panel);
        }
        catch (e) {
            if (generation === this.generation) {
                body.replaceChildren();
                this.feedback(e);
            }
        }
    }
    async openPeople() {
        const body = this.startView("@users", "Користувачі та дозволи");
        try {
            await accountsPanel(body, (p, o) => this.request(p, o));
        }
        catch (e) {
            if (body.isConnected)
                this.feedback(e);
        }
    }
    async openProfile() {
        const body = this.startView("@profile", "Профіль і налаштування");
        try {
            await profilePanel(body, (p, o) => this.request(p, o), toggleTheme);
        }
        catch (e) {
            if (body.isConnected)
                this.feedback(e);
        }
    }
    async openAdmin() {
        const body = this.startView("@admin", "Керування модулями");
        const generation = this.generation;
        body.innerHTML = '<section class="panel"><h2>Імпорт модуля</h2><p class="muted">Виберіть пакет AdminCore у форматі .acmod.</p><form class="import-form"><input type="file" aria-label="Пакет модуля" accept=".acmod" required><button class="button primary" type="submit">Імпортувати</button></form></section><section class="panel"><h2>Встановлені модулі</h2><div class="module-list" aria-live="polite">Завантаження…</div></section>';
        const form = body.querySelector("form");
        form.addEventListener("submit", async (event) => {
            event.preventDefault();
            const file = form.querySelector("input").files?.[0];
            if (!file)
                return;
            await this.adminAction(form.querySelector("button"), () => this.request("/api/admin/modules/import", { method: "POST", headers: { "Content-Type": "application/octet-stream" }, body: file }));
        });
        try {
            const modules = await (await this.request("/api/admin/modules")).json();
            if (generation !== this.generation)
                return;
            const list = body.querySelector(".module-list");
            list.replaceChildren();
            if (!modules.length)
                list.textContent = "Ще немає встановлених модулів.";
            for (const item of modules) {
                const row = document.createElement("div");
                row.className = "module-row";
                row.innerHTML = '<div class="module-detail"><strong></strong><small></small></div><span class="state"></span>';
                row.querySelector("strong").textContent = item.name;
                row.querySelector("small").textContent = item.id + " · v" + item.version;
                const state = row.querySelector(".state");
                state.textContent = !item.enabled ? "Вимкнено" : item.available ? "Активний" : "Недоступний";
                if (!item.available)
                    state.classList.add("warning");
                const toggle = button(item.enabled ? "Вимкнути" : "Увімкнути", "button", () => {
                    void this.adminAction(toggle, () => this.request("/api/admin/modules/" + encodeURIComponent(item.id) + "/enabled", this.json("PUT", { enabled: !item.enabled })));
                });
                row.append(toggle);
                const upload = document.createElement("input");
                upload.type = "file";
                upload.accept = ".acmod";
                upload.hidden = true;
                const update = button("Оновити пакет", "button", () => upload.click());
                upload.onchange = async () => {
                    const file = upload.files?.[0];
                    if (!file)
                        return;
                    await this.adminAction(update, () => this.request("/api/admin/modules/" + encodeURIComponent(item.id) + "/package", { method: "PUT", headers: { "Content-Type": "application/octet-stream", "X-AdminCore-Module-Version": item.version }, body: file }));
                };
                const remove = button("Видалити", "button danger", () => {
                    const typed = prompt("Модуль і його дані буде видалено. Для підтвердження введіть " + item.id);
                    if (typed !== item.id)
                        return;
                    void this.adminAction(remove, () => this.request("/api/admin/modules/" + encodeURIComponent(item.id), { method: "DELETE", headers: { "X-AdminCore-Module-Version": item.version, "X-Confirm-Module": typed } }));
                });
                row.append(upload, update, remove);
                list.append(row);
            }
        }
        catch (e) {
            if (generation === this.generation)
                this.feedback(e);
        }
    }
    async adminAction(trigger, act) {
        if (trigger.disabled)
            return;
        trigger.disabled = true;
        try {
            await act();
            if (this.session)
                await this.loadModules(this.view);
        }
        catch (e) {
            this.feedback(e);
        }
        finally {
            trigger.disabled = false;
        }
    }
}
customElements.define("ac-shell", AdminCoreShell);
