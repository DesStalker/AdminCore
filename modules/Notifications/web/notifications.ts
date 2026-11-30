export {};

interface Entry {
  id: string; source: string; kind: string; objectId: string; title: string; personal: boolean;
  importance: string; occurredAt: string; read: boolean;
}
interface Page {items: Entry[]; unread: number; total: number}
interface Category {source: string; kind: string; title: string; enabled: boolean}
interface Preferences {windowsMode: string; categories: Category[]}
// Mounted surfaces notify each other within this shell session. Nothing is retained after logout.
const changes = new EventTarget();
const dateFormat = new Intl.DateTimeFormat("uk-UA", {day:"numeric", month:"short", hour:"2-digit", minute:"2-digit"});
const filters = [["all","Усі"],["unread","Непрочитані"],["personal","Персональні"],["critical","Критичні"]];
const modes = [["all","Усі"],["personal-critical","Персональні та критичні"],["personal","Лише персональні"],["critical","Лише критичні"],["off","Вимкнено"]];

function el<T extends keyof HTMLElementTagNameMap>(tag: T, text = "", cls = "") {
  const node = document.createElement(tag);
  node.textContent = text;
  if (cls) node.className = cls;
  return node;
}
function button(text: string, run: () => void, cls = "") {
  const btn = el("button", text, cls);
  btn.type = "button";
  btn.onclick = run;
  return btn;
}
const css = `
:host {display:block;color:var(--ac-text);font:inherit;min-width:0}
* {box-sizing:border-box}
button,select,input{font:inherit}
button,select{color:var(--ac-text);background:var(--ac-panel);border:1px solid var(--ac-border);border-radius:7px}
button{cursor:pointer;min-height:34px;padding:5px 10px}
button:hover,select:hover{background:var(--ac-wash)}
button:disabled{opacity:.55;cursor:default}
:focus-visible{outline:2px solid var(--ac-accent);outline-offset:2px}
[hidden]{display:none!important}
.wrap {max-width:900px;border:1px solid var(--ac-border);border-radius:var(--ac-radius);background:var(--ac-panel);overflow:hidden}
:host([compact]) .wrap,:host([preferences]) .wrap {max-width:100%;border:0;border-radius:0}
.tools,.pages,.links,.summary {display:flex;align-items:center;flex-wrap:wrap;gap:8px;padding:10px 14px}
.summary{justify-content:space-between;font-size:13px;color:var(--ac-muted)}
.tools {padding-top:0;gap:4px}
.tools button {border:1px solid transparent;background:transparent;border-radius:20px;padding:3px 9px;min-height:29px;font-size:12px}
.tools button[aria-pressed=true]{color:var(--ac-accent);border-color:var(--ac-accent);background:var(--ac-soft)}
.quiet {border:0;color:var(--ac-accent);font-size:13px;font-weight:600;background:transparent}
.items {border-top:1px solid var(--ac-border)}
.row {display:flex;align-items:center;gap:10px;padding:10px 14px}
.row+.row {border-top:1px solid var(--ac-border)}
.row:hover {background:var(--ac-wash)}
.dot {width:7px;height:7px;border-radius:50%;flex:none;background:var(--ac-border)}
.unread .dot {background:var(--ac-accent)}
.entry {background:transparent;text-align:start;flex:1;min-width:0;border:0;padding:3px}
.entry:hover {background:transparent}
.name {display:block;font-weight:570;overflow-wrap:anywhere}
.unread .name {font-weight:690}
.meta {display:flex;gap:4px 8px;align-items:center;flex-wrap:wrap;font-size:12px;color:var(--ac-muted);margin-top:3px}
.tag {color:var(--ac-accent);font-weight:600}
.critical {color:var(--ac-error)}
.mark {border:0;border-radius:6px;color:var(--ac-muted);background:transparent;font-size:16px;line-height:1;min-width:33px}
.pages,.links {justify-content:space-between;border-top:1px solid var(--ac-border)}
.pages span,.hint,.empty {color:var(--ac-muted);font-size:13px}
.empty {margin:0;padding:24px 15px;text-align:center}
.error {margin:0 0 8px;color:var(--ac-error);font-size:13px}
.error:not(:empty) {padding:8px 14px}
.error:empty,.success:empty {display:none}
.prefs {display:grid;gap:12px}
.prefs .setting {display:flex;justify-content:space-between;align-items:center;gap:12px;flex-wrap:wrap}
select {max-width:100%;padding:7px}
.hint {display:block;margin:4px 0 0}
fieldset {padding:0;border:0;margin:0;min-width:0}
legend {font-weight:650;font-size:14px;margin:0 0 5px;padding:0}
.choice {display:flex;align-items:center;gap:9px;padding:5px 0;cursor:pointer}
input {width:16px;height:16px;accent-color:var(--ac-accent)}
.actions{display:flex;gap:10px;align-items:center}
.primary{color:var(--ac-on-accent);background:var(--ac-accent);border-color:var(--ac-accent)}
.primary:hover{background:var(--ac-accent)}
.success{color:var(--ac-good);font-size:13px}
`;

class NotificationCenter extends HTMLElement implements AdminCoreModuleElement {
  client!: AdminCoreModuleClient;
  private readonly root = this.attachShadow({mode:"open"});
  private readonly wrap = el("div","","wrap");
  private readonly alert = el("p","","error");
  private dead?: AbortController;
  private timer = 0;
  private sequence = 0;
  private trigger = false;
  private compact = false;
  private prefs = false;
  private filter = "all";
  private offset = 0;
  private signature = "";
  private items = el("div","","items");
  private tools = el("div","","tools");
  private summary = el("span");
  private pages = el("div","","pages");
  private markAll = button("Прочитати всі", () => void this.mutate("read-all"), "quiet");

  connectedCallback() {
    const {extensionId, surface} = this.client.context as {extensionId: string; surface: string};
    this.dead = new AbortController();
    const {signal} = this.dead;
    this.client.signal?.addEventListener("abort", () => this.disconnectedCallback(), {signal,once:true});
    this.trigger = surface === "trigger";
    this.prefs = extensionId === "notifications.settings";
    this.compact = extensionId === "notifications.bell";
    this.toggleAttribute("compact",this.compact);
    this.toggleAttribute("preferences",this.prefs);
    this.addEventListener("admincore-access", () => {
      this.signature = "";
      if (this.trigger) this.client.setBadge?.(0);
      else { this.items.replaceChildren(); this.summary.textContent=""; this.markAll.hidden=true; this.pages.hidden=true; }
      void this.refresh();
    }, {signal});
    if (this.trigger) {
      changes.addEventListener("mutated", () => void this.refresh(), {signal});
      changes.addEventListener("badge", event => {
        // A panel has just received a current count; ignore any older in-flight toolbar response.
        this.sequence++;
        this.client.setBadge?.((event as CustomEvent<number>).detail);
      }, {signal});
      const tick = async () => {
        await this.refresh();
        if (signal.aborted) return;
        changes.dispatchEvent(new Event("tick"));
        this.timer = window.setTimeout(tick, 10000);
      };
      void tick();
      return;
    }
    const style = el("style",css);
    this.alert.setAttribute("role","alert");
    this.root.replaceChildren(style,this.alert,this.wrap);
    if (this.prefs) { void this.refresh(); return; }
    this.drawList();
    for (const event of ["tick","mutated"]) changes.addEventListener(event, () => void this.refresh(), {signal});
    void this.refresh();
  }
  disconnectedCallback() {
    this.dead?.abort();
    this.sequence++;
    clearTimeout(this.timer);
    this.signature="";
    this.wrap.replaceChildren(); this.root.replaceChildren();
  }
  private alive() { return this.isConnected && !this.dead?.signal.aborted; }
  private fail(error: unknown) {
    if (this.alive()) this.alert.textContent = error instanceof Error ? error.message : "Не вдалося оновити дані.";
  }
  private go(id: string) {
    void this.client.openExtension?.(id).catch(e => this.fail(e));
  }
  private drawList() {
    const summary = el("div","","summary");
    this.summary.textContent="Завантаження…";
    this.markAll.hidden=true;
    summary.append(this.summary,this.markAll);
    this.tools.setAttribute("aria-label","Фільтр сповіщень");
    this.tools.setAttribute("role","group");
    this.tools.replaceChildren();
    for (const [value,label] of filters) {
      const b = button(label, () => {
        if (this.filter === value) return;
        this.filter=value; this.offset=0; void this.refresh();
      });
      b.dataset.value=value;
      b.setAttribute("aria-pressed",String(this.filter === value));
      this.tools.append(b);
    }
    const links = el("footer","","links");
    if (this.compact) links.append(button("Уся історія", () => this.go("notifications.history"), "quiet"));
    links.append(button("Налаштування", () => this.go("notifications.settings"), "quiet"));
    this.pages.hidden=true;
    this.wrap.replaceChildren(summary,this.tools,this.items,this.pages,links);
  }
  async refresh(): Promise<void> {
    const seq=++this.sequence;
    try {
      if (this.prefs && !this.trigger) {
        const data=await this.client.invoke<Preferences>("settings");
        if (this.alive() && seq===this.sequence) { this.alert.textContent=""; this.drawPreferences(data); }
        return;
      }
      const limit=this.trigger ? 0 : this.compact ? 5 : 20;
      const page=await this.client.invoke<Page>("list",{filter:this.filter,offset:this.offset,limit});
      if (!this.alive() || seq!==this.sequence) return;
      this.alert.textContent="";
      if (this.trigger) { this.client.setBadge?.(page.unread); return; }
      changes.dispatchEvent(new CustomEvent("badge", {detail:page.unread}));
      if (!page.items.length && page.total && this.offset) {
        this.offset = Math.floor((page.total-1)/limit)*limit;
        await this.refresh(); return;
      }
      const key=JSON.stringify([this.filter,this.offset,page]);
      if (key===this.signature) return;
      this.signature=key;
      this.present(page);
    } catch (e) {
      if (seq!==this.sequence || !this.alive()) return;
      this.fail(e);
      this.signature="";
      this.items.replaceChildren(); this.summary.textContent=""; this.markAll.hidden=true; this.pages.hidden=true;
      if (this.trigger) this.client.setBadge?.(0);
    }
  }
  private present(page: Page) {
    const focus=(this.root.activeElement as HTMLElement | null)?.dataset.focus;
    this.summary.textContent="Непрочитані · " + page.unread;
    this.markAll.hidden=page.unread===0;
    for (const b of this.tools.querySelectorAll("button")) b.setAttribute("aria-pressed", String(this.filter===b.dataset.value));
    this.items.replaceChildren();
    for (const item of page.items) {
      const row=el("article","","row" + (item.read ? "" : " unread"));
      const link=button("", () => void this.openItem(item.id), "entry");
      link.dataset.focus="open-"+item.id;
      const meta=el("span","","meta");
      const date=el("time",dateFormat.format(new Date(item.occurredAt)));
      date.dateTime=item.occurredAt;
      const source=this.client.moduleName?.(item.source) ?? item.source;
      meta.append(el("span",source + " · " + item.objectId),date);
      if (item.personal) meta.append(el("span","Персональне","tag"));
      if (item.importance==="critical") meta.append(el("span","Критичне","tag critical"));
      if (!item.personal && item.importance!=="critical") meta.append(el("span","Інформаційне"));
      link.append(el("span",item.title,"name"),meta);
      link.setAttribute("aria-label", (item.read ? "" : "Непрочитане. ") + item.title + ". Відкрити " + source + " · " + item.objectId);
      row.append(el("span","","dot"),link);
      if (!item.read) {
        const read=button("✓",() => void this.mutate("read",{id:item.id}),"mark");
        read.title="Позначити прочитаним"; read.setAttribute("aria-label",read.title + " · "+item.title);
        read.dataset.focus="mark-"+item.id; row.append(read);
      }
      this.items.append(row);
    }
    if (!page.items.length) this.items.append(el("p",this.filter==="all" ? "Сповіщень поки немає." : "У цій категорії немає сповіщень.","empty"));
    this.pages.replaceChildren(); this.pages.hidden=this.compact || page.total<=20;
    if (!this.pages.hidden) {
      const prev=button("Назад",()=>{this.offset=Math.max(0,this.offset-20); void this.refresh();});
      const next=button("Далі",()=>{this.offset+=20; void this.refresh();});
      prev.disabled=this.offset===0; next.disabled=this.offset+page.items.length>=page.total;
      this.pages.append(prev,el("span",(this.offset+1)+"–"+(this.offset+page.items.length)+" з "+page.total),next);
    }
    if (focus) Array.from(this.items.querySelectorAll<HTMLButtonElement>("button")).find(x=>x.dataset.focus===focus)?.focus({preventScroll:true});
  }
  private async mutate(action: string, input: unknown={}) {
    try {
      await this.client.invoke(action,input);
      if (this.alive()) changes.dispatchEvent(new Event("mutated"));
    } catch(e) { this.fail(e); }
  }
  private async openItem(id: string) {
    try {
      const target=await this.client.invoke<{moduleId:string;context:unknown}>("open",{id});
      if (!this.alive()) return;
      changes.dispatchEvent(new Event("mutated"));
      await this.client.navigate(target.moduleId,target.context);
    } catch(e) { this.fail(e); }
  }
  private drawPreferences(data: Preferences) {
    const form=el("form","","prefs");
    const label=el("label","","setting"), info=el("span","Системні сповіщення Windows");
    info.append(el("span","Поки AdminCore Desktop запущено або згорнуто.","hint"));
    const mode=el("select");
    mode.setAttribute("aria-label","Режим системних сповіщень Windows");
    for (const [value,text] of modes) {const option=el("option",text);option.value=value;mode.append(option);}
    mode.value=data.windowsMode;
    label.append(info,mode); form.append(label);
    const groups=new Map<string,HTMLFieldSetElement>();
    const choices=data.categories.map(category=>{
      let group=groups.get(category.source);
      if (!group) {
        group=el("fieldset");
        group.append(el("legend",this.client.moduleName?.(category.source) ?? category.source));
        groups.set(category.source,group); form.append(group);
      }
      const row=el("label","","choice"), check=el("input");
      check.type="checkbox"; check.checked=category.enabled;
      row.append(check,document.createTextNode(category.title));group.append(row);
      return {category,check};
    });
    if (!choices.length) form.append(el("span","Зараз немає доступних категорій модулів.","hint"));
    const actions=el("div","","actions");
    const save=el("button","Зберегти","primary");
    save.type="submit"; save.disabled=true;
    const status=el("span","","success");status.setAttribute("role","status");
    actions.append(save,status);form.append(actions);
    const dirty=() => mode.value!==data.windowsMode || choices.some(x=>x.check.checked!==x.category.enabled);
    form.onchange=()=>{ save.disabled=!dirty();status.textContent=""; };
    form.onsubmit=async e=>{
      e.preventDefault(); if(save.disabled) return;
      save.disabled=true;mode.disabled=true;choices.forEach(x=>x.check.disabled=true);
      try {
        await this.client.invoke("save-settings",{windowsMode:mode.value,categories:choices.map(({category,check})=>({source:category.source,kind:category.kind,enabled:check.checked}))});
        if (!this.alive() || !form.isConnected) return;
        data.windowsMode=mode.value;
        for (const x of choices) x.category.enabled=x.check.checked;
        this.alert.textContent=""; status.textContent="Збережено";
      } catch(e) {this.fail(e);}
      finally {mode.disabled=false;choices.forEach(x=>x.check.disabled=false);save.disabled=!dirty();}
    };
    this.wrap.replaceChildren(form);
  }
}
customElements.define("ac-notifications",NotificationCenter);
