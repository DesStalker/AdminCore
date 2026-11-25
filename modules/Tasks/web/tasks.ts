interface Printer { id: string; name: string; location: string }
interface Staff { username: string; displayName: string | null }
interface Profile { workplace: string | null; contact: string | null; notes: string | null }
interface Ticket {
  id: number; description: string; priority: string; status: string; author: string; authorName: string | null;
  profile: Profile | null; printer: Printer | null; assignee: string | null; revision: number; createdAt: string; updatedAt: string;
}
interface Change { id: number; kind: string; actor: string; actorName: string | null; before: string | null; after: string | null; at: string }
interface Detail { ticket: Ticket; history: Change[] }
interface Page { items: Ticket[]; nextBeforeId: number | null }
interface EditDraft { status?: string; assignee?: string; comment: string }

const statuses: Record<string,string> = {new:"Нова", in_progress:"У роботі", completed:"Завершена"};
const priorities: Record<string,string> = {low:"Низький", normal:"Звичайний", high:"Високий"};
const symbols: Record<string,string> = {new:"●",in_progress:"◐",completed:"✓",high:"↑",normal:"=",low:"↓"};
const date = new Intl.DateTimeFormat("uk-UA",{day:"numeric",month:"short",hour:"2-digit",minute:"2-digit"});
const time = (stamp:string) => date.format(new Date(stamp));
const printerName = (p:Printer) => [p.name,p.location].filter(Boolean).join(" · ");

function el<K extends keyof HTMLElementTagNameMap>(tag:K, text="", cls=""): HTMLElementTagNameMap[K] {
  const node = document.createElement(tag); node.textContent = text; node.className = cls; return node;
}
function group(cls:string,...children:HTMLElement[]) { const node=el("div","",cls); node.append(...children); return node; }
function field(title:string, control:HTMLElement) { const node=el("label"); node.append(el("span",title),control); return node; }
function select(values:Record<string,string>, chosen:string) {
  const node=el("select"); for(const [value,name] of Object.entries(values)) node.add(new Option(name,value));
  node.value=chosen; return node;
}
function badge(key:string, values:Record<string,string>) {
  const node=el("span","","badge "+key), icon=el("span",symbols[key]??"•","symbol");
  icon.setAttribute("aria-hidden","true"); node.append(icon,document.createTextNode(values[key]??key)); return node;
}
function facts(...entries:[string,string|null|undefined][]) {
  const node=el("dl"); for(const [name,value] of entries) if(value) node.append(el("dt",name),el("dd",value)); return node;
}
function section(title:string,...children:HTMLElement[]) {
  const node=el("section","","surface"); node.append(el("h3",title),...children); return node;
}
const styles = `
:host{display:block;container-type:inline-size;color:var(--ac-text,#25232a);font:inherit;--line:var(--ac-border,#dedbd8);--paper:var(--ac-panel,#fff);--secondary:var(--ac-muted,#625e66);--wash:var(--ac-bg,#f6f5f2);--wine:var(--ac-accent,#852441)}
*{box-sizing:border-box} [hidden],.error:empty,.matches:empty,.selection:empty,.pages:empty,.draft:empty{display:none!important}
.body,.column,.form,.comment-box{display:grid;align-content:start;gap:12px;min-width:0}h2,h3,p,ol,dl,dd{margin:0}h2{font-size:clamp(1.55rem,3.7cqi,1.85rem);line-height:1.2;letter-spacing:-.035em}h3{font-size:1rem;letter-spacing:-.015em}small,.muted,dt{color:var(--secondary)}small{font-size:.8rem}time,.ticket-id,.count{font-variant-numeric:tabular-nums}
.head,.actions,.tokens,.submit,.scope,.tools,.matches,.selection{display:flex;gap:8px;align-items:center;flex-wrap:wrap}.head{justify-content:space-between;margin-bottom:2px}
.surface,.queue,.filters{background:var(--paper);border:1px solid var(--line);border-radius:9px}.surface{padding:18px;display:grid;gap:13px;align-content:start}.filters{padding:12px 14px;display:grid;grid-template-columns:minmax(140px,1.8fr) repeat(2,minmax(105px,1fr));gap:12px}.tools{padding:9px 13px;border-bottom:1px solid var(--line)}.scope{gap:2px}.count{margin-left:auto}
label{display:grid;gap:4px;min-width:0}label>span{font-size:.78rem;font-weight:650;color:var(--secondary)}
input,select,textarea,button{font:inherit;color:inherit}input,select,textarea{border:1px solid var(--line);border-radius:5px;background:var(--paper);padding:7px 9px;min-width:0;max-width:100%;width:100%}textarea{resize:vertical;line-height:1.5}
button{border:1px solid var(--line);border-radius:5px;background:var(--paper);padding:7px 11px;font-size:.87rem;font-weight:600;cursor:pointer}button:hover{background:var(--ac-soft,#f6edf0)}button:disabled{opacity:.65;cursor:wait}
.primary{color:var(--ac-on-accent,white);background:var(--wine);border-color:var(--wine)}.primary:hover{background:color-mix(in srgb,var(--wine) 89%,var(--paper))}.plus::before{content:"＋";margin-right:5px}.back::before{content:"←";margin-right:5px}.tab,.back{border-color:transparent}.tab[aria-pressed=true]{background:var(--ac-soft,#f5e7ec);color:var(--wine)}
:focus-visible{outline:2px solid var(--wine);outline-offset:2px}.error{padding:8px 12px;color:var(--ac-error,var(--wine));border-inline-start:3px solid currentColor;margin-bottom:10px}
table{width:100%;border-collapse:collapse;table-layout:fixed;font-size:.9rem}th{text-align:left;color:var(--secondary);background:var(--wash);font-size:.75rem;letter-spacing:.02em;font-weight:650}th,td{padding:9px 11px}th.identity{width:47%}th.owner{width:18%}tr+tr,tbody>tr:first-child{border-top:1px solid var(--line)}tbody tr:hover{background:var(--wash)}.ticket{display:flex;gap:8px;align-items:baseline;text-align:left;max-width:100%;padding:0;background:transparent;border:0;font-size:.92rem;line-height:1.35}.ticket:hover{text-decoration:underline;background:transparent}.ticket-id{font-size:.78rem;color:var(--wine);white-space:nowrap}.ticket strong{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-weight:640}.meta{display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;margin-top:3px}.owner{overflow-wrap:anywhere}
.badge{display:inline-flex;align-items:center;gap:5px;white-space:nowrap;font-size:.77rem;font-weight:620}.symbol{font-size:1em;font-weight:800}.new,.in_progress,.completed{padding:3px 7px;border-radius:4px}
.new{color:light-dark(#315b83,#afd1fc);background:light-dark(#edf3fa,#2c3848)}.in_progress{color:light-dark(#795000,#f4cb79);background:light-dark(#fcf1d8,#463b26)}.completed{color:light-dark(#2c6652,#9ed9bc);background:light-dark(#e8f4ec,#293e35)}.high{color:light-dark(#962e49,#ffadc1)}.normal,.low{color:var(--secondary)}
.empty,.pages{padding:18px;color:var(--secondary)}.columns{display:grid;grid-template-columns:minmax(0,1.8fr) minmax(190px,.85fr);gap:12px}.prose{white-space:pre-wrap;overflow-wrap:anywhere;line-height:1.5}dl{display:grid;gap:3px}dt{font-size:.76rem}dd{overflow-wrap:anywhere;margin-bottom:7px;font-size:.91rem}dd:last-child{margin-bottom:0}
.edit-row,.picker{display:flex;align-items:end;flex-wrap:wrap;gap:9px}.edit-row label,.picker label{flex:1 1 130px}.comment-box{border-top:1px solid var(--line);padding-top:11px;gap:7px}.draft{color:var(--wine)}
.timeline{list-style:none;padding-left:2px;display:grid}.event{position:relative;margin-left:4px;padding:0 0 16px 17px;border-left:1px solid var(--line);display:grid;gap:3px}.event::before{content:"";position:absolute;top:6px;left:-4px;width:7px;height:7px;background:var(--secondary);border:1px solid var(--paper);border-radius:50%}.event.comment::before{background:var(--wine)}.event:last-child{padding-bottom:0;border-left-color:transparent}.event strong{font-size:.87rem}.event.comment p{background:var(--wash);border-radius:5px;padding:8px 10px;margin-top:3px}
@container(max-width:750px){.owner{display:none}th.identity{width:52%}.columns{grid-template-columns:minmax(0,1.6fr) minmax(155px,.8fr)}.surface{padding:13px}}
@container(max-width:550px){.columns{display:flex;flex-direction:column}.filters{grid-template-columns:1fr 1fr;gap:8px}.filters label:first-child{grid-column:1/-1}.tools{padding:7px;gap:4px}.tab,button{padding:6px 8px}table,tbody{display:block}thead{display:none}tbody tr{display:grid;grid-template-columns:auto 1fr;gap:6px 14px;padding:9px 10px}tbody td{padding:0}.identity{grid-column:1/-1}.surface{padding:12px}.head{align-items:start}.edit-row label{flex:1 1 115px}}
`;

class TasksPanel extends HTMLElement implements AdminCoreModuleElement {
  client!: AdminCoreModuleClient;
  private readonly shadow=this.attachShadow({mode:"open"});
  private readonly body=el("div","","body");
  private readonly message=el("p","","error");
  private generation=0;
  private filters={status:"", priority:"", query:"", mine:false};
  private createDraft:{description:string;priority:string;printer?:Printer}={description:"",priority:"normal"};
  private edits=new Map<number,EditDraft>();

  private accessState="";
  private refreshView:()=>void=()=>this.list();
  private rights() { return [this.client.can("tasks.create"),this.client.can("tasks.manage"),this.client.hasCapability("printers","printers.search")].join(","); }
  private readonly accessChanged=()=>{const state=this.rights();if(state!==this.accessState){this.accessState=state;this.refreshView();}};
  connectedCallback() {
    this.accessState=this.rights();this.addEventListener("admincore-access",this.accessChanged);
    this.message.setAttribute("role","alert");
    this.shadow.replaceChildren(el("style",styles),this.message,this.body);
    const context=this.client.context as {view?:string;printer?:Printer}|null;
    if(context?.view==="create" && this.client.can("tasks.create")) {
      this.createDraft.printer=context.printer; this.form();
    } else this.list();
  }
  disconnectedCallback() { this.removeEventListener("admincore-access",this.accessChanged); ++this.generation; }
  private start() { this.message.textContent=""; this.body.replaceChildren(); return ++this.generation; }
  private report(e:unknown) { this.message.textContent=e instanceof Error?e.message:String(e); }
  private action(title:string, execute:()=>void|Promise<void>, cls="") {
    const b=el("button",title,cls); b.type="button";
    b.onclick=async()=>{ const page=this.generation; b.disabled=true;
      try { this.message.textContent=""; await execute(); } catch(e) { if(page===this.generation)this.report(e); }
      finally { b.disabled=false; }
    }; return b;
  }
  private back() { return this.action("До списку",()=>this.list(),"back"); }

  private list() {
    this.refreshView=()=>this.list();
    const generation=this.start(), options=this.filters;
    const heading=group("head",el("h2","Список заявок"));
    if(this.client.can("tasks.create"))
      heading.append(this.action((this.createDraft.description||this.createDraft.printer||this.createDraft.priority!=="normal")?"Продовжити чернетку":"Нова заявка",()=>this.form(),"primary plus"));
    const query=el("input"); query.type="search"; query.maxLength=160; query.value=options.query;
    query.placeholder="Номер, опис або ім’я";
    const status=select({"":"Усі статуси",...statuses},options.status);
    const priority=select({"":"Усі пріоритети",...priorities},options.priority);
    const filters=group("filters",field("Пошук",query),field("Статус",status),field("Пріоритет",priority));
    const tabs=group("scope");
    const count=el("small","","count"); count.setAttribute("aria-live","polite");
    const tools=group("tools",tabs,count,this.action("Оновити",()=>load()));
    const table=el("table"), header=table.createTHead().insertRow(), rows=table.createTBody();
    table.setAttribute("aria-label","Черга заявок");
    for(const [title,cls] of [["Заявка","identity"],["Статус",""],["Пріоритет",""],["Відповідальний","owner"]]) {
      const th=el("th",title,cls); th.scope="col"; header.append(th);
    }
    const empty=el("p","","empty"); empty.hidden=true;
    const pages=group("pages");
    const queue=group("queue",tools,table,empty,pages);
    this.body.append(heading,filters,queue);
    let request=0, total=0, delay:ReturnType<typeof setTimeout>|undefined;
    const current=()=>generation===this.generation;
    const load=async(beforeId:number|null=null)=>{
      clearTimeout(delay);
      const seq=++request;
      options.query=query.value.trim(); options.status=status.value; options.priority=priority.value;
      table.setAttribute("aria-busy","true");
      try {
        const data=await this.client.invoke<Page>("list",{...options,beforeId});
        if(!current()||seq!==request)return;
        if(beforeId===null) { rows.replaceChildren(); total=0; }
        for(const t of data.items) {
          const tr=rows.insertRow(), identity=tr.insertCell(), summary=this.action("",()=>this.detail(t.id),"ticket");
          const id=el("span","#"+t.id,"ticket-id"), subject=el("strong",t.description.replace(/\s+/g," ").trim());
          summary.setAttribute("aria-label","#"+t.id+" · "+t.description.slice(0,100));
          summary.append(id,subject); identity.className="identity";
          identity.append(summary,el("small",[t.authorName||t.author,time(t.updatedAt)].join(" · "),"meta"));
          tr.insertCell().append(badge(t.status,statuses)); tr.insertCell().append(badge(t.priority,priorities));
          tr.insertCell().append(el("span",t.assignee||"Не призначено",t.assignee?"":"muted")); tr.lastElementChild!.className="owner";
        }
        total+=data.items.length; count.textContent="Показано: "+total; empty.hidden=!!total;
        empty.textContent=options.query||options.status||options.priority?"За цими умовами заявок немає.":"Заявок немає.";
        pages.replaceChildren(); if(data.nextBeforeId)pages.append(this.action("Ще заявки",()=>load(data.nextBeforeId)));
      } catch(e) { if(current()&&seq===request)this.report(e); }
      finally { if(current()&&seq===request)table.removeAttribute("aria-busy"); }
    };
    const setScope=()=>{
      tabs.replaceChildren();
      if(this.client.can("tasks.manage")) for(const [label,mine] of [["Усі заявки",false],["Лише мої",true]] as const) {
        const b=this.action(label,async()=>{options.mine=mine;setScope();await load();},"tab");
        b.setAttribute("aria-pressed",String(options.mine===mine)); tabs.append(b);
      } else tabs.append(el("strong","Мої заявки"));
    };
    setScope();
    status.onchange=priority.onchange=()=>void load();
    query.oninput=()=>{ clearTimeout(delay); ++request; delay=setTimeout(()=>{if(current())void load();},220); };
    query.onkeydown=e=>{if(e.key==="Enter"){e.preventDefault();void load();}};
    void load();
  }

  private form() {
    this.refreshView=()=>this.client.can("tasks.create")?this.form():this.list();
    const generation=this.start(), d=this.createDraft;
    const description=el("textarea"); description.maxLength=8000;description.value=d.description;description.rows=5;
    const priority=select(priorities,d.priority), query=el("input"), results=group("matches"), selected=group("selection");
    query.type="search";query.maxLength=100;query.placeholder="Назва або розташування";
    const note=el("small","","draft"); note.setAttribute("aria-live","polite");
    const sync=()=>{d.description=description.value;d.priority=priority.value;
      note.textContent=d.description||d.printer||d.priority!=="normal"?"Чернетка у відкритому модулі":"";};
    description.oninput=priority.onchange=sync;
    const show=()=>{
      selected.replaceChildren(); sync();
      if(d.printer)selected.append(el("strong",printerName(d.printer)),this.action("Від’єднати принтер",()=>{delete d.printer;show();}));
    };
    show();
    const search=this.action("Пошук принтера",async()=>{
      try {
        const matches=await this.client.invoke<Printer[]>("printers",{query:query.value});
        if(generation!==this.generation)return;
        results.replaceChildren();
        if(!matches.length)results.append(el("small","Принтерів не знайдено."));
        for(const p of matches) results.append(this.action(printerName(p),()=>{d.printer=p;show();results.replaceChildren();}));
      } catch { throw new Error("Пошук принтерів недоступний. Заявку можна створити без принтера."); }
    });
    query.onkeydown=e=>{if(e.key==="Enter"){e.preventDefault();search.click();}};
    const create=this.action("Створити заявку",async()=>{
      sync(); if(!d.description.trim()){description.focus();throw new Error("Введіть опис заявки.");}
      content.inert=true;
      try {
        const made=await this.client.invoke<{id:number}>("create",{description:d.description,priority:d.priority,printerId:d.printer?.id??null});
        this.createDraft={description:"",priority:"normal"}; if(generation===this.generation)await this.detail(made.id);
      } finally {content.inert=false;}
    },"primary");
    const content=group("surface form",field("Опис заявки",description),field("Пріоритет",priority));
    content.append(selected);
    if(this.client.hasCapability("printers","printers.search"))content.append(group("picker",field("Принтер (необов’язково)",query),search),results);
    else content.append(el("small","Пошук принтерів недоступний. Заявку можна створити без принтера."));
    content.append(group("submit",create,note));
    this.body.append(group("head",el("h2","Нова заявка"),this.back()),content);
    description.focus();
  }

  private async detail(id:number) {
    this.refreshView=()=>void this.detail(id);
    const generation=this.start();
    const head=group("head",el("h2","Заявка #"+id),group("actions",this.action("Оновити картку",()=>this.detail(id)),this.back()));
    this.body.append(head);
    try {
      const {ticket:t,history}=await this.client.invoke<Detail>("get",{id});
      if(generation!==this.generation)return;
      const body=group("columns"), main=group("column"), side=group("column");
      const text=el("p",t.description,"prose");
      main.append(section("Опис заявки",group("tokens",badge(t.status,statuses),badge(t.priority,priorities)),text));
      const author=t.authorName?t.authorName+" ("+t.author+")":t.author;
      side.append(section("Учасники",facts(["Автор",author],["Відповідальний",t.assignee||"Не призначено"],
        ["Робоче місце",t.profile?.workplace],["Контакт",t.profile?.contact],["Примітки",t.profile?.notes])));
      side.append(section("Відомості",facts(["Створено",time(t.createdAt)],["Оновлено",time(t.updatedAt)],["Принтер",t.printer?printerName(t.printer):null])));
      const timeline=el("ol","","timeline");
      for(const event of [...history].reverse()){
        const entry=el("li","","event "+event.kind);
        const title=event.kind==="created"?"Створено заявку":event.kind==="comment"?"Коментар":
          event.kind==="status"?"Статус · "+statuses[event.before!]+" → "+statuses[event.after!]:
          "Відповідальний · "+(event.before||"Не призначено")+" → "+(event.after||"Не призначено");
        entry.append(el("strong",title),el("small",(event.actorName||event.actor)+" · "+time(event.at)));
        if(event.kind==="comment")entry.append(el("p",event.after??"","prose"));
        timeline.append(entry);
      }
      const activity=section("Історія заявки",timeline);
      main.append(activity);body.append(main,side);this.body.append(body);
      if(!this.client.can("tasks.manage"))return;
      const staff=await this.client.invoke<Staff[]>("staff"); if(generation!==this.generation)return;
      const draft=this.edits.get(id)??{comment:""};this.edits.set(id,draft);
      const choices:Record<string,string>=Object.create(null);choices[""]="Не призначено";
      for(const s of staff)choices[s.username]=s.displayName?s.displayName+" ("+s.username+")":s.username;
      if(t.assignee && !choices[t.assignee])choices[t.assignee]=t.assignee;
      const stat=select(statuses,draft.status??t.status), who=select(choices,draft.assignee??t.assignee??"");
      const comment=el("textarea");comment.maxLength=4000;comment.rows=2;comment.value=draft.comment;
      const work=section("Обробка заявки"), note=el("small","","draft"); note.setAttribute("aria-live","polite");
      const sync=()=>{
        draft.status=stat.value===t.status?undefined:stat.value;
        draft.assignee=who.value===(t.assignee??"")?undefined:who.value; draft.comment=comment.value;
        note.textContent=draft.status!==undefined||draft.assignee!==undefined||draft.comment?"Є незбережені зміни":"";
      };
      stat.onchange=who.onchange=comment.oninput=sync;sync();
      const save=this.action("Зберегти зміни",async()=>{
        work.inert=true;
        try { await this.client.invoke("update",{id,revision:t.revision,status:stat.value,assignee:who.value||null});
          delete draft.status;delete draft.assignee;if(generation===this.generation)await this.detail(id);
        } finally {work.inert=false;}
      },"primary");
      const send=this.action("Додати коментар",async()=>{
        if(!comment.value.trim()){comment.focus();throw new Error("Введіть коментар.");}
        work.inert=true;
        try { await this.client.invoke("comment",{id,revision:t.revision,text:comment.value});draft.comment="";
          if(generation===this.generation)await this.detail(id);
        } finally {work.inert=false;}
      });
      work.append(group("edit-row",field("Новий статус",stat),field("Призначити",who),save),
        group("comment-box",field("Коментар",comment),group("submit",send,note)));
      main.insertBefore(work,activity);
    } catch(e){if(generation===this.generation)this.report(e);}
  }
}
customElements.define("ac-tasks",TasksPanel);
export {};
