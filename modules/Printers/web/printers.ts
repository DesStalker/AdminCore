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
  availability: {tone: Tone; label: string; symbol: string};
}
type Tone = "good" | "info" | "warn" | "bad" | "muted";
interface Counts {activeTickets: number; uniqueAuthors: number}
interface LogPage {next: number | null; items: {state: State; changedAt: string; actor: string; reason: string; expectedReturnAt: string | null}[]}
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
    return { ...p, freshness: "stale", reachability: "unknown", availability: p.administrativeState === "in_service" ? {tone:"muted", label:"Стан невідомий · дані застаріли", symbol:"?"} : p.availability };
  return p;
}
const reasons: Record<string, string> = {
  "media-jam-error": "Заминання паперу",
  "media-empty-error": "Немає паперу",
  "toner-low-warning": "Мало тонера",
  "cover-open-error": "Відкрита кришка",
  "door-open-error": "Відкриті дверцята",
  "toner-empty-error": "Закінчився тонер",
};
function warning(p: Printer) {
  return (p.measurements?.reasons ?? []).filter((x) => x !== "none");
}
const styles = `
:host{display:block;--paper:var(--ac-bg,#f6f5f2);--surface:var(--ac-panel,#fff);--ink:var(--ac-text,#25232a);
--muted:var(--ac-muted,#686267);--rule:var(--ac-border,#dbd6d7);--wine:var(--ac-accent,#852441);
--wash:var(--ac-soft,#f5e9ed);--green:var(--ac-good,#28755b);--amber:var(--ac-warn,#946413);--red:var(--ac-error,#a43b4b);color:var(--ink)}
*{box-sizing:border-box}h2,h3,h4,p,dl,dd{margin:0}button,input,select{font:inherit;color:inherit}
button,summary{cursor:pointer}button,input,select{background:var(--surface);border:1px solid var(--rule);border-radius:7px;padding:8px 12px}
button:hover{border-color:var(--wine)}button:focus-visible,summary:focus-visible,input:focus-visible,select:focus-visible{outline:2px solid var(--wine);outline-offset:2px}
button:disabled{opacity:.6}small,.minor,dt{color:var(--muted)}button{font-weight:550}
.module-head{display:flex;align-items:center;justify-content:space-between;gap:12px;margin-bottom:14px}.module-head h1{margin:0;font-size:clamp(24px,2.4vw,34px);line-height:1.1;letter-spacing:-.04em}.strip{display:flex;flex-wrap:wrap;gap:1px;border:1px solid var(--rule);border-radius:10px;background:var(--rule);overflow:hidden;margin:0 0 16px}
.metric{flex:1 1 150px;min-width:0;background:var(--surface);font-size:13px;text-align:left;border:none;border-radius:0;display:flex;align-items:center;justify-content:space-between;gap:8px;padding:13px 16px}
.metric span{overflow-wrap:anywhere}.metric[aria-pressed="true"]{box-shadow:inset 0 -3px var(--wine);background:var(--wash)}.metric b{font-size:21px;line-height:1;font-variant-numeric:tabular-nums}
.layout{display:grid;grid-template-columns:minmax(215px,.78fr) minmax(0,1.68fr);gap:16px;align-items:start}
.catalog,.facts,.actions,details{background:var(--surface);border:1px solid var(--rule);border-radius:10px}
.catalog{padding:16px}.toolbar,.line,.headline,.card-head,.supplytop,.actionline{display:flex;align-items:center;justify-content:space-between;gap:10px}
.toolbar h2,.measure h3,.operation h3{font-size:16px;letter-spacing:-.015em}.reload{font-size:12px;padding:6px 9px}
.search{width:100%;margin:13px 0 9px;background:var(--paper);min-width:0}
.devices{display:grid;gap:3px}.device{border:1px solid transparent;border-radius:7px;background:transparent;display:grid;grid-template-columns:21px minmax(0,1fr);column-gap:10px;text-align:left;padding:10px 8px;align-items:start}
.device:hover{background:var(--paper)}.device.selected{background:var(--wash);border-color:var(--rule);box-shadow:inset 3px 0 var(--wine)}
.device-copy{display:grid;gap:3px}.device strong{font-size:14px;overflow-wrap:anywhere}.device small,.source,.minor,.signal{font-size:12px;line-height:1.45}
.printer-glyph{position:relative;display:inline-block;width:18px;height:12px;border:1.6px solid currentColor;border-radius:3px;margin:5px 0;color:var(--wine)}
.printer-glyph::before,.printer-glyph::after{position:absolute;content:"";left:2px;width:10px;height:5px;border:1.5px solid currentColor;background:var(--surface);border-radius:1px}
.printer-glyph::before{top:-6px}.printer-glyph::after{bottom:-4px}.signal{display:inline-flex;align-items:center;gap:6px;font-weight:600}.signal:before{content:"";width:7px;height:7px;border-radius:50%;background:currentColor;flex:none}
.good{color:var(--green)}.warn{color:var(--amber)}.bad{color:var(--red)}.muted{color:var(--muted)}
.detail{min-width:0;display:grid;gap:12px}.facts{overflow:hidden}.hero{padding:19px 20px 15px;border-bottom:1px solid var(--rule)}.headline{align-items:flex-start}.name{min-width:0}
.name h2{font-size:clamp(20px,1.75vw,28px);letter-spacing:-.035em;line-height:1.15;overflow-wrap:anywhere}.place{color:var(--muted);font-size:13px;margin-top:5px}
.source{border:1px solid var(--rule);padding:2px 7px;border-radius:5px;color:var(--muted);white-space:nowrap}.hero .signal{font-size:14px}.hero{display:grid;grid-template-columns:minmax(0,1fr) auto;align-items:center;gap:12px}.hero .headline,.hero>.place{grid-column:1/-1}.hero-ctas{font-size:12px;color:var(--muted)}.hero-ctas button{font-size:12px;padding:6px 9px}.hero-ctas:empty{display:none}@media(max-width:480px){.hero{grid-template-columns:1fr}}
.block{padding:15px 20px}.block+.block{border-top:1px solid var(--rule)}.block h3{font-size:16px;letter-spacing:-.02em}
.values{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:9px 18px;margin-top:12px}.values div{min-width:0}
dt{font-size:12px}dd{font-size:14px;font-weight:550;overflow-wrap:anywhere;margin-top:2px}
.alerts{display:flex;gap:6px;flex-wrap:wrap;margin-top:10px}.warning{font-size:12px;font-weight:600;color:var(--amber);border-left:2px solid currentColor;padding:2px 7px}
.meter{height:7px;overflow:hidden;border-radius:8px;background:var(--rule);margin:6px 0 8px}.meter i{display:block;height:100%;border-radius:inherit;background:currentColor}
.supply{margin-top:10px}.supplytop{font-size:13px}.supplytop b{font-variant-numeric:tabular-nums}
.actions{padding:10px 14px}.primary{background:var(--wine);border-color:var(--wine);color:var(--ac-on-accent,#fff)}
details{padding:11px 14px}summary{font-size:14px;font-weight:620}.manage:not(:empty){margin-bottom:12px}
form{display:grid;grid-template-columns:repeat(auto-fit,minmax(135px,1fr));align-items:end;gap:10px;margin-top:12px}
label{display:grid;gap:4px;font-size:12px;color:var(--muted)}input,select{min-width:0;width:100%;color:var(--ink)}
.history{padding-left:19px;line-height:1.6;font-size:13px}.error,.poll-error:not(:empty){border-left:3px solid var(--red);background:var(--surface);padding:8px;margin-bottom:9px}
.error:empty{display:none}.list-empty{padding:12px 0;color:var(--muted);font-size:13px}
@media(max-width:1020px){.layout{grid-template-columns:minmax(185px,.75fr) minmax(0,1.45fr)}.metric{padding:12px 10px}.block,.hero{padding:14px}}
@media(max-width:760px){.layout{grid-template-columns:1fr}.devices{grid-template-columns:repeat(auto-fit,minmax(min(170px,100%),1fr))}.catalog{padding:12px}}
@media(max-width:400px){.values{grid-template-columns:1fr}.headline{flex-wrap:wrap}}

.signal:before{content:attr(data-symbol);display:inline-grid;place-items:center;width:16px;height:16px;font-size:12px;line-height:1;border-radius:4px;background:color-mix(in srgb,currentColor 12%,transparent)}
.info{color:var(--ac-info,light-dark(#285b8e,#95c8fa))}
.hero{grid-template-columns:minmax(0,1fr) auto;grid-template-areas:"identity action" "signal signal" "reason reason";align-items:start}
.hero .headline{grid-area:identity;display:block}.name .source{display:inline-block;margin-top:7px}.hero .hero-ctas{grid-area:action;justify-self:end}.hero>.signal{grid-area:signal}.hero>.place{grid-area:reason;margin:0}
.ticket-summary{padding:10px 20px;display:flex;align-items:center;gap:10px;font-size:13px;border-bottom:1px solid var(--rule);overflow-wrap:anywhere}
.ticket-summary.active{color:var(--ac-info,light-dark(#285b8e,#95c8fa));background:color-mix(in srgb,currentColor 7%,var(--surface))}
.ticket-summary.active strong{color:var(--ink)}.ticket-summary:empty,.ticket-summary[hidden]{display:none}.ticket-summary small{font-size:12px}
.metric[data-filter=available] b{color:var(--green)}.metric[data-filter=warn] b{color:var(--amber)}.metric[data-filter=bad] b,.warning.critical{color:var(--red)}.metric[data-filter=muted] b{color:var(--muted)}
form{grid-template-columns:repeat(2,minmax(0,1fr));align-items:start}form button{align-self:end;justify-self:start}form :is(input,select,button){min-height:38px}
.state-editor{container:printer-state / inline-size}
@container printer-state (max-width:410px){form{grid-template-columns:minmax(0,1fr)}}
.state-editor [name=reason]{width:100%}.history{list-style:none;padding:0}.history li{display:grid;gap:2px;border-top:1px solid var(--rule);padding:9px 0}.history li small{font-size:12px}
@media(max-width:520px){.hero{grid-template-columns:1fr;grid-template-areas:"identity" "action" "signal" "reason"}.hero .hero-ctas{justify-self:start}.ticket-summary{align-items:flex-start;flex-direction:column;gap:3px}form{grid-template-columns:1fr}}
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
  private filter = "all";
  private query = "";
  private readonly drafts = new Map<string, { state: string; reason: string; expected: string }>();
  private change = 0;
  private counts?: {id: string; value: Counts | null};
  private logRequest = 0;
  private timer?: number;
  private polling = false;
  private latest: Printer[] = [];
  private readonly accessChanged = () => {
    const manage = this.root.querySelector(".manage");
    if (!manage) return;
    if (this.client.can("printers.manage")) {
      if (!manage.children.length) this.registration();
    } else {
      manage.replaceChildren();
      this.drafts.clear();
    }
    const value = this.latest.find((p) => p.id === this.selected);
    if (value && this.isConnected) {
      this.updateAccess(value);
      this.renderCounts(value.id);
    }
  };
  private readonly visible = () => {
    if (!document.hidden) void this.poll();
  };

  connectedCallback() {
    if (typeof this.client.isFeatureVisible !== "function") {
      const notice=node("p","Оновіть сторінку, щоб відкрити Printer Monitoring у новій версії AdminCore.");
      notice.setAttribute("role","status");
      this.root.replaceChildren(notice);
      return;
    }
    this.root.innerHTML =
      "<style>" +
      styles +
      '</style><div class="error" role="alert"></div><div class="poll-error" role="status"></div><header class="module-head"><h1>Printer Monitoring</h1></header><div class="strip" aria-label="Фільтри доступності"></div><div class="manage"></div><div class="layout"><section class="catalog"><div class="toolbar"><h2>Пристрої</h2></div><input class="search" type="search" placeholder="Назва або розташування" aria-label="Пошук принтера"><div class="devices"></div></section><div class="detail"></div></div>';
    const strip = this.root.querySelector(".strip")!;
    for (const [id, title] of [
      ["all", "Усього"],
      ["available", "Доступні"],
      ["warn", "Попередження"],
      ["bad", "Недоступні"],
      ["muted", "Без актуальних даних"],
    ]) {
      const b = node("button");
      b.className = "metric";
      b.dataset.filter = id;
      b.append(node("span", title), node("b", "0"));
      b.onclick = () => {
        this.filter = id;
        this.updateMenu(this.latest);
      };
      strip.append(b);
    }
    this.root.querySelector<HTMLInputElement>(".search")!.oninput = (e) => {
      this.query = (e.target as HTMLInputElement).value.trim().toLocaleLowerCase("uk");
      this.updateMenu(this.latest);
    };
    if (this.client.can("printers.manage")) this.registration();
    const target=(this.client.context as {objectId?:string}|null)?.objectId;
    void this.reload(typeof target==="string"?target:undefined);
    this.timer = window.setInterval(() => void this.poll(), 15_000);
    document.addEventListener("visibilitychange", this.visible);
    this.addEventListener("admincore-access", this.accessChanged);
  }
  disconnectedCallback() {
    window.clearInterval(this.timer);
    document.removeEventListener("visibilitychange", this.visible);
    this.removeEventListener("admincore-access", this.accessChanged);
    this.change++;
    this.latest = [];
  }
  private error(e: unknown) {
    this.root.querySelector(".error")!.textContent = e instanceof Error ? e.message : String(e);
  }
  private async reload(preferred?:string) {
    const generation = ++this.change;
    try {
      this.error("");
      const list = await this.client.invoke<Printer[]>("list");
      if (generation !== this.change) return;
      this.latest = list;
      this.selected = preferred ?? (list.some((x) => x.id === this.selected) ? this.selected : (list[0]?.id ?? ""));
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
  async refresh() {
    if(typeof this.client.isFeatureVisible !== "function")return;
    const generation = ++this.change;
    const list = await this.client.invoke<Printer[]>("list");
    if (generation !== this.change || !this.isConnected) return;
    this.latest = list;
    this.accessChanged();
    this.updateFacts(list);
    const id = list.find(p => p.id === this.selected)?.id ?? list[0]?.id;
    if (id) await this.detail(id);
    this.root.querySelector(".state-history")?.dispatchEvent(new Event("history-refresh"));
  }
  private updateMenu(list: Printer[]) {
    const box = this.root.querySelector(".devices")!;
    const group = (p: Printer) => {
      const t = asOfNow(p).availability.tone;
      return t === "good" || t === "info" ? "available" : t;
    };
    for (const b of this.root.querySelectorAll<HTMLButtonElement>(".metric")) {
      const f = b.dataset.filter;
      b.setAttribute("aria-pressed", String(f === this.filter));
      b.querySelector("b")!.textContent = String(
        f === "all" ? list.length : list.filter((p) => group(p) === f).length,
      );
    }
    list = list.filter(
      (p) =>
        (this.filter === "all" || this.filter === group(p)) &&
        [p.name, p.id, p.location].join(" ").toLocaleLowerCase("uk").includes(this.query),
    );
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
        const icon = node("i");
        icon.className = "printer-glyph";
        icon.setAttribute("aria-hidden", "true");
        const copy = node("span");
        copy.className = "device-copy";
        copy.append(node("strong"), node("small"), node("span"));
        b.append(icon, copy);
        b.addEventListener("click", () => void this.detail(p.id));
      }
      old.delete(p.id);
      b.classList.toggle("selected", p.id === this.selected);
      b.querySelector("strong")!.textContent = p.name;
      b.querySelector("small")!.textContent = [p.location, p.source === "simulator" ? "Симулятор" : "IPP"]
        .filter(Boolean)
        .join(" · ");
      const signal = b.querySelector(".device-copy > span")!;
      signal.className = "signal " + p.availability.tone;
      signal.setAttribute("data-symbol",p.availability.symbol);
      signal.textContent = p.availability.label;
      if (box.children[index] !== b) box.insertBefore(b, box.children[index] ?? null);
    }
    for (const removed of old.values()) removed.remove();
    if (!list.length) {
      const empty = node("p", this.query || this.filter !== "all" ? "Немає збігів." : "Пристроїв немає.");
      empty.className = "list-empty";
      box.replaceChildren(empty);
    }
  }
  private updateFacts(list: Printer[]) {
    this.updateMenu(list);
    const current = list.find((p) => p.id === this.selected);
    const card = this.root.querySelector<HTMLElement>(".facts");
    if (current && card?.dataset.id === current.id) {
      this.patchCard(card, current);
      this.updateAccess(current);
    }
  }
  private patchCard(card: HTMLElement, printer: Printer) {
    const next = this.card(printer);
    const hero = card.querySelector(".hero")!;
    const newHero = next.querySelector(".hero")!;
    for (const selector of [".headline", ".signal", ":scope > .place"]) {
      const old = hero.querySelector(selector);
      const value = newHero.querySelector(selector);
      if (old && value && !old.isEqualNode(value)) old.replaceWith(value);
      else if (!value) old?.remove();
      else if (!old && value) hero.insertBefore(value, hero.querySelector(".hero-ctas"));
    }
    const sections = Array.from(card.querySelectorAll(":scope > .block"));
    for (const block of next.querySelectorAll(":scope > .block")) {
      const index = sections.findIndex(s => s.querySelector("h3")?.textContent === block.querySelector("h3")?.textContent);
      if (index < 0) card.append(block);
      else {
        const [section] = sections.splice(index, 1);
        if (!section.isEqualNode(block)) section.replaceWith(block);
      }
    }
    sections.forEach(s => s.remove());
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
      else if (this.selected) await this.readCounts(this.selected, generation);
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
    const hero = node("div");
    hero.className = "hero";
    const headline = node("div");
    headline.className = "headline";
    const identity = node("div");
    identity.className = "name";
    identity.append(node("h2", p.name));
    const place = node("p", [p.location, p.id].filter(Boolean).join(" · "));
    place.className = "place";
    identity.append(place);
    const badge = node("span", p.source === "simulator" ? "Симулятор" : "Collector · IPP");
    badge.className = "source";
    identity.append(badge);
    headline.append(identity);
    const sig = node("div", p.availability.label);
    sig.className = "signal " + p.availability.tone;
    sig.dataset.symbol=p.availability.symbol;
    hero.append(headline, sig);
    if (p.administrativeState !== "in_service" && p.reason) {
      const why = node("p", p.reason + (p.expectedReturnAt ? " · " + date(p.expectedReturnAt) : ""));
      why.className = "place";
      hero.append(why);
    }
    const toolbar = node("div");
    toolbar.className = "hero-ctas";
    hero.append(toolbar);
    const panel = node("div");
    panel.className="ticket-summary";
    panel.setAttribute("role","status");
    card.append(hero,panel);
    const block = (title: string) => {
      const box = node("div");
      box.className = "block";
      box.append(node("h3", title));
      card.append(box);
      return box;
    };
    const values = (box: HTMLElement, pairs: [string, string | number | undefined | null][]) => {
      const dl = node("dl");
      dl.className = "values";
      for (const [k, v] of pairs) {
        if (v == null || v === "") continue;
        const f = node("div");
        f.append(node("dt", k), node("dd", String(v)));
        dl.append(f);
      }
      if (dl.children.length) box.append(dl);
    };
    const tech = block("Технічний стан");
    const m = p.measurements;
    values(tech, [
      [
        "Свіжість",
        { never: "Звітів ще немає", fresh: "Актуальні дані", stale: "Дані застаріли" }[p.freshness],
      ],
      [
        "Мережева доступність",
        { unknown: "Невідома", reachable: "Відповідає", unreachable: "Немає відповіді" }[p.reachability],
      ],
      ["Останнє опитування", date(p.observedAt)],
      ["Остання успішна відповідь", date(p.lastSuccessAt)],
    ]);
    if (m) {
      const detail = block("Останні показники");
      values(detail, [
        ["Модель", m.model],
        ["Стан пристрою", technical[m.printerState ?? ""]],
        ["Надруковані сторінки", m.pagesCompleted],
        ["Відбитки", m.impressionsCompleted],
        ["Ім’я пристрою", m.deviceName],
        ["Місце пристрою", m.location],
      ]);
      if (warning(p).length) {
        const alerts = node("div");
        alerts.className = "alerts";
        for (const w of warning(p)) {
          const a = node("span", reasons[w] ?? w);
          a.className = "warning" + (w.endsWith("-error") || ["media-empty","media-jam","toner-empty"].includes(w) ? " critical" : "");
          alerts.append(a);
        }
        detail.append(alerts);
      }
      if (m.supplies?.length) {
        const box = block("Витратні матеріали");
        for (const s of m.supplies) {
          const row = node("div");
          row.className = "supply";
          const pct =
            s.level !== undefined && s.level >= 0
              ? s.unit === "percent" && s.level <= 100
                ? s.level
                : s.maxCapacity && s.maxCapacity > 0 && s.level <= s.maxCapacity
                  ? Math.round((s.level * 100) / s.maxCapacity)
                  : undefined
              : undefined;
          const top = node("div");
          top.className = "supplytop";
          top.append(
            node("span", s.description ?? s.type ?? "Матеріал"),
            node(
              "b",
              pct !== undefined ? pct + " %" : [s.level ?? "Рівень невідомий", s.unit ?? ""].join(" ").trim(),
            ),
          );
          row.append(top);
          if (pct !== undefined) {
            const bar = node("div");
            bar.className = "meter " + (pct < 15 ? "warn" : "good");
            bar.setAttribute("role", "meter");
            bar.setAttribute("aria-label", s.description ?? "Рівень");
            bar.setAttribute("aria-valuenow", String(pct));
            bar.setAttribute("aria-valuemin", "0");
            bar.setAttribute("aria-valuemax", "100");
            const fill = node("i");
            fill.style.width = pct + "%";
            bar.append(fill);
            row.append(bar);
          }
          box.append(row);
        }
      }
    }
    const operation = block("Експлуатація");
    values(operation, [
      ["Ручний стан", states[p.administrativeState]],
      ["Очікуване повернення", p.expectedReturnAt && date(p.expectedReturnAt)],
      ["Причина", p.reason],
    ]);
    return card;
  }
  private updateAccess(p: Printer) {
    const slot = this.root.querySelector<HTMLElement>(".facts .hero-ctas");
    const detail = this.root.querySelector<HTMLElement>(".detail");
    if (!slot || !detail) return;
    const canReport = this.client.hasCapability("tasks", "tasks.prefill");
    const allowed = p.administrativeState === "in_service" && this.client.isFeatureVisible("printers.report-problem");
    const mode = !allowed ? "hidden" : canReport
      ? "ready"
      : this.client.can("tasks.view") && this.client.can("tasks.create")
        ? "unavailable"
        : "hidden";
    const another = this.counts?.id === p.id && (this.counts.value?.activeTickets ?? 0)>0;
    const key = p.id+":"+mode+":"+another;
    if (slot.dataset.mode !== key) {
      slot.dataset.mode = key;
      slot.replaceChildren();
      if (mode === "ready") {
        const b = node("button", another ? "Повідомити про іншу проблему" : "Повідомити про проблему");
        b.className = "primary";
        slot.append(b);
        b.onclick = async () => {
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
        };
      } else if (mode === "unavailable") slot.textContent = "Створення заявки тимчасово недоступне.";
    }
    const editor = detail.querySelector(".state-editor");
    if (this.client.can("printers.manage")) {
      if (!editor) this.stateEditor(detail, p);
      if (!detail.querySelector(".state-history")) this.history(detail,p.id);
    } else {
      editor?.remove();
      detail.querySelector(".state-history")?.remove();
      this.drafts.delete(p.id);
    }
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
      const previous = detail.querySelector<HTMLElement>(".facts");
      if (previous?.dataset.id === p.id) this.patchCard(previous, p);
      else detail.replaceChildren(this.card(p));
      this.updateAccess(p);
      this.renderCounts(id);
      await this.readCounts(id, generation);
    } catch (e) {
      if (generation === this.change) this.error(e);
    }
  }
  private async readCounts(id: string, generation: number) {
    let counts: Counts | null = null;
    if (this.client.hasCapability("tasks","tasks.active-summary")) {
      try { counts = await this.client.invoke<Counts>("active-summary",{id}); }
      catch { /* A failed lookup carries no evidence that the count is zero. */ }
    }
    if (generation !== this.change || !this.isConnected || this.selected !== id) return;
    this.counts = {id,value:counts};
    this.renderCounts(id);
    const row=this.latest.find(p=>p.id===id);
    if(row)this.updateAccess(row);
  }
  private renderCounts(id: string) {
    const area=this.root.querySelector<HTMLElement>(".ticket-summary");
    if(!area)return;
    const data=this.client.hasCapability("tasks","tasks.active-summary") && this.counts?.id===id ? this.counts.value : null;
    area.classList.toggle("active",!!data?.activeTickets);
    area.hidden=!!data && data.activeTickets===0;
    if(data?.activeTickets)area.replaceChildren(node("strong","Про пристрій уже повідомляли"),node("span",`Активні заявки: ${data.activeTickets} · Автори: ${data.uniqueAuthors}`));
    else area.replaceChildren(node("small",this.counts?.id===id?"Зведення активних заявок недоступне.":"Отримання зведення заявок…"));
  }
  private history(target: HTMLElement,id: string) {
    const box=node("details");box.className="state-history";
    const label=node("summary","Історія експлуатаційного стану");
    const list=node("ul");list.className="history";
    const more=node("button","Показати раніші зміни");more.hidden=true;
    const note=node("small");box.append(label,list,more,note);target.append(box);
    let next:number|null=null;
    const read=async (append:boolean)=>{
      const request=++this.logRequest;
      const cursor=append?next:null;
      more.disabled=true;
      try{
        const page=await this.client.invoke<LogPage>("history",{id,before:cursor});
        if(request!==this.logRequest || !box.isConnected || !this.client.can("printers.manage"))return;
        if(!append)list.replaceChildren();
        for(const item of page.items){
          const row=node("li");row.append(node("strong",states[item.state]),
            node("small",[date(item.changedAt),item.actor].join(" · ")));
          if(item.reason)row.append(node("span",item.reason));
          if(item.expectedReturnAt)row.append(node("small","Очікуване повернення · "+date(item.expectedReturnAt)));
          list.append(row);
        }
        next=page.next;more.hidden=next===null;
        note.textContent=list.children.length?"":"Змін експлуатаційного стану ще немає.";
      }catch(e){if(box.isConnected)note.textContent=e instanceof Error?e.message:"Історія тимчасово недоступна.";}
      finally{more.disabled=false;}
    };
    box.ontoggle=()=>{if(box.open)void read(false);};
    more.onclick=()=>void read(true);
    box.addEventListener("history-refresh",()=>{if(box.open)void read(false);});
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
        await this.refresh();
        let result=form.querySelector<HTMLOutputElement>("output");
        if(!result){result=node("output");result.setAttribute("role","status");result.style.color="var(--ac-good)";form.append(result);}
        result.textContent="Збережено";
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
    area.className = "state-editor";
    area.innerHTML =
      '<summary>Змінити експлуатаційний стан</summary><form><label>Новий стан<select name="state"></select></label><label>Причина / коментар<input name="reason" maxlength="500"></label><label>Очікуване повернення<input name="expected" type="datetime-local"></label><button>Зберегти стан</button></form>';
    const form = area.querySelector("form")!,
      select = form.querySelector("select")!;
    Object.entries(states).forEach(([v, label]) => select.add(new Option(label, v)));
    const draft = this.drafts.get(p.id);
    select.value = draft?.state ?? p.administrativeState;
    form.querySelector<HTMLInputElement>('[name="reason"]')!.value = draft?.reason ?? p.reason;
    const expected = form.querySelector<HTMLInputElement>('[name="expected"]')!;
    if (p.expectedReturnAt) {
      const t = new Date(p.expectedReturnAt);
      expected.value = new Date(t.getTime() - t.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
    }
    const stateChanged = () => {
      expected.disabled = select.value === "in_service";
      form.querySelector<HTMLInputElement>('[name="reason"]')!.required = !expected.disabled;
    };
    if (draft) expected.value = draft.expected;
    const remember = () =>
      this.drafts.set(p.id, {
        state: select.value,
        reason: form.querySelector<HTMLInputElement>('[name="reason"]')!.value,
        expected: expected.value,
      });
    form.addEventListener("input", remember);
    form.addEventListener("change", remember);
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
      this.drafts.delete(p.id);
    });
    target.append(area);
  }
}
customElements.define("ac-printers", PrintersPanel);
export {};
