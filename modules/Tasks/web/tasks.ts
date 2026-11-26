interface TicketRef { moduleId:string; entityType:string; entityId:string; displayName:string; subtitle?:string; typeName?:string }
interface Staff { username: string; displayName: string | null }
interface Profile { workplace: string | null; contact: string | null; notes: string | null }
interface Ticket {
  id: number; description: string; priority: string; status: string; author: string; authorName: string | null;
  profile: Profile | null; references: TicketRef[]; assignee: string | null; revision: number; createdAt: string; updatedAt: string;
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
const refDetails = (ref:TicketRef) => [ref.typeName || ref.entityType, ref.subtitle].filter(Boolean).join(" · ");
const sameRef = (a:TicketRef,b:TicketRef) => a.moduleId===b.moduleId && a.entityType===b.entityType && a.entityId===b.entityId;
const identity = ({moduleId,entityType,entityId}:TicketRef) => ({moduleId,entityType,entityId});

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
.primary{color:var(--ac-on-accent,white);background:var(--wine);border-color:var(--wine)}.primary:hover{background:color-mix(in srgb,var(--wine) 89%,var(--paper))}.plus::before{content:"＋";margin-right:5px}.back{font-size:1.15rem;padding:3px 8px;line-height:1.3}.tab,.back{border-color:transparent}.tab[aria-pressed=true]{background:var(--ac-soft,#f5e7ec);color:var(--wine)}
:focus-visible{outline:2px solid var(--wine);outline-offset:2px}.error{padding:8px 12px;color:var(--ac-error,var(--wine));border-inline-start:3px solid currentColor;margin-bottom:10px}
table{width:100%;border-collapse:collapse;table-layout:fixed;font-size:.9rem}th{text-align:left;color:var(--secondary);background:var(--wash);font-size:.75rem;letter-spacing:.02em;font-weight:650}th,td{padding:9px 11px}th.identity{width:47%}th.owner{width:18%}tr+tr,tbody>tr:first-child{border-top:1px solid var(--line)}tbody tr:hover{background:var(--wash)}.ticket{display:flex;gap:8px;align-items:baseline;text-align:left;max-width:100%;padding:0;background:transparent;border:0;font-size:.92rem;line-height:1.35}.ticket:hover{text-decoration:underline;background:transparent}.ticket-id{font-size:.78rem;color:var(--wine);white-space:nowrap}.ticket strong{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-weight:640}.meta{display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;margin-top:3px}.owner{overflow-wrap:anywhere}
.badge{display:inline-flex;align-items:center;gap:5px;white-space:nowrap;font-size:.77rem;font-weight:620}.symbol{font-size:1em;font-weight:800}.new,.in_progress,.completed{padding:3px 7px;border-radius:4px}
.new{color:light-dark(#315b83,#afd1fc);background:light-dark(#edf3fa,#2c3848)}.in_progress{color:light-dark(#795000,#f4cb79);background:light-dark(#fcf1d8,#463b26)}.completed{color:light-dark(#2c6652,#9ed9bc);background:light-dark(#e8f4ec,#293e35)}.high{color:light-dark(#962e49,#ffadc1)}.normal,.low{color:var(--secondary)}
.empty,.pages{padding:18px;color:var(--secondary)}.columns{display:grid;grid-template-columns:minmax(0,1.8fr) minmax(190px,.85fr);gap:12px}.prose{white-space:pre-wrap;overflow-wrap:anywhere;line-height:1.5}dl{display:grid;gap:3px}dt{font-size:.76rem}dd{overflow-wrap:anywhere;margin-bottom:7px;font-size:.91rem}dd:last-child{margin-bottom:0}
.edit-row,.picker{display:flex;align-items:end;flex-wrap:wrap;gap:9px}.edit-row label,.picker label{flex:1 1 130px}.comment-box{border-top:1px solid var(--line);padding-top:11px;gap:7px}.draft{color:var(--wine)}
.timeline{list-style:none;padding-left:2px;display:grid}.event{position:relative;margin-left:4px;padding:0 0 16px 17px;border-left:1px solid var(--line);display:grid;gap:3px}.event::before{content:"";position:absolute;top:6px;left:-4px;width:7px;height:7px;background:var(--secondary);border:1px solid var(--paper);border-radius:50%}.event.comment::before{background:var(--wine)}.event:last-child{padding-bottom:0;border-left-color:transparent}.event strong{font-size:.87rem}.event.comment p{background:var(--wash);border-radius:5px;padding:8px 10px;margin-top:3px}
.return-head{display:flex;align-items:center;gap:8px}
.priority-set{display:flex;flex-wrap:wrap;gap:5px;margin:0;padding:0;border:0}.priority-set legend{padding:0 0 5px;color:var(--secondary);font-size:.79rem;font-weight:650}
.priority-set label{display:inline-flex;align-items:center;border:1px solid var(--line);border-radius:5px;padding:7px 10px;cursor:pointer;color:var(--secondary)}
.priority-set label:has(:checked){background:var(--ac-soft);color:var(--wine);outline:1px solid var(--wine);border-color:var(--wine)}
.priority-set input{accent-color:var(--wine);width:auto;margin:0 4px 0 0}.priority-set label:focus-within{outline:2px solid var(--wine);outline-offset:2px}
.mention-area{position:relative}.suggest{display:grid;max-height:205px;overflow:auto;border:1px solid var(--line);border-radius:6px;background:var(--paper);margin-top:4px}
.suggest [role=option]{display:grid;gap:2px;padding:6px 9px;cursor:pointer}.suggest [aria-selected=true]{background:var(--ac-soft);box-shadow:inset 3px 0 var(--wine)}
.suggest small{font-size:.76rem}.suggest strong{font-size:.86rem}.suggest .empty{padding:8px}
.chips{display:flex;flex-wrap:wrap;gap:5px}.chip{display:inline-flex;align-items:center;gap:5px;background:var(--wash);padding:4px 7px;border-radius:5px;font-size:.83rem;border:1px solid var(--line)}.chip button{padding:0 4px;border:0;background:transparent}
.success{color:var(--ac-good,#286246)}.success:empty,.chips:empty{display:none}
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
  private createDraft:{description:string;priority:string;references:TicketRef[]}={description:"",priority:"normal",references:[]};
  private edits=new Map<number,EditDraft>();

  private accessState="";
  private refreshView:()=>void=()=>this.list();
  private reload:()=>Promise<void>=async()=>{};
  refresh() { return this.reload(); }
  private rights() { return [this.client.can("tasks.create"),this.client.can("tasks.manage")].join(","); }
  private readonly accessChanged=()=>{const state=this.rights();if(state!==this.accessState){this.accessState=state;this.refreshView();}else void this.reload().catch(e=>this.report(e));};
  connectedCallback() {
    this.accessState=this.rights();this.addEventListener("admincore-access",this.accessChanged);
    this.message.setAttribute("role","alert");
    this.shadow.replaceChildren(el("style",styles),this.message,this.body);
    const context=this.client.context as {view?:string;references?:TicketRef[]}|null;
    if(context?.view==="create" && this.client.can("tasks.create")) {
      this.createDraft.references=context.references??[]; this.form();
    } else this.list();
  }
  disconnectedCallback() { this.removeEventListener("admincore-access",this.accessChanged); ++this.generation; }
  private start() { this.message.textContent=""; this.body.replaceChildren(); this.reload=async()=>{}; return ++this.generation; }
  private report(e:unknown) { this.message.textContent=e instanceof Error?e.message:String(e); }
  private action(title:string, execute:()=>void|Promise<void>, cls="") {
    const b=el("button",title,cls); b.type="button";
    b.onclick=async()=>{ const page=this.generation; b.disabled=true;
      try { this.message.textContent=""; await execute(); } catch(e) { if(page===this.generation)this.report(e); }
      finally { b.disabled=false; }
    }; return b;
  }
  private back() { const b=this.action("←",()=>this.list(),"back"); b.title="До списку"; b.setAttribute("aria-label","До списку"); return b; }

  private list() {
    this.refreshView=()=>this.list();
    const generation=this.start(), options=this.filters;
    const heading=group("head",el("h2","Список заявок"));
    if(this.client.can("tasks.create"))
      heading.append(this.action((this.createDraft.description||this.createDraft.references.length||this.createDraft.priority!=="normal")?"Продовжити чернетку":"Нова заявка",()=>this.form(),"primary plus"));
    const query=el("input"); query.type="search"; query.maxLength=160; query.value=options.query;
    query.placeholder="Номер, опис або ім’я";
    const status=select({"":"Усі статуси",...statuses},options.status);
    const priority=select({"":"Усі пріоритети",...priorities},options.priority);
    const filters=group("filters",field("Пошук",query),field("Статус",status),field("Пріоритет",priority));
    const tabs=group("scope");
    const count=el("small","","count"); count.setAttribute("aria-live","polite");
    const tools=group("tools",tabs,count);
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
    this.reload=()=>load();
    setScope();
    status.onchange=priority.onchange=()=>void load();
    query.oninput=()=>{ clearTimeout(delay); ++request; delay=setTimeout(()=>{if(current())void load();},220); };
    query.onkeydown=e=>{if(e.key==="Enter"){e.preventDefault();void load();}};
    void load();
  }

  private form() {
    this.refreshView=()=>this.client.can("tasks.create")?this.form():this.list();
    const page=this.start(), draft=this.createDraft;
    const editor=el("textarea"); editor.rows=5; editor.maxLength=8000; editor.value=draft.description;
    const help=el("small","Введіть @ в описі, щоб додати посилання на об’єкт.");
    help.id="mention-help"; editor.setAttribute("aria-describedby",help.id);
    const picker=el("div","","suggest"); picker.id="task-matches"; picker.hidden=true;
    picker.setAttribute("role","listbox");picker.setAttribute("aria-label","Доступні об’єкти");
    editor.setAttribute("aria-controls",picker.id);editor.setAttribute("aria-autocomplete","list");
    const chips=group("chips"), hint=el("small","","draft");hint.setAttribute("aria-live","polite");
    let matches:TicketRef[]=[], cursor=0, serial=0, pending:ReturnType<typeof setTimeout>|undefined;
    let active:{start:number;end:number;query:string}|null=null;
    const sync=()=>{
      draft.description=editor.value;
      hint.textContent=draft.description||draft.references.length||draft.priority!=="normal"?"Чернетка у відкритому модулі":"";
    };
    const drawChips=()=>{
      chips.replaceChildren();
      for(const ref of draft.references){
        const remove=this.action("×",()=>{draft.references=draft.references.filter(r=>!sameRef(r,ref));drawChips();sync();editor.focus();});
        remove.setAttribute("aria-label","Вилучити посилання "+ref.displayName);
        const item=group("chip",el("span",ref.displayName),remove);item.title=refDetails(ref);chips.append(item);
      }
      sync();
    };
    const close=()=>{
      clearTimeout(pending); ++serial; active=null; matches=[]; picker.hidden=true;
      editor.removeAttribute("aria-activedescendant"); picker.replaceChildren();
    };
    const token=()=>{
      if(editor.selectionStart!==editor.selectionEnd)return null;
      const end=editor.selectionStart, found=/(?:^|[\s(])@([^@\r\n]{0,100})$/u.exec(editor.value.slice(0,end));
      return found?{start:end-found[1].length-1,end,query:found[1]}:null;
    };
    const choose=(ref:TicketRef)=>{
      const typed=token();
      if(!active||!typed||typed.start!==active.start||typed.end!==active.end||typed.query!==active.query)return;
      if(!draft.references.some(r=>sameRef(r,ref))){
        if(draft.references.length>=12){this.report("Можна додати до 12 посилань.");return;}
        draft.references.push(ref);
      }
      editor.setRangeText(ref.displayName+" ",typed.start,typed.end,"end");
      close();drawChips();editor.focus();
    };
    const paint=()=>{
      Array.from(picker.children).forEach((node,i)=>node.setAttribute("aria-selected",String(i===cursor)));
      const selected=picker.children.item(cursor) as HTMLElement|null;
      if(selected){editor.setAttribute("aria-activedescendant",selected.id);picker.scrollTop=Math.max(0,selected.offsetTop-picker.offsetTop-picker.clientHeight/2);}
    };
    const search=async(force=false)=>{
      const typed=token();
      if(!typed){close();return;}
      if(!force&&active?.query===typed.query&&active?.start===typed.start&&active.end===typed.end)return;
      close();active=typed;
      const seq=serial;picker.hidden=false;picker.append(el("small","Пошук…","empty"));
      try{
        const result=await this.client.invoke<TicketRef[]>("references",{query:typed.query.trim()});
        if(page!==this.generation||seq!==serial)return;
        matches=result;cursor=0;picker.replaceChildren();
        for(const [i,ref] of result.entries()){
          const option=group("",el("strong",ref.displayName),el("small",refDetails(ref)));
          option.id="task-ref-"+i;option.setAttribute("role","option");
          option.onmousedown=e=>e.preventDefault();option.onclick=()=>choose(ref);picker.append(option);
        }
        if(matches.length)paint();else picker.append(el("small","Доступних збігів немає.","empty"));
      }catch(e){if(page===this.generation&&seq===serial){close();this.report(e);}}
    };
    const schedule=()=>{
      clearTimeout(pending);
      const t=token();if(!t){close();return;}
      if(active&&(active.start!==t.start||active.end!==t.end||active.query!==t.query))close();
      pending=setTimeout(()=>{if(page===this.generation&&this.shadow.activeElement===editor)void search();},140);
    };
    editor.oninput=()=>{sync();schedule();};editor.onclick=schedule;editor.onblur=close;
    editor.onkeyup=e=>{if(["ArrowLeft","ArrowRight","Home","End"].includes(e.key))schedule();};
    editor.onkeydown=e=>{
      if(e.isComposing)return;
      if(!picker.hidden&&e.key==="Escape"){e.preventDefault();close();return;}
      if(!matches.length)return;
      if(e.key==="ArrowDown"||e.key==="ArrowUp"){e.preventDefault();cursor=(cursor+(e.key==="ArrowDown"?1:-1)+matches.length)%matches.length;paint();}
      else if(e.key==="Enter"){e.preventDefault();choose(matches[cursor]);}
    };
    this.reload=async()=>{if(this.shadow.activeElement===editor&&token())await search(true);else close();};
    const levels=el("fieldset","","priority-set");levels.append(el("legend","Пріоритет"));
    for(const [value,title] of Object.entries(priorities)){
      const choice=el("input");choice.type="radio";choice.name="priority";choice.value=value;choice.checked=value===draft.priority;
      choice.onchange=()=>{if(choice.checked){draft.priority=value;sync();}};
      const label=el("label");label.append(choice,badge(value,priorities));choice.setAttribute("aria-label",title);levels.append(label);
    }
    drawChips();
    const submit=this.action("Створити заявку",async()=>{
      sync();if(!draft.description.trim()){editor.focus();throw new Error("Введіть опис заявки.");}
      const made=await this.client.invoke<{id:number}>("create",{description:draft.description,priority:draft.priority,references:draft.references.map(identity)});
      this.createDraft={description:"",priority:"normal",references:[]};
      if(page===this.generation)await this.detail(made.id);
    },"primary");
    const form=group("surface form",group("mention-area",field("Опис заявки",editor),help,picker),chips,levels,group("submit",submit,hint));
    this.body.append(group("return-head",this.back(),el("h2","Нова заявка")),form);editor.focus();
  }

  private async detail(id:number) {
    this.refreshView=()=>void this.detail(id);
    const page=this.start(), heading=el("h2","Заявка #"+id);
    this.body.append(group("return-head",this.back(),heading));
    const msg=el("small","","success");msg.setAttribute("role","status");
    const draft=this.edits.get(id)??{comment:""};this.edits.set(id,draft);
    const description=el("p","","prose"),tokens=group("tokens"),refs=group("chips");
    const author=section("Учасники"),info=section("Відомості"),timeline=el("ol","","timeline");
    const main=group("column",section("Опис заявки",tokens,description,refs));
    const side=group("column",author,info),events=section("Історія заявки",timeline);
    let ticket:Ticket|undefined, revision=0, pending=0, writing=false;
    const canManage=this.client.can("tasks.manage");
    const status=select(statuses,"new"),who=el("select"),comment=el("textarea");
    comment.rows=2;comment.maxLength=4000;comment.value=draft.comment;
    const note=el("small","","draft");
    const sync=()=>{
      if(!ticket)return;
      draft.status=status.value===ticket.status?undefined:status.value;
      draft.assignee=who.value===(ticket.assignee??"")?undefined:who.value;
      draft.comment=comment.value;
      note.textContent=draft.status!==undefined||draft.assignee!==undefined||draft.comment?"Є незбережені зміни":"";
    };
    status.onchange=who.onchange=comment.oninput=sync;
    const save=async(kind:"update"|"comment")=>{
      if(writing||!ticket)return;
      const s=status.value,a=who.value,body=comment.value;
      if(kind==="comment"&&!body.trim()){comment.focus();throw new Error("Введіть коментар.");}
      writing=true;
      try{
        await this.client.invoke(kind,kind==="update"?{id,revision,status:s,assignee:a||null}:{id,revision,text:body});
        if(kind==="update"){
          if(status.value===s)delete draft.status;
          if(who.value===a)delete draft.assignee;
        }else if(comment.value===body){comment.value="";draft.comment="";}
        if(page===this.generation){msg.textContent=kind==="update"?"Зміни збережено.":"Коментар додано.";await load();}
      }finally{writing=false;}
    };
    if(canManage){
      const update=this.action("Зберегти зміни",()=>save("update"),"primary");
      const send=this.action("Додати коментар",()=>save("comment"));
      main.append(section("Обробка заявки",group("edit-row",field("Новий статус",status),field("Призначити",who),update),
        group("comment-box",field("Коментар",comment),group("submit",send,note,msg))));
    }
    main.append(events);
    const columns=group("columns",main,side);
    const eventIds=new Set<number>();
    const load=async()=>{
      const seq=++pending;
      const [data,staff]=await Promise.all([this.client.invoke<Detail>("get",{id}),
        canManage?this.client.invoke<Staff[]>("staff"):Promise.resolve([])]);
      if(page!==this.generation||seq!==pending)return;
      const t=data.ticket,first=!ticket,old=ticket;ticket=t;revision=t.revision;
      if(first||old?.status!==t.status||old.priority!==t.priority)tokens.replaceChildren(badge(t.status,statuses),badge(t.priority,priorities));
      if(first){
        description.textContent=t.description;
        for(const ref of t.references){const chip=el("span",ref.displayName+" · "+refDetails(ref),"chip");refs.append(chip);}
      }
      if(first||old?.assignee!==t.assignee){
        author.replaceChildren(el("h3","Учасники"),facts(["Автор",t.authorName?t.authorName+" ("+t.author+")":t.author],
          ["Відповідальний",t.assignee||"Не призначено"],["Робоче місце",t.profile?.workplace],["Контакт",t.profile?.contact],["Примітки",t.profile?.notes]));
      }
      if(first||old?.updatedAt!==t.updatedAt)info.replaceChildren(el("h3","Відомості"),facts(["Створено",time(t.createdAt)],["Оновлено",time(t.updatedAt)]));
      for(const e of data.history){
        if(eventIds.has(e.id))continue;
        eventIds.add(e.id);
        const node=el("li","","event "+e.kind);
        const title=e.kind==="created"?"Створено заявку":e.kind==="comment"?"Коментар":e.kind==="status"?
          "Статус · "+statuses[e.before!]+" → "+statuses[e.after!]:"Відповідальний · "+(e.before||"Не призначено")+" → "+(e.after||"Не призначено");
        node.append(el("strong",title),el("small",(e.actorName||e.actor)+" · "+time(e.at)));
        if(e.kind==="comment")node.append(el("p",e.after??"","prose"));timeline.prepend(node);
      }
      if(canManage){
        const options:Record<string,string>=Object.create(null);options[""]="Не призначено";
        for(const s of staff)options[s.username]=s.displayName?s.displayName+" ("+s.username+")":s.username;
        if(t.assignee&&!options[t.assignee])options[t.assignee]=t.assignee;
        const signature=JSON.stringify(options);
        if(who.dataset.choices!==signature){who.replaceChildren(...Object.entries(options).map(([v,n])=>new Option(n,v)));who.dataset.choices=signature;}
        status.value=draft.status??t.status;who.value=draft.assignee??t.assignee??"";sync();
      }
      if(first)this.body.append(columns);
    };
    this.reload=load;
    try{await load();}catch(e){if(page===this.generation)this.report(e);}
  }
}
customElements.define("ac-tasks",TasksPanel);
export {};
