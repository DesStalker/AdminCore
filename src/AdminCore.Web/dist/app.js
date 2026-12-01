import { ShellExtensions } from "./shell-extensions.js";
import { desktopDownload } from "./distribution.js";
import { accountsPanel, profilePanel, settingsPanel, } from "./people.js";
import { appearanceChoices, setTheme } from "./appearance.js";
import { catalogPanel } from "./catalog.js";
import { groupsPanel } from "./groups.js";
import { action, brand, dialog, element, icon, initials, json, message, } from "./ui.js";
const apiVersion = 2;
document.documentElement.dataset.theme =
    localStorage.getItem("admincore.theme") ??
        (matchMedia("(prefers-color-scheme:dark)").matches ? "dark" : "light");
class AdminCoreShell extends HTMLElement {
    session;
    moduleLifetime;
    extensions = new ShellExtensions((module, context, signal, badge) => this.createPanel(module, context, signal, badge), async (id, title, profile) => {
        const generation = this.generation;
        if (!await this.confirmLeave() || generation !== this.generation || !this.extensions.has(id))
            return;
        if (profile) {
            if (this.view !== "@profile")
                await this.open("@profile");
            this.extensions.focusPreference(id);
        }
        else {
            const body = this.startView("@extension/" + id, title);
            this.extensions.mountPage(id, body);
        }
    });
    syncExtensions() {
        const session = this.session;
        this.extensions.sync(this.modules, permission => !!session && (session.isAdmin || session.permissions.includes(permission)));
    }
    modules = [];
    webComponents = new Map();
    adminEditor;
    moduleDirty = false;
    askingLeave = false;
    beforeUnload = (e) => {
        if (this.moduleDirty || this.adminEditor?.hasChanges()) {
            e.preventDefault();
            e.returnValue = "";
        }
    };
    async confirmLeave() {
        if (this.askingLeave)
            return false;
        this.askingLeave = true;
        try {
            if (this.adminEditor)
                return await this.adminEditor.confirmLeave();
            if (!this.moduleDirty)
                return true;
            const modal = dialog("Залишити чернетку?");
            const stay = action("Продовжити редагування", "button primary", () => modal.close());
            const leave = action("Вийти без збереження", "button", () => modal.close("discard"));
            const actions = element("div", "", "form-actions");
            actions.append(leave, stay);
            modal.append(element("p", "Після виходу з модуля незбережені дані буде втрачено."), actions);
            const result = new Promise(resolve => modal.addEventListener("close", () => resolve(modal.returnValue === "discard"), { once: true }));
            modal.showModal();
            stay.focus();
            return await result;
        }
        finally {
            this.askingLeave = false;
        }
    }
    async navigate(id) {
        if (id === this.view) {
            this.drawerIfOpen();
            return;
        }
        const previous = this.generation;
        if (await this.confirmLeave() && previous === this.generation)
            await this.open(id);
    }
    drawerIfOpen() {
        if (this.querySelector(".layout.expanded"))
            this.drawer(false);
    }
    view = "";
    generation = 0;
    polling = false;
    refreshAdmin;
    profile;
    workspaceName = "Робочий простір";
    serverVersion = "";
    timer = 0;
    lastViewKey() {
        return "admincore.view." + this.session?.username;
    }
    connectedCallback() {
        window.addEventListener("beforeunload", this.beforeUnload);
        this.showLogin();
        this.timer = window.setInterval(() => void this.heartbeat(), 15000);
    }
    disconnectedCallback() {
        window.removeEventListener("beforeunload", this.beforeUnload);
        clearInterval(this.timer);
        this.moduleLifetime?.abort();
        this.extensions.reset();
        this.session = undefined;
    }
    themeButton() {
        const setIcon = (node) => (node.innerHTML = icon(document.documentElement.dataset.theme === "dark" ? "sun" : "moon"));
        const theme = action("", "icon-button theme", () => {
            const value = document.documentElement.dataset.theme === "dark" ? "light" : "dark";
            setTheme(value);
            this.querySelectorAll("button.theme").forEach(setIcon);
        });
        theme.title = "Змінити тему";
        theme.setAttribute("aria-label", theme.title);
        setIcon(theme);
        return theme;
    }
    async request(path, options = {}) {
        const headers = new Headers(options.headers);
        const session = this.session;
        headers.set("X-AdminCore-Api", String(apiVersion));
        if (session)
            headers.set("Authorization", "Bearer " + session.token);
        let response;
        try {
            response = await fetch(path, {
                ...options,
                headers,
                cache: "no-store",
                redirect: "error",
            });
        }
        catch (error) {
            if (options.signal?.aborted)
                throw error;
            this.connection(false);
            throw new Error("Сервер недоступний. Перевірте підключення.");
        }
        this.connection(true);
        if (response.ok)
            return response;
        const detail = await response.json().catch(() => ({}));
        const msg = detail.code === "access_restricted"
            ? detail.error
            : response.status === 401
                ? session
                    ? "Сеанс завершився. Увійдіть знову."
                    : "Перевірте логін і пароль."
                : response.status === 429
                    ? "Забагато спроб входу. Зачекайте хвилину."
                    : (detail.error ??
                        detail.detail ??
                        detail.title ??
                        "Помилка сервера (HTTP " + response.status + ").");
        if (session &&
            session === this.session &&
            (response.status === 401 || detail.code === "access_restricted"))
            this.showLogin(msg);
        throw new Error(msg);
    }
    connection(ok) {
        const indicator = this.querySelector(".connection");
        if (ok && indicator?.dataset.online === "false") {
            const notice = this.querySelector(".content>.feedback");
            if (notice?.textContent === "Сервер недоступний. Перевірте підключення.")
                notice.replaceChildren();
        }
        if (indicator) {
            indicator.dataset.online = String(ok);
            indicator.textContent = ok ? "Підключено" : "Немає зв’язку";
        }
    }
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
                this.showLogin("Потрібно оновити вебклієнт. Перезавантажте сторінку.");
                return;
            }
            const catalogChanged = JSON.stringify(this.modules) !==
                JSON.stringify(this.sorted(beat.modules));
            const profileChanged = JSON.stringify(this.profile) !== JSON.stringify(beat.profile);
            if (!catalogChanged && !profileChanged)
                return;
            const old = this.modules.find((m) => m.id === this.view);
            const rightsChanged = session.isAdmin !== beat.profile.isAdmin ||
                JSON.stringify(session.permissions) !==
                    JSON.stringify(beat.profile.permissions);
            const visibilityChanged = JSON.stringify(this.profile?.featureVisibility) !== JSON.stringify(beat.profile.featureVisibility);
            this.profile = beat.profile;
            session.permissions = beat.profile.permissions;
            session.isAdmin = beat.profile.isAdmin;
            this.modules = this.sorted(beat.modules);
            this.navigation();
            this.syncExtensions();
            this.extensions.accessChanged();
            const next = this.modules.find((m) => m.id === this.view);
            if ((this.view.startsWith("@extension/") && !this.extensions.hasPage(this.view.slice(11))) ||
                (old && !next) ||
                (["@admin", "@users", "@groups", "@settings"].includes(this.view) &&
                    !session.isAdmin)) {
                await this.openDefault();
                this.feedback(new Error("Доступ до попереднього розділу змінився."));
            }
            else if (old && next && old.version !== next.version) {
                this.feedback(new Error("Доступна нова версія модуля. Скопіюйте потрібний текст і перезавантажте сторінку."), true);
            }
            else if (this.view === "@profile" && profileChanged) {
                await this.open("@profile");
            }
            else if (next && (rightsChanged || catalogChanged || visibilityChanged)) {
                const component = this.querySelector(".body")?.firstElementChild;
                component?.dispatchEvent(new Event("admincore-access"));
            }
            else if (this.view === "@home")
                this.showHome();
        }
        catch (e) {
            if (session === this.session)
                this.feedback(e);
        }
        finally {
            this.polling = false;
        }
    }
    sorted(modules) {
        return modules
            .filter((m) => m.enabled && m.available && m.apiVersion <= apiVersion)
            .sort((a, b) => a.name.localeCompare(b.name, "uk"));
    }
    showLogin(reason = "") {
        this.generation++;
        this.extensions.reset();
        this.moduleLifetime?.abort();
        this.adminEditor = undefined;
        this.moduleDirty = false;
        this.session = undefined;
        this.profile = undefined;
        this.modules = [];
        this.view = "";
        document
            .querySelectorAll("dialog[open]")
            .forEach((d) => d.close());
        this.innerHTML =
            '<main class="login"><header></header><div class="login-box"><aside class="login-poster">' +
                brand +
                '<div class="layers-art" aria-hidden="true"><i></i><i></i><i></i></div><div class="login-host">' +
                icon("server", 17) +
                '<div><small>Сервер</small><span></span></div></div></aside><section class="login-fields"><h1>Вхід до системи</h1><form><label>Ім’я користувача<input name="username" autocomplete="username" required autofocus></label><label>Пароль<input name="password" type="password" autocomplete="current-password" required></label><p class="feedback" role="alert"></p><button class="button primary" type="submit">Увійти' +
                icon("arrow", 17) +
                "</button></form></section></div></main>";
        this.querySelector(".login>header").append(this.themeButton());
        this.querySelector(".login-host span").textContent = location.host;
        const form = this.querySelector("form"), feedback = form.querySelector(".feedback"), submit = form.querySelector("button");
        feedback.textContent = reason;
        form.onsubmit = async (e) => {
            e.preventDefault();
            if (submit.disabled)
                return;
            submit.disabled = true;
            feedback.textContent = "";
            try {
                const v = await (await this.request("/api/version")).json();
                if (v.apiVersion !== apiVersion)
                    throw new Error("Несумісна версія API. Оновіть вебклієнт.");
                const fields = new FormData(form);
                const auth = json("POST", {
                    username: fields.get("username"),
                    password: fields.get("password"),
                });
                form.querySelector("[name=password]").value = "";
                const login = await (await this.request("/api/auth/login", auth)).json();
                if (login.apiVersion !== apiVersion)
                    throw new Error("Несумісна версія API сервера.");
                this.session = login;
                const [beat, settings] = await Promise.all([
                    this.request("/api/heartbeat").then((r) => r.json()),
                    this.request("/api/settings").then((r) => r.json()),
                ]);
                this.workspaceName =
                    settings.platformName === "AdminCore"
                        ? "Робочий простір"
                        : settings.platformName;
                this.profile = beat.profile;
                this.serverVersion = beat.serverVersion;
                login.permissions = beat.profile.permissions;
                login.isAdmin = beat.profile.isAdmin;
                this.modules = this.sorted(beat.modules);
                this.drawShell();
                await this.openDefault(localStorage.getItem(this.lastViewKey()) ?? "");
            }
            catch (err) {
                if (this.session)
                    this.showLogin(message(err));
                else
                    feedback.textContent = message(err);
            }
            finally {
                submit.disabled = false;
            }
        };
    }
    async openDefault(prefer = "") {
        const menu = this.modules.filter(m => m.showInMenu !== false);
        if (menu.some((m) => m.id === prefer) ||
            prefer === "@profile" ||
            (this.session?.isAdmin &&
                ["@admin", "@users", "@groups", "@settings"].includes(prefer)))
            await this.open(prefer);
        else
            this.showHome();
    }
    showHome() {
        const body = this.startView("@home", "Мій простір");
        const overview = element("div", "", "workspace-home");
        const server = element("p", "", "home-server");
        server.innerHTML = icon("server", 16);
        server.append(location.host + " · AdminCore " + this.serverVersion + " · API " + apiVersion);
        const section = element("section", "", "home-modules surface");
        section.append(element("h2", "Доступні модулі"));
        const modules = this.modules.filter(m => m.showInMenu !== false);
        if (!modules.length)
            section.append(element("p", "Для цього облікового запису ще немає доступних модулів."));
        for (const module of modules) {
            const link = action(module.name, "home-module", () => void this.navigate(module.id), module.icon ?? "module");
            link.append(element("small", "v" + module.version));
            section.append(link);
        }
        this.moduleLifetime = new AbortController();
        overview.append(server, section, desktopDownload(this.request.bind(this), this.moduleLifetime.signal));
        body.append(overview);
    }
    drawer(open) {
        const rail = this.querySelector(".rail"), menu = this.querySelector(".menu-toggle");
        this.querySelector(".layout").classList.toggle("expanded", open);
        menu.setAttribute("aria-expanded", String(open));
        if (open)
            rail.querySelector(".nav-button")?.focus();
        else
            menu.focus();
    }
    drawShell() {
        this.innerHTML =
            '<div class="layout"><aside class="rail" id="rail">' +
                brand +
                '<div class="nav-region"></div><div class="rail-footer"></div></aside><button class="scrim" aria-label="Закрити меню"></button><div class="workspace"><header class="topbar"><button class="icon-button menu-toggle" aria-label="Меню" aria-controls="rail" aria-expanded="false">' +
                icon("menu") +
                '</button><div class="crumb"><span></span><b aria-hidden="true">/</b><strong></strong></div><span class="connection" data-online="true">Підключено</span></header><main class="content"><div class="page-head"><h1></h1></div><p class="feedback" role="alert"></p><div class="body"></div></main></div></div>';
        const refresh = action("", "icon-button", async () => {
            if (refresh.disabled)
                return;
            const before = this.generation;
            refresh.disabled = true;
            try {
                await this.heartbeat();
                if (before !== this.generation || !this.session)
                    return;
                const panel = this.querySelector(".body")
                    ?.firstElementChild;
                if (this.refreshAdmin)
                    await this.refreshAdmin();
                else if (this.view.startsWith("@extension/")) {
                    await this.querySelector(".body [data-extension-instance]")?.refresh?.();
                }
                else if (this.view.startsWith("@"))
                    await this.open(this.view);
                else if (panel?.refresh)
                    await panel.refresh();
            }
            catch (error) {
                if (before === this.generation)
                    this.feedback(error);
            }
            finally {
                refresh.disabled = false;
            }
        }, "refresh");
        refresh.title = "Оновити поточний екран";
        refresh.setAttribute("aria-label", refresh.title);
        const toolbar = element("div", "", "extension-toolbar");
        this.querySelector(".topbar").append(toolbar, refresh);
        this.extensions.attachToolbar(toolbar);
        this.syncExtensions();
        this.querySelector(".menu-toggle").onclick = () => this.drawer(true);
        this.querySelector(".scrim").onclick = () => this.drawer(false);
        this.onkeydown = (e) => {
            if (e.key === "Escape" && this.querySelector(".expanded"))
                this.drawer(false);
        };
        this.navigation();
    }
    navigation() {
        const groups = this.querySelector(".nav-region");
        const foot = this.querySelector(".rail-footer");
        groups.replaceChildren();
        foot.replaceChildren();
        const group = (title) => {
            const label = element("div", title, "nav-caption");
            const nav = element("nav");
            nav.setAttribute("aria-label", title);
            groups.append(label, nav);
            return nav;
        };
        const add = (parent, id, label, symbol) => {
            const short = {
                "@users": "Користувачі",
                "@admin": "Модулі",
                "@settings": "Налаштування",
            };
            const link = action(short[id] ?? label, "nav-button", () => void this.navigate(id), symbol);
            link.dataset.view = id;
            link.setAttribute("aria-label", label);
            link.title = label;
            if (id === this.view)
                link.setAttribute("aria-current", "page");
            parent.append(link);
        };
        const work = group(this.workspaceName);
        add(work, "@home", "Мій простір", "home");
        for (const m of this.modules.filter(m => m.showInMenu !== false))
            add(work, m.id, m.name, m.icon ?? "module");
        if (this.session.isAdmin) {
            const admin = group("Адміністрування");
            add(admin, "@users", "Користувачі та дозволи", "people");
            add(admin, "@groups", "Групи доступу", "shield");
            add(admin, "@admin", "Керування модулями", "layers");
            add(admin, "@settings", "Налаштування системи", "settings");
        }
        const user = this.profile;
        const profile = action("", "account-button", () => void this.navigate("@profile"));
        profile.dataset.view = "@profile";
        profile.setAttribute("aria-label", "Профіль і налаштування");
        const copy = element("span", "", "account-copy");
        copy.append(element("strong", user.displayName || user.username, "account"), element("small", user.isAdmin ? "Адміністратор" : "Користувач"));
        profile.append(element("span", initials(user.displayName || user.username), "avatar"), copy);
        const exit = action("", "icon-button signout", async () => {
            if (!await this.confirmLeave() || !this.session)
                return;
            try {
                await this.request("/api/auth/logout", { method: "POST" });
                this.showLogin();
            }
            catch {
                this.showLogin("Локальний сеанс завершено.");
            }
        }, "logout");
        exit.title = "Вийти";
        exit.setAttribute("aria-label", "Вийти");
        foot.append(profile, exit);
        this.updateSelected();
    }
    updateSelected() {
        this.querySelectorAll("[data-view]").forEach((node) => {
            if (node.dataset.view === this.view)
                node.setAttribute("aria-current", "page");
            else
                node.removeAttribute("aria-current");
        });
    }
    startView(id, title) {
        this.extensions.leavePage();
        this.moduleLifetime?.abort();
        this.adminEditor = undefined;
        this.moduleDirty = false;
        this.refreshAdmin = undefined;
        this.generation++;
        this.view = id;
        if (id)
            localStorage.setItem(this.lastViewKey(), id);
        this.updateSelected();
        const layout = this.querySelector(".layout");
        layout.classList.remove("expanded");
        this.querySelector(".menu-toggle").setAttribute("aria-expanded", "false");
        this.querySelector("h1").textContent = title;
        this.querySelector(".crumb span").textContent =
            id === "@profile"
                ? "Обліковий запис"
                : id !== "@home" && id.startsWith("@") && !id.startsWith("@extension/")
                    ? "Адміністрування"
                    : this.workspaceName;
        this.querySelector(".crumb strong").textContent = title;
        this.querySelector(".page-head").classList.toggle("module-head", !id.startsWith("@"));
        this.querySelector(".content>.feedback").replaceChildren();
        const body = element("div", "", "body");
        this.querySelector(".body").replaceWith(body);
        return body;
    }
    feedback(error, reload = false) {
        const note = this.querySelector(".content>.feedback");
        if (!note)
            return;
        note.textContent = message(error);
        if (reload)
            note.append(action("Перезавантажити", "button", () => location.reload()));
    }
    async open(id) {
        if (id === "@home") {
            this.showHome();
            return;
        }
        const module = this.modules.find((m) => m.id === id);
        if (module) {
            await this.openModule(module);
            return;
        }
        const names = {
            "@profile": "Мій профіль",
            "@admin": "Керування модулями",
            "@users": "Користувачі та дозволи",
            "@groups": "Групи доступу",
            "@settings": "Налаштування системи",
        };
        if (!Object.hasOwn(names, id) ||
            (!this.session?.isAdmin && id !== "@profile"))
            return;
        const body = this.startView(id, names[id]);
        const request = this.request.bind(this);
        try {
            if (id === "@users" || id === "@groups") {
                const editor = await (id === "@users" ? accountsPanel : groupsPanel)(body, request);
                if (body.isConnected) {
                    this.adminEditor = editor;
                    this.refreshAdmin = () => editor.refresh();
                }
            }
            if (id === "@profile") {
                await profilePanel(body, request, appearanceChoices());
                if (body.isConnected)
                    this.extensions.mountPreferences(body.querySelector(".profile-stack"));
            }
            if (id === "@settings") {
                const refresh = await settingsPanel(body, request, (name) => {
                    this.workspaceName = name === "AdminCore" ? "Робочий простір" : name;
                    this.navigation();
                });
                if (body.isConnected)
                    this.refreshAdmin = refresh;
            }
            if (id === "@admin")
                await catalogPanel(body, request, async (reload = true) => {
                    this.modules = this.sorted(await (await request("/api/modules")).json());
                    this.navigation();
                    this.syncExtensions();
                    if (reload && body.isConnected)
                        await this.open("@admin");
                });
        }
        catch (error) {
            if (body.isConnected)
                this.feedback(error);
        }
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
            const response = await this.request(base + "/assets/web", {
                headers: { "X-AdminCore-Module-Version": module.version },
            });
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
    async createPanel(module, context, signal, setBadge) {
        const session = this.session;
        const base = "/api/modules/" + encodeURIComponent(module.id);
        const alive = () => !!session && this.session === session && !signal.aborted &&
            this.modules.some(m => m.id === module.id && m.version === module.version);
        const check = () => { if (!alive())
            throw new Error("Компонент закрито або доступ змінився."); };
        await this.registerComponent(module, base);
        check();
        const panel = document.createElement(module.webTag);
        const can = (p) => alive() && (session.isAdmin || session.permissions.includes(p));
        panel.client = {
            context, signal, can, setBadge,
            moduleName: id => alive() ? this.modules.find(m => m.id === id)?.name : undefined,
            openExtension: async (id) => { check(); await this.extensions.open(module.id, id); },
            isFeatureVisible: id => {
                const feature = this.modules.flatMap(m => m.features ?? []).find(f => f.id === id);
                return !!feature && can(feature.permission) && (this.profile?.featureVisibility?.[id] ?? feature.defaultVisible);
            },
            hasCapability: (id, cap) => {
                const m = this.modules.find(x => x.id === id);
                return !!m && m.capabilities.includes(cap) && can(m.capabilityPermissions?.[cap] ?? m.permission);
            },
            navigate: async (id, data) => {
                check();
                const target = this.modules.find(m => m.id === id);
                if (!target)
                    throw new Error("Цільовий модуль недоступний.");
                if (await this.confirmLeave()) {
                    check();
                    await this.openModule(target, data);
                }
            },
            invoke: async (operation, input = {}) => {
                check();
                const response = await this.request(base + "/actions/" + encodeURIComponent(operation), {
                    ...json("POST", input),
                    headers: { "Content-Type": "application/json", "X-AdminCore-Module-Version": module.version },
                    signal,
                });
                const data = response.status === 204 ? null : await response.json();
                check();
                return data;
            },
        };
        return panel;
    }
    async openModule(module, context = null) {
        const body = this.startView(module.id, module.name);
        const generation = this.generation;
        const lifetime = this.moduleLifetime = new AbortController();
        body.textContent = "Завантаження інтерфейсу…";
        try {
            const panel = await this.createPanel(module, context, lifetime.signal);
            if (generation !== this.generation)
                return;
            panel.addEventListener("admincore-draft", event => {
                if (generation === this.generation && panel.isConnected)
                    this.moduleDirty = event.detail?.dirty === true;
            });
            body.replaceChildren(panel);
        }
        catch (e) {
            if (generation === this.generation) {
                body.replaceChildren();
                this.feedback(e, message(e).includes("Перезавантажте сторінку"));
            }
        }
    }
}
customElements.define("ac-shell", AdminCoreShell);
