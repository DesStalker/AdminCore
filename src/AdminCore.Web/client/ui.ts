const paths: Record<string, string> = {
  info: "M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0 M12 11v5 M12 8v.1",
  edit: "m15 5 4 4 M4 20l4-1 12-12a2.8 2.8 0 0 0-4-4L4.8 15.5z",
  module: "m12 3 8.5 4.5v9L12 21l-8.5-4.5v-9z M3.5 7.5 12 12l8.5-4.5 M12 12v9",
  notebook:
    "M6 3h12a1 1 0 0 1 1 1v16H7a3 3 0 0 1-3-3V5a2 2 0 0 1 2-2Zm-2 14c0-1.2 1.2-2 3-2h12 M8 3v12",
  tickets:
    "M3 6h18v4a2 2 0 0 0 0 4v4H3v-4a2 2 0 0 0 0-4z M15 7.5v2m0 3v1.5m0 2v1",
  printer: "M7 8V3h10v5 M7 17H4V9h16v8h-3 M7 14h10v7H7z M16 11h1",
  people:
    "M15.5 20v-2c0-2-2-4-5.5-4s-5.5 2-5.5 4v2 M13.5 7.5a3.5 3.5 0 1 1-7 0 3.5 3.5 0 1 1 7 0 M17 5c3 .7 3 5 0 6 M18 14.5c2 .7 3 2.2 3 4.5",
  settings: "M4 7h9m4 0h3 M4 17h3m4 0h9 M13 4v6h4V4z M7 14v6h4v-6z",
  server: "M3 4h18v6H3z M3 14h18v6H3z M6.5 7h1 M6.5 17h1",
  home: "m3 10 9-7 9 7v10h-6v-7H9v7H3z",
  desktop: "M3 4h18v13H3z M12 17v4m-5 0h10",
  download: "M12 3v12m-5-5 5 5 5-5 M4 16v5h16v-5",
  layers: "m12 3 9 5-9 5-9-5z M3 12l9 5 9-5 M3 16l9 5 9-5",
  sun: "M16 12a4 4 0 1 1-8 0 4 4 0 1 1 8 0 M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M19 5l-1.5 1.5m-11 11L5 19",
  moon: "M19.8 14A8.5 8.5 0 0 1 10 4.2 8.5 8.5 0 1 0 19.8 14z",
  logout: "M10 4H4v16h6 M10 12h11m-5-5 5 5-5 5",
  menu: "M3 6h18M3 12h18M3 18h18",
  arrow: "M4 12h15m-6-6 6 6-6 6",
  upload: "M12 15V3m-5 5 5-5 5 5 M4 14v6h16v-6",
  check: "m4 12 5 5L20 6",
  search: "M16 10a6 6 0 1 1-12 0 6 6 0 1 1 12 0m-1.5 4.5L21 21",
  close: "m6 6 12 12M18 6 6 18",
  shield: "m12 3 8 3v5c0 5-4 8-8 10-4-2-8-5-8-10V6z m-3.5 9 2.5 2.5 4.5-5",
  more: "M4 12h1m6.5 0h1m6.5 0h1",
  profile: "M16 8a4 4 0 1 1-8 0 4 4 0 1 1 8 0 M4 21v-2c0-3 4-5 8-5s8 2 8 5v2",
  add: "M12 4v16M4 12h16",
  refresh: "M20 10a8 8 0 1 0 .1 4 M20 4v6h-6",
  warning: "m12 3 10 18H2z M12 9v5m0 3v.3",
  pause: "M8 5v14m8-14v14",
  trash: "M3 6h18M9 6V3h6v3M6 6l1 15h10l1-15M10 10v7m4-7v7",
  chevron: "m8 10 4 4 4-4",
  bell: "M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9 M10 20a2 2 0 0 0 4 0",
  activity: "M2 12h5l3-8 4 16 3-8h5",
};
export function icon(name: string, size = 18): string {
  return (
    '<svg aria-hidden="true" width="' +
    size +
    '" height="' +
    size +
    '" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.65" stroke-linecap="round" stroke-linejoin="round"><path d="' +
    (Object.hasOwn(paths, name) ? paths[name] : paths.module) +
    '"/></svg>'
  );
}
export const mark =
  '<svg class="mark" aria-hidden="true" viewBox="0 0 32 32"><rect width="32" height="32" rx="9" fill="#852441"/><path fill="#fff" d="m6 23 8-15h4l-8 15zm9-7 4-7 7 14h-5z"/></svg>';
export const brand =
  '<div class="brand">' + mark + "<span>AdminCore</span></div>";
export function element<K extends keyof HTMLElementTagNameMap>(
  tag: K,
  text = "",
  cls = "",
) {
  const node = document.createElement(tag);
  node.textContent = text;
  node.className = cls;
  return node;
}
export function action(
  label: string,
  cls: string,
  press: () => void,
  symbol?: string,
) {
  const control = element("button", "", cls);
  control.type = "button";
  if (symbol) control.innerHTML = icon(symbol);
  control.append(document.createTextNode(label));
  control.onclick = press;
  return control;
}
let nextSetting = 0;
export function settingTitle(control: HTMLElement, title: string, description?: string, identifier?: string) {
  const line = element("span", "", "setting-title");
  const label = element("label", title);
  control.id = "setting-" + (++nextSetting);
  label.htmlFor = control.id;
  line.append(label);
  if (!description && !identifier) return line;
  const {help, tip} = settingHint(title, description || title, identifier);
  line.append(help, tip);
  return line;
}
export function settingHint(title: string, description = "", identifier?: string) {
  const help = element("button", "", "setting-info");
  help.type = "button";
  help.innerHTML = icon("info", 15);
  help.setAttribute("aria-label", "Пояснення · " + title);
  const tip = element("span", description, "setting-tooltip");
  tip.id = "setting-help-" + (++nextSetting);
  tip.setAttribute("role", "tooltip");
  tip.popover = "auto";
  if (identifier) tip.append(element("code", identifier));
  help.setAttribute("aria-describedby", tip.id);
  let closeTimer = 0;
  function hide() {
    clearTimeout(closeTimer);
    if (tip.matches(":popover-open")) tip.hidePopover();
  }
  function show() {
    clearTimeout(closeTimer);
    if (tip.matches(":popover-open")) return;
    tip.showPopover();
    const anchor = help.getBoundingClientRect();
    const box = tip.getBoundingClientRect();
    tip.style.left = Math.max(8, Math.min(anchor.left, document.documentElement.clientWidth - box.width - 8)) + "px";
    tip.style.top = (anchor.bottom + box.height + 8 < innerHeight
      ? anchor.bottom + 4 : Math.max(4, anchor.top - box.height - 4)) + "px";
  }
  function leave() {
    clearTimeout(closeTimer);
    closeTimer = window.setTimeout(() => {
      if (!tip.matches(":hover") && !help.matches(":hover,:focus")) hide();
    }, 120);
  }
  help.onpointerenter = help.onfocus = help.onclick = show;
  help.onpointerleave = tip.onpointerleave = help.onblur = leave;
  tip.onpointerenter = () => clearTimeout(closeTimer);
  help.onkeydown = event => {
    if (event.key === "Escape" && tip.matches(":popover-open")) {
      hide();
      event.preventDefault();
      event.stopPropagation();
    }
  };
  return {help, tip};
}
export function initials(value: string) {
  return value
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((word) => word[0])
    .join("")
    .toLocaleUpperCase();
}
export function message(error: unknown) {
  return error instanceof Error ? error.message : "Не вдалося виконати дію.";
}
export function json(method: string, data: unknown): RequestInit {
  return {
    method,
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(data),
  };
}
export type Requester = (
  path: string,
  options?: RequestInit,
) => Promise<Response>;
export interface ManagedFeature {
  id: string;
  displayName: string;
  permission: string;
  defaultVisible: boolean;
  description?: string;
  category?: string;
}
export interface ModuleInfo {
  showInMenu?: boolean;
  shellExtensions?: ShellExtension[];
  features?: ManagedFeature[];
  permissionLabels?: Record<string, {displayName: string; description?: string}>;
  id: string;
  name: string;
  version: string;
  apiVersion: number;
  enabled: boolean;
  available: boolean;
  webTag: string;
  icon?: string;
  permission: string;
  capabilities: string[];
  actionPermissions: Record<string, string>;
  capabilityPermissions: Record<string, string>;
}
export interface ShellExtension {
  id: string;
  title: string;
  icon: string;
  slot: "toolbar" | "workspace" | "profile";
  presentation: "popover" | "panel" | "settings";
  permission: string;
}
let dialogSequence = 0;
export function dialog(title: string) {
  const modal = element("dialog", "", "modal");
  const heading = element("h2", title);
  heading.id = "dialog-heading-" + ++dialogSequence;
  modal.setAttribute("aria-labelledby", heading.id);
  const head = element("header");
  const close = action("", "icon-button", () => modal.close(), "close");
  close.setAttribute("aria-label", "Закрити");
  head.append(heading, close);
  modal.append(head);
  modal.addEventListener("close", () => modal.remove(), { once: true });
  document.body.append(modal);
  return modal;
}
