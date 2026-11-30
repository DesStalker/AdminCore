import { action, element, icon, message } from "./ui.js";
/** The host owns placement and disposal. A package supplies a fresh instance of its declared component for each mount. */
export class ShellExtensions {
    create;
    navigate;
    entries = new Map();
    toolbar = new Map();
    preferences = new Map();
    toolbarHost;
    profileHost;
    page;
    popup;
    constructor(create, navigate) {
        this.create = create;
        this.navigate = navigate;
    }
    attachToolbar(host) { this.toolbarHost = host; }
    sync(modules, allows) {
        const next = new Map();
        for (const module of modules)
            for (const spec of module.shellExtensions ?? []) {
                if (allows(spec.permission))
                    next.set(spec.id, { module, spec });
            }
        for (const [id, previous] of this.entries) {
            const entry = next.get(id);
            if (entry && previous.module.version === entry.module.version && JSON.stringify(previous.spec) === JSON.stringify(entry.spec))
                continue;
            this.drop(this.toolbar.get(id));
            this.toolbar.delete(id);
            this.drop(this.preferences.get(id));
            this.preferences.delete(id);
            if (this.popup?.id === id)
                this.popup.close();
            if (this.page?.id === id) {
                this.drop(this.page);
                this.page = undefined;
            }
        }
        this.entries = next;
        for (const [id, entry] of next) {
            if (entry.spec.slot === "toolbar" && this.toolbarHost && !this.toolbar.has(id))
                this.addTrigger(entry);
            if (entry.spec.slot === "profile" && this.profileHost && !this.preferences.has(id))
                this.addPreference(entry);
        }
    }
    reset() {
        this.leavePage();
        for (const mount of this.toolbar.values())
            this.drop(mount);
        this.toolbar.clear();
        this.entries.clear();
        this.toolbarHost = undefined;
    }
    leavePage() {
        this.popup?.close();
        this.drop(this.page);
        this.page = undefined;
        for (const mount of this.preferences.values())
            this.drop(mount);
        this.preferences.clear();
        this.profileHost = undefined;
    }
    accessChanged() {
        const mounts = [...this.toolbar.values(), ...this.preferences.values(), this.page, this.popup];
        for (const mount of mounts) {
            mount?.owner.querySelector("[data-extension-instance]")?.dispatchEvent(new Event("admincore-access"));
        }
    }
    has(id) { return this.entries.has(id); }
    hasPage(id) { return this.page?.id === id; }
    async open(moduleId, id) {
        const entry = this.entries.get(id);
        if (!entry || entry.module.id !== moduleId)
            throw new Error("Немає доступу до цього розширення.");
        if (entry.spec.slot === "toolbar") {
            const button = this.toolbar.get(id)?.owner.querySelector("button");
            if (button)
                this.openPopover(entry, button);
        }
        else {
            await this.navigate(id, entry.spec.title, entry.spec.slot === "profile");
        }
    }
    mountPage(id, parent) {
        const entry = this.entries.get(id);
        if (!entry || entry.spec.slot !== "workspace")
            return;
        const owner = element("section", "", "extension-content");
        const lifetime = new AbortController();
        parent.append(owner);
        this.page = { id, owner, lifetime };
        void this.mount(entry, "content", owner, lifetime);
    }
    mountPreferences(host) {
        this.profileHost = host;
        for (const entry of this.entries.values()) {
            if (entry.spec.slot === "profile" && !this.preferences.has(entry.spec.id))
                this.addPreference(entry);
        }
    }
    focusPreference(id) {
        this.popup?.close();
        const target = this.preferences.get(id)?.owner;
        target?.scrollIntoView({ block: "start" });
        target?.focus({ preventScroll: true });
    }
    drop(mount) {
        if (!mount)
            return;
        mount.lifetime.abort();
        mount.owner.remove();
    }
    async mount(entry, surface, host, lifetime, badge) {
        host.dataset.extensionMount = entry.spec.id;
        try {
            const component = await this.create(entry.module, { extensionId: entry.spec.id, surface }, lifetime.signal, badge);
            if (lifetime.signal.aborted || !host.isConnected)
                return;
            component.dataset.extensionInstance = surface;
            host.append(component);
        }
        catch (error) {
            if (lifetime.signal.aborted || !host.isConnected)
                return;
            if (surface === "content") {
                const alert = element("p", message(error), "feedback");
                alert.setAttribute("role", "alert");
                host.append(alert);
            }
        }
    }
    addTrigger(entry) {
        const { id, title, icon: symbol } = entry.spec;
        const owner = element("div", "", "extension-trigger");
        const lifetime = new AbortController();
        const button = action("", "icon-button", () => this.openPopover(entry, button));
        button.innerHTML = icon(symbol);
        button.title = title;
        button.setAttribute("aria-label", title);
        button.setAttribute("aria-haspopup", "dialog");
        button.setAttribute("aria-expanded", "false");
        const badge = element("span", "", "extension-badge");
        badge.hidden = true;
        badge.setAttribute("aria-hidden", "true");
        button.append(badge);
        owner.append(button);
        this.toolbar.set(id, { owner, lifetime });
        this.toolbarHost.append(owner);
        const worker = element("span");
        worker.hidden = true;
        owner.append(worker);
        void this.mount(entry, "trigger", worker, lifetime, count => {
            if (lifetime.signal.aborted || !Number.isSafeInteger(count) || count < 0)
                return;
            badge.hidden = count === 0;
            badge.textContent = count > 99 ? "99+" : String(count);
            button.setAttribute("aria-label", count ? title + " · " + count : title);
        });
    }
    addPreference(entry) {
        const owner = element("section", "", "surface extension-preference");
        owner.tabIndex = -1;
        const title = element("h2", entry.spec.title);
        const lifetime = new AbortController();
        owner.append(title);
        this.profileHost.append(owner);
        this.preferences.set(entry.spec.id, { owner, lifetime });
        void this.mount(entry, "content", owner, lifetime);
    }
    openPopover(entry, anchor) {
        if (this.popup?.id === entry.spec.id) {
            this.popup.close();
            return;
        }
        this.popup?.close();
        const owner = element("section", "", "extension-popover");
        owner.popover = "manual";
        owner.setAttribute("role", "dialog");
        owner.setAttribute("aria-label", entry.spec.title);
        const head = element("header");
        const lifetime = new AbortController();
        const close = () => {
            if (lifetime.signal.aborted)
                return;
            const restore = owner.contains(document.activeElement) || document.activeElement === document.body;
            if (owner.matches(":popover-open"))
                owner.hidePopover();
            this.drop({ owner, lifetime });
            anchor.setAttribute("aria-expanded", "false");
            if (this.popup?.owner === owner)
                this.popup = undefined;
            if (restore && anchor.isConnected)
                anchor.focus({ preventScroll: true });
        };
        const hide = action("", "icon-button", close, "close");
        hide.setAttribute("aria-label", "Закрити панель");
        head.append(element("h2", entry.spec.title), hide);
        owner.append(head);
        this.popup = { id: entry.spec.id, owner, lifetime, close };
        this.toolbarHost.append(owner);
        const options = { signal: lifetime.signal };
        document.addEventListener("pointerdown", event => {
            if (!event.composedPath().includes(owner) && !event.composedPath().includes(anchor))
                close();
        }, options);
        document.addEventListener("keydown", event => {
            if (event.key === "Escape") {
                event.preventDefault();
                close();
            }
        }, options);
        const place = () => {
            const rect = anchor.getBoundingClientRect();
            owner.style.top = (rect.bottom + 8) + "px";
            owner.style.left = Math.max(8, Math.min(rect.right, innerWidth - 8) - owner.offsetWidth) + "px";
        };
        owner.showPopover();
        place();
        window.addEventListener("resize", place, options);
        anchor.setAttribute("aria-expanded", "true");
        hide.focus();
        void this.mount(entry, "content", owner, lifetime);
    }
}
