import { action, element, icon, message } from "./ui.js";
export function desktopDownload(request, signal) {
    const host = element("div", "", "desktop-download surface");
    const glyph = element("span", "", "tile-icon");
    glyph.innerHTML = icon("desktop", 21);
    const status = element("small", "Перевіряємо доступність інсталятора…");
    status.setAttribute("role", "status");
    const content = element("div", "", "download-copy");
    content.append(element("h2", "AdminCore Desktop"), element("p", "Нативний клієнт для роботи з модулями цього сервера."), status);
    host.append(glyph, content);
    async function load() {
        try {
            const info = await (await request("/api/distribution/desktop", { signal })).json();
            if (signal.aborted)
                return;
            if (!info.available || !info.sha256) {
                status.textContent = "Інсталятор Desktop тимчасово недоступний.";
                return;
            }
            const label = info.platform + " · v" + info.version;
            status.textContent = label;
            const details = element("details", "", "download-hash");
            details.append(element("summary", "SHA-256"), element("code", info.sha256));
            content.append(details);
            const button = action("Завантажити Desktop", "button primary", async () => {
                button.disabled = true;
                status.textContent = "Завантажуємо інсталятор…";
                try {
                    const bytes = await (await request("/downloads/desktop", { signal })).arrayBuffer();
                    const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
                    const sha256 = Array.from(digest, byte => byte.toString(16).padStart(2, "0")).join("");
                    if (bytes.byteLength !== info.size || sha256 !== info.sha256)
                        throw new Error("Контрольна сума або розмір інсталятора не збігається. Оновіть сторінку та спробуйте ще раз.");
                    if (signal.aborted)
                        return;
                    const url = URL.createObjectURL(new Blob([bytes], { type: "application/octet-stream" }));
                    const link = document.createElement("a");
                    link.href = url;
                    link.download = info.fileName;
                    link.click();
                    window.setTimeout(() => URL.revokeObjectURL(url), 0);
                    status.textContent = label;
                }
                catch (error) {
                    if (!signal.aborted)
                        status.textContent = message(error);
                }
                finally {
                    button.disabled = false;
                }
            }, "download");
            host.append(button);
        }
        catch (error) {
            if (!signal.aborted)
                status.textContent = message(error);
        }
    }
    void load();
    return host;
}
