import { element, icon } from "./ui.js";
export function desktopDownload(compact = false) {
    const host = element("div", "", compact ? "login-download" : "desktop-download surface");
    const status = element("small", "Перевіряємо доступність інсталятора…");
    status.setAttribute("role", "status");
    const content = element("div", "", "download-copy");
    if (compact)
        host.append(status);
    else {
        const glyph = element("span", "", "tile-icon");
        glyph.innerHTML = icon("desktop", 21);
        content.append(element("h2", "AdminCore Desktop"), element("p", "Нативний клієнт для роботи з модулями цього сервера."), status);
        host.append(glyph, content);
    }
    async function load() {
        try {
            const response = await fetch("/api/distribution/desktop", { cache: "no-store", redirect: "error" });
            if (!response.ok)
                throw new Error();
            const info = await response.json();
            if (!info.available || !info.sha256)
                throw new Error();
            const link = element("a", "", compact ? "download-link" : "button primary");
            link.href = "/downloads/desktop";
            link.download = "";
            link.innerHTML = icon("download", compact ? 15 : 17);
            link.append(compact ? "Завантажити Desktop для Windows" : "Завантажити Desktop");
            if (compact)
                host.replaceChildren(link);
            else {
                status.textContent = info.platform + " · v" + info.version;
                const details = element("details", "", "download-hash");
                details.append(element("summary", "SHA-256"), element("code", info.sha256));
                content.append(details);
                host.append(link);
            }
        }
        catch {
            status.textContent = "Інсталятор Desktop тимчасово недоступний.";
        }
    }
    void load();
    return host;
}
