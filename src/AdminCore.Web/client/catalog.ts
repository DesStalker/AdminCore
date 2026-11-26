import {
  action,
  dialog,
  element,
  icon,
  json,
  message,
  ModuleInfo,
  Requester,
} from "./ui.js";

export async function catalogPanel(
  body: HTMLElement,
  request: Requester,
  changed: (reload?: boolean) => Promise<void>,
) {
  const rows: ModuleInfo[] = await (await request("/api/admin/modules")).json();
  const frame = element("section", "", "registry");
  const head = element("div", "", "section-bar");
  const title = element("h2", "Встановлені модулі");
  title.append(element("span", String(rows.length), "count"));
  const result = element("p", "", "notice");
  result.setAttribute("role", "status");
  async function run(
    control: HTMLButtonElement,
    call: () => Promise<Response>,
    modal?: HTMLDialogElement,
  ) {
    if (control.disabled) return;
    control.disabled = true;
    const outcome =
      modal?.querySelector<HTMLElement>('[role="alert"]') ?? result;
    outcome.textContent = "";
    try {
      await call();
      modal?.close();
      await changed();
    } catch (error) {
      outcome.textContent = message(error);
    } finally {
      control.disabled = false;
    }
  }
  function upload(item?: ModuleInfo) {
    const modal = dialog(item ? "Оновити пакет" : "Імпорт модуля");
    const form = element("form", "", "dialog-form");
    const hint = element(
      "p",
      item
        ? "Поточна версія " +
            item.name +
            " — " +
            item.version +
            ". Виберіть новішу збірку з міграцією для цієї версії."
        : "Виберіть незалежний пакет AdminCore у форматі .acmod.",
      "muted",
    );
    const label = element("label", "Пакет модуля");
    const file = element("input");
    file.type = "file";
    file.accept = ".acmod";
    file.required = true;
    label.append(file);
    const error = element("p", "", "notice");
    error.setAttribute("role", "alert");
    const submit = element(
      "button",
      item ? "Оновити пакет" : "Імпортувати",
      "button primary",
    );
    submit.type = "submit";
    form.append(hint, label, error, submit);
    modal.append(form);
    modal.showModal();
    file.focus();
    form.onsubmit = (e) => {
      e.preventDefault();
      const data = file.files?.[0];
      if (!data) return;
      const headers = new Headers({
        "Content-Type": "application/octet-stream",
      });
      if (item) headers.set("X-AdminCore-Module-Version", item.version);
      void run(
        submit,
        () =>
          request(
            item
              ? "/api/admin/modules/" + encodeURIComponent(item.id) + "/package"
              : "/api/admin/modules/import",
            { method: item ? "PUT" : "POST", headers, body: data },
          ),
        modal,
      );
    };
  }
  function remove(item: ModuleInfo) {
    const modal = dialog("Видалити модуль?");
    const form = element("form", "", "dialog-form");
    const warning = element(
      "p",
      "Видалення «" +
        item.name +
        "» також видалить його базу даних та історію. Відновлення потребує резервної копії.",
    );
    const label = element("label", "Для підтвердження введіть " + item.id);
    const input = element("input");
    input.required = true;
    input.autocomplete = "off";
    label.append(input);
    const error = element("p", "", "notice");
    error.setAttribute("role", "alert");
    const remove = element(
      "button",
      "Видалити модуль і дані",
      "button destructive",
    );
    remove.disabled = true;
    input.oninput = () => {
      remove.disabled = input.value !== item.id;
    };
    form.onsubmit = (e) => {
      e.preventDefault();
      if (input.value === item.id)
        void run(
          remove,
          () =>
            request("/api/admin/modules/" + encodeURIComponent(item.id), {
              method: "DELETE",
              headers: {
                "X-AdminCore-Module-Version": item.version,
                "X-Confirm-Module": input.value,
              },
            }),
          modal,
        );
    };
    form.append(warning, label, error, remove);
    modal.append(form);
    modal.showModal();
    input.focus();
  }
  head.append(
    title,
    action("Імпорт пакета", "button primary", () => upload(), "upload"),
  );
  const list = element("div", "", "registry-list");
  for (const item of rows.sort((a, b) => a.name.localeCompare(b.name, "uk"))) {
    const row = element("article", "", "registry-row");
    const symbol = element("div", "", "tile-icon");
    symbol.innerHTML = icon(item.icon ?? "module", 23);
    const name = element("div", "", "row-copy");
    name.append(element("strong", item.name), element("small", item.id));
    const status = element(
      "span",
      item.enabled ? (item.available ? "Активний" : "Недоступний") : "Вимкнено",
      "badge " + (item.enabled && item.available ? "good" : "bad"),
    );
    status.insertAdjacentHTML(
      "afterbegin",
      icon(!item.enabled ? "pause" : item.available ? "check" : "warning", 13),
    );
    const version = element("span", "v" + item.version, "version");
    const tools = element("div", "", "row-tools");
    const toggle = action(
      item.enabled ? "Вимкнути" : "Увімкнути",
      "button " + (item.enabled ? "suspend" : "enable"),
      async () => {
        toggle.disabled = true;
        try {
          const saved: ModuleInfo = await (
            await request(
              "/api/admin/modules/" + encodeURIComponent(item.id) + "/enabled",
              json("PUT", { enabled: !item.enabled }),
            )
          ).json();
          Object.assign(item, saved);
          toggle.textContent = item.enabled ? "Вимкнути" : "Увімкнути";
          toggle.className = "button " + (item.enabled ? "suspend" : "enable");
          status.className =
            "badge " + (item.enabled && item.available ? "good" : "bad");
          status.textContent = item.enabled
            ? item.available
              ? "Активний"
              : "Недоступний"
            : "Вимкнено";
          status.insertAdjacentHTML(
            "afterbegin",
            icon(
              !item.enabled ? "pause" : item.available ? "check" : "warning",
              13,
            ),
          );
          await changed(false);
          result.textContent = item.name + " · " + status.textContent;
          result.className = "notice saved";
        } catch (err) {
          result.className = "notice";
          result.textContent = message(err);
        } finally {
          toggle.disabled = false;
        }
      },
    );
    const more = action(
      "",
      "icon-button",
      () => {
        const menu = dialog(item.name);
        const actions = element("div", "", "action-menu");
        actions.append(
          action(
            "Оновити пакет",
            "button",
            () => {
              menu.close();
              upload(item);
            },
            "upload",
          ),
          action(
            "Видалити модуль",
            "button destructive",
            () => {
              menu.close();
              remove(item);
            },
            "trash",
          ),
        );
        menu.append(actions);
        menu.showModal();
      },
      "more",
    );
    more.setAttribute("aria-label", "Дії з модулем " + item.name);
    more.title = "Дії з модулем";
    tools.append(toggle, more);
    row.append(symbol, name, version, status, tools);
    list.append(row);
  }
  if (!rows.length)
    list.append(element("p", "Ще немає встановлених модулів.", "empty"));
  frame.append(head, list, result);
  body.replaceChildren(frame);
}
