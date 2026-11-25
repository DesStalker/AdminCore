type State = "in_service" | "planned_downtime" | "unplanned_downtime" | "in_repair";
interface Supply {
  description?: string;
  type?: string;
  level?: number;
  unit?: string;
  maxCapacity?: number;
}
interface Measurements {
  deviceName?: string;
  model?: string;
  location?: string;
  printerState?: string;
  reasons?: string[];
  pagesCompleted?: number;
  impressionsCompleted?: number;
  supplies?: Supply[];
}
interface Printer {
  id: string;
  name: string;
  location: string;
  source: "ipp" | "simulator";
  administrativeState: State;
  reason: string;
  expectedReturnAt: string | null;
  freshness: "never" | "fresh" | "stale";
  reachability: string;
  observedAt: string | null;
  outcome: string | null;
  lastSuccessAt: string | null;
  measurements: Measurements | null;
  history?: { state: State; changedAt: string; actor: string; reason: string }[];
}
const states: Record<State, string> = {
  in_service: "В експлуатації",
  planned_downtime: "Плановий простій",
  unplanned_downtime: "Позаплановий простій",
  in_repair: "У ремонті",
};
const technical: Record<string, string> = {
  idle: "Готовий до друку",
  processing: "Друкує",
  stopped: "Технічна зупинка",
};
const date = (value?: string | null) => (value ? new Date(value).toLocaleString("uk-UA") : "—");
function asOfNow(p: Printer): Printer {
  if (p.freshness === "fresh" && p.observedAt && Date.now() - Date.parse(p.observedAt) > 300_000)
    return { ...p, freshness: "stale", reachability: "unknown" };
  return p;
}
function status(p: Printer) {
  if (p.administrativeState !== "in_service") return states[p.administrativeState];
  if (p.freshness !== "fresh")
    return p.freshness === "never" ? "Очікується перший звіт" : "Стан невідомий · дані застаріли";
  if (p.outcome === "unreachable") return "Немає відповіді Collector";
  if (p.outcome === "poll_error") return "Помилка опитування";
  return technical[p.measurements?.printerState ?? ""] ?? "Пристрій відповідає";
}
const styles = `
:host { display:block; color:var(--ac-text,#203932) } * { box-sizing:border-box }
section,details { background:var(--ac-panel,#fff); border:1px solid var(--ac-border,#cbd8d4); border-radius:.7rem; padding:1.1rem; margin-bottom:.85rem }
h2,h3,p,dl { margin:0 } h2 { font-size:1.25rem } h3 { font-size:1rem; margin:1.1rem 0 .5rem }
summary { cursor:pointer; font-weight:650 } button,input,select,textarea { font:inherit;color:inherit }
button { background:var(--ac-panel,#fff);cursor:pointer;border:1px solid var(--ac-border,#b7c9c5);border-radius:.4rem;padding:.5rem .8rem }
button:hover,.device.selected { background:var(--ac-soft,#eaf4ef) } button:disabled { opacity:.65;cursor:wait }
button:focus-visible,input:focus-visible,select:focus-visible { outline:2px solid var(--ac-accent,#188f78);outline-offset:2px }
input,select { background:var(--ac-bg,#f5f8f6);border:1px solid var(--ac-border,#cbd8d4);padding:.55rem;border-radius:.35rem;min-width:0;width:100% }
.layout { display:grid;grid-template-columns:minmax(12rem,1fr) minmax(0,2.2fr);gap:.85rem;align-items:start }
.toolbar,.line { display:flex;align-items:center;justify-content:space-between;gap:.5rem;flex-wrap:wrap }
.devices { display:grid;gap:.45rem;margin-top:.8rem }.device {text-align:start;overflow-wrap:anywhere} .device strong,.device small { display:block }
small,dt,.muted { color:var(--ac-muted,#526b65) }.detail dt,.detail dd { margin:0;overflow-wrap:anywhere }
.detail dl { display:grid;grid-template-columns:minmax(7rem,1fr) minmax(0,1.6fr);gap:.4rem .65rem }
form { display:grid;grid-template-columns:repeat(auto-fit,minmax(10rem,1fr));align-items:end;gap:.65rem;margin-top:.7rem }
label { display:grid;gap:.3rem;font-size:.92rem }
.source { background:var(--ac-soft,#eaf4ef);color:var(--ac-text,#203932);padding:.2rem .5rem;border-radius:.35rem;font-size:.85rem }
.error { color:var(--ac-text,#713929);background:var(--ac-soft,#f8eeea);padding:.6rem;border-inline-start:.2rem solid #bf694a;margin-bottom:.7rem }
.error:empty { display:none }.history { padding-left:1.25rem;line-height:1.5 }
@media(max-width:760px){.layout{grid-template-columns:1fr}.detail dl{grid-template-columns:minmax(6rem,.8fr) minmax(0,1.2fr)}}
`;
function node<K extends keyof HTMLElementTagNameMap>(tag: K, text?: string) {
  const el = document.createElement(tag);
  if (text !== undefined) el.textContent = text;
  return el;
}
class PrintersPanel extends HTMLElement implements AdminCoreModuleElement {
  client!: AdminCoreModuleClient;
  private readonly root = this.attachShadow({ mode: "open" });
  private selected = "";
  private change = 0;
  private timer?: number;
  private polling = false;
  private latest: Printer[] = [];
  private readonly visible = () => {
    if (!document.hidden) void this.poll();
  };

  connectedCallback() {
    this.root.innerHTML =
      "<style>" +
      styles +
      '</style><div class="error" role="alert"></div><div class="poll-error" role="status"></div><div class="manage"></div><div class="layout"><section><div class="toolbar"><h2>Пристрої</h2><button class="reload">Оновити</button></div><div class="devices"></div></section><div class="detail"></div></div>';
    this.root.querySelector(".reload")!.addEventListener("click", () => void this.reload());
    if (this.client.can("printers.manage")) this.registration();
    void this.reload();
    this.timer = window.setInterval(() => void this.poll(), 15_000);
    document.addEventListener("visibilitychange", this.visible);
  }
  disconnectedCallback() {
    window.clearInterval(this.timer);
    document.removeEventListener("visibilitychange", this.visible);
    this.change++;
    this.latest = [];
  }
  private error(e: unknown) {
    this.root.querySelector(".error")!.textContent = e instanceof Error ? e.message : String(e);
  }
  private async reload() {
    const generation = ++this.change;
    try {
      this.error("");
      const list = await this.client.invoke<Printer[]>("list");
      if (generation !== this.change) return;
      this.latest = list;
      this.selected = list.some((x) => x.id === this.selected) ? this.selected : (list[0]?.id ?? "");
      this.updateMenu(list);
      const box = this.root.querySelector(".devices")!;
      if (this.selected) await this.detail(this.selected);
      else {
        box.textContent = "Пристроїв немає.";
        this.root.querySelector(".detail")!.replaceChildren();
      }
    } catch (e) {
      if (generation === this.change) this.error(e);
    }
  }
  private updateMenu(list: Printer[]) {
    const box = this.root.querySelector(".devices")!;
    const old = new Map(
      Array.from(box.querySelectorAll<HTMLButtonElement>("button"), (b) => [b.dataset.id, b]),
    );
    if (!old.size && list.length) box.replaceChildren();
    for (const [index, value] of list.entries()) {
      const p = asOfNow(value);
      let b = old.get(p.id);
      if (!b) {
        b = node("button");
        b.className = "device";
        b.dataset.id = p.id;
        b.append(node("strong"), node("small"));
        b.addEventListener("click", () => void this.detail(p.id));
      }
      old.delete(p.id);
      b.classList.toggle("selected", p.id === this.selected);
      b.querySelector("strong")!.textContent = p.name;
      b.querySelector("small")!.textContent = [
        p.source === "simulator" ? "Симулятор" : "IPP",
        status(p),
      ].join(" · ");
      if (box.children[index] !== b) box.insertBefore(b, box.children[index] ?? null);
    }
    for (const removed of old.values()) removed.remove();
    if (!list.length) box.textContent = "Пристроїв немає.";
  }
  private updateFacts(list: Printer[]) {
    this.updateMenu(list);
    const current = list.find((p) => p.id === this.selected);
    const card = this.root.querySelector<HTMLElement>(".facts");
    if (current && card?.dataset.id === current.id) card.replaceWith(this.card(current));
  }
  private async poll() {
    if (!this.isConnected || document.hidden) return;
    this.updateFacts(this.latest);
    if (this.polling) return;
    this.polling = true;
    const generation = this.change;
    try {
      const list = await this.client.invoke<Printer[]>("list");
      if (generation !== this.change || !this.isConnected) return;
      this.latest = list;
      this.updateFacts(list);
      this.root.querySelector(".poll-error")!.textContent = "";
      if (!this.selected && list.length) await this.detail(list[0].id);
    } catch {
      if (generation === this.change && this.isConnected)
        this.root.querySelector(".poll-error")!.textContent =
          "Оновлення тимчасово недоступне. Показано останні отримані дані.";
    } finally {
      this.polling = false;
    }
  }
  private card(input: Printer) {
    const p = asOfNow(input);
    const card = node("section");
    card.className = "facts";
    card.dataset.id = p.id;
    const head = node("div");
    head.className = "line";
    const badge = node("span", p.source === "simulator" ? "Симулятор" : "Collector · IPP");
    badge.className = "source";
    head.append(node("h2", p.name), badge);
    card.append(head, node("h3", status(p)));
    const fields = (heading: string, pairs: [string, string | number | null | undefined][]) => {
      card.append(node("h3", heading));
      const dl = node("dl");
      for (const [key, value] of pairs)
        if (value !== undefined && value !== null && value !== "")
          dl.append(node("dt", key), node("dd", String(value)));
      card.append(dl);
    };
    fields("Експлуатація", [
      ["Ідентифікатор", p.id],
      ["Розташування", p.location],
      ["Стан", states[p.administrativeState]],
      ["Причина", p.reason],
      ["Очікуване повернення", p.expectedReturnAt && date(p.expectedReturnAt)],
    ]);
    fields("Телеметрія", [
      ["Останнє опитування", date(p.observedAt)],
      [
        "Свіжість",
        { never: "Звітів ще немає", fresh: "Актуальні дані", stale: "Дані застаріли" }[p.freshness],
      ],
      [
        "Доступність",
        { unknown: "Невідома", reachable: "Відповідає", unreachable: "Немає відповіді" }[p.reachability],
      ],
      ["Останнє успішне опитування", date(p.lastSuccessAt)],
    ]);
    if (p.measurements) {
      const m = p.measurements;
      fields("Останні отримані показники", [
        ["Ім’я пристрою", m.deviceName],
        ["Модель", m.model],
        ["Місце за даними пристрою", m.location],
        ["Стан пристрою", technical[m.printerState ?? ""]],
        ["Надруковані сторінки", m.pagesCompleted],
        ["Відбитки", m.impressionsCompleted],
        ["Попередження", m.reasons?.filter((x) => x !== "none").join(", ")],
      ]);
      if (m.supplies?.length)
        fields(
          "Витратні матеріали",
          m.supplies.map((s) => [
            s.description ?? s.type ?? "Матеріал",
            [s.level, s.maxCapacity === undefined ? "" : "/ " + s.maxCapacity, s.unit]
              .filter((v) => v !== undefined && v !== "")
              .join(" ") || "Рівень невідомий",
          ]),
        );
    }
    return card;
  }
  private async detail(id: string) {
    const generation = ++this.change;
    this.selected = id;
    try {
      this.error("");
      const p = await this.client.invoke<Printer>("detail", { id });
      if (generation !== this.change) return;
      this.root
        .querySelectorAll<HTMLButtonElement>(".device")
        .forEach((b) => b.classList.toggle("selected", b.dataset.id === id));
      const detail = this.root.querySelector(".detail")!;
      detail.replaceChildren();
      detail.append(this.card(p));
      if (this.client.hasCapability("tasks", "tasks.prefill")) {
        const bar = node("section"),
          b = node("button", "Повідомити про проблему");
        bar.append(b);
        detail.append(bar);
        b.addEventListener("click", async () => {
          b.disabled = true;
          try {
            const n = await this.client.invoke<{ moduleId: string; context: unknown }>("report-problem", {
              id: p.id,
            });
            await this.client.navigate(n.moduleId, n.context);
          } catch (e) {
            this.error(e);
          } finally {
            b.disabled = false;
          }
        });
      } else if (this.client.can("tasks.view") && this.client.can("tasks.create")) {
        detail.append(node("p", "Створення заявки тимчасово недоступне."));
      }
      if (this.client.can("printers.manage")) this.stateEditor(detail, p);
      if (p.history?.length) {
        const log = node("details");
        log.append(node("summary", "Історія експлуатаційного стану"));
        const ul = node("ul");
        ul.className = "history";
        p.history.forEach((h) =>
          ul.append(
            node("li", [date(h.changedAt), states[h.state], h.actor, h.reason].filter(Boolean).join(" · ")),
          ),
        );
        log.append(ul);
        detail.append(log);
      }
    } catch (e) {
      if (generation === this.change) this.error(e);
    }
  }
  private onSubmit(form: HTMLFormElement, save: (data: FormData) => Promise<void>) {
    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      const b = form.querySelector("button")!;
      if (b.disabled) return;
      b.disabled = true;
      try {
        this.error("");
        await save(new FormData(form));
        await this.reload();
      } catch (err) {
        this.error(err);
      } finally {
        b.disabled = false;
      }
    });
  }
  private registration() {
    const manage = this.root.querySelector(".manage")!;
    manage.innerHTML =
      '<details><summary>Зареєструвати принтер</summary><form><label>Сталий ID<input name="id" pattern="[a-z][a-z0-9\\-]{0,63}" maxlength="64" required></label><label>Назва<input name="name" maxlength="120" required></label><label>Розташування<input name="location" maxlength="200"></label><label>Джерело<select name="source"><option value="ipp">Пристрій IPP</option><option value="simulator">Симулятор</option></select></label><button>Додати принтер</button></form></details>';
    const form = manage.querySelector("form")!;
    this.onSubmit(form, async (data) => {
      await this.client.invoke("register", {
        id: data.get("id"),
        name: data.get("name"),
        location: data.get("location"),
        source: data.get("source"),
      });
      this.selected = String(data.get("id"));
      form.reset();
      manage.querySelector("details")!.open = false;
    });
  }
  private stateEditor(target: Element, p: Printer) {
    const area = node("details");
    area.innerHTML =
      '<summary>Змінити експлуатаційний стан</summary><form><label>Новий стан<select name="state"></select></label><label>Причина / коментар<input name="reason" maxlength="500"></label><label>Очікуване повернення<input name="expected" type="datetime-local"></label><button>Зберегти стан</button></form>';
    const form = area.querySelector("form")!,
      select = form.querySelector("select")!;
    Object.entries(states).forEach(([v, label]) => select.add(new Option(label, v)));
    select.value = p.administrativeState;
    form.querySelector<HTMLInputElement>('[name="reason"]')!.value = p.reason;
    const expected = form.querySelector<HTMLInputElement>('[name="expected"]')!;
    if (p.expectedReturnAt) {
      const t = new Date(p.expectedReturnAt);
      expected.value = new Date(t.getTime() - t.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
    }
    const stateChanged = () => {
      expected.disabled = select.value === "in_service";
      form.querySelector<HTMLInputElement>('[name="reason"]')!.required = !expected.disabled;
    };
    stateChanged();
    select.addEventListener("change", stateChanged);
    this.onSubmit(form, async (data) => {
      const t = String(data.get("expected") ?? "");
      await this.client.invoke("set-state", {
        id: p.id,
        state: data.get("state"),
        reason: data.get("reason"),
        expectedReturnAt: t ? new Date(t).toISOString() : null,
      });
    });
    target.append(area);
  }
}
customElements.define("ac-printers", PrintersPanel);
export {};
