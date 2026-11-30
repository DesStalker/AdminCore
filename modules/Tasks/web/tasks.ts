/// <reference path="./inline-editor.ts" />
interface RefKey {moduleId:string;entityType:string;entityId:string}
interface TicketRef extends RefKey { displayName:string; subtitle?:string; typeName?:string;icon?:string }
interface Category { moduleId:string; entityType:string; displayName:string; categoryName?:string; icon?:string }
interface ReferenceMenu { categories:Category[]; items:TicketRef[] }
interface Staff { username: string; displayName: string | null }
interface AssignmentPolicy { mode:"manual"|"fixed"; assignee:string|null; revision:number; staff:Staff[] }
interface Profile { workplace: string | null; contact: string | null; notes: string | null }
interface Ticket {
  id: number; description: string; priority: string; status: string; author: string; authorName: string | null;
  profile: Profile | null; references: TicketRef[]; mentions?: MentionOffset[]; assignee: string | null; revision: number; createdAt: string; updatedAt: string;
}
interface Change { id: number; kind: string; actor: string; actorName: string | null; before: string | null; after: string | null; at: string }
interface Detail { ticket: Ticket; history: Change[] }
interface Page { items: Ticket[]; nextBeforeId: number | null }
interface EditDraft { status?: string; priority?: string; assignee?: string; comment: string }

const statuses: Record<string,string> = {new:"Нова", in_progress:"У роботі", completed:"Завершена"};
const priorities: Record<string,string> = {low:"Низький", normal:"Звичайний", high:"Високий"};
const symbols: Record<string,string> = {new:"●",in_progress:"◐",completed:"✓",high:"↑",normal:"=",low:"↓"};
const date = new Intl.DateTimeFormat("uk-UA",{day:"numeric",month:"short",hour:"2-digit",minute:"2-digit"});
const time = (stamp:string) => date.format(new Date(stamp));
const refDetails = (ref:TicketRef) => [ref.typeName || ref.entityType, ref.subtitle].filter(Boolean).join(" · ");
const sameRef = (a:RefKey,b:RefKey) => a.moduleId===b.moduleId && a.entityType===b.entityType && a.entityId===b.entityId;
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
function assigneeField(select: HTMLSelectElement) {
  select.className = "staff-select";
  select.setAttribute("aria-label", "Відповідальний");
  if (CSS.supports("appearance", "base-select"))
    return { field: field("Відповідальний", select), redraw: () => {} };

  // Older native pickers cannot wrap options. Use a disclosure with native radios on those engines.
  const details = el("details", "", "staff-fallback");
  const summary = el("summary");
  const choices = el("fieldset");
  choices.append(el("legend", "Відповідальний"));
  details.append(summary, choices);
  function showSelected() {
    summary.textContent = select.selectedOptions[0]?.text ?? "Не призначено";
    summary.setAttribute("aria-label", "Відповідальний · " + summary.textContent);
  }
  function redraw() {
    showSelected();
    if (choices.dataset.version !== select.dataset.choices) {
      choices.replaceChildren(el("legend", "Відповідальний"));
      for (const option of select.options) {
        const radio = el("input");
        radio.type = "radio";
        radio.name = "task-assignee";
        radio.value = option.value;
        radio.onchange = () => {
          select.value = radio.value;
          showSelected();
          select.dispatchEvent(new Event("change"));
        };
        radio.onclick = e => { if (e.detail) { details.open = false; summary.focus(); } };
        const row = el("label");
        row.append(radio, el("span", option.text));
        choices.append(row);
      }
      choices.dataset.version = select.dataset.choices;
    }
    for (const radio of choices.querySelectorAll("input")) radio.checked = radio.value === select.value;
  }
  details.onkeydown = e => {
    if (details.open && (e.key === "Escape" || (e.key === "Enter" && e.target instanceof HTMLInputElement))) {
      e.preventDefault();
      details.open = false;
      summary.focus();
    }
  };
  return {field: group("staff-field", el("span","Відповідальний"), details), redraw};
}
function badge(key:string, values:Record<string,string>) {
  const node=el("span","","badge "+key), icon=el("span",symbols[key]??"•","symbol");
  icon.setAttribute("aria-hidden","true"); node.append(icon,document.createTextNode(values[key]??key)); return node;
}
function choiceGroup(title:string, name:string, options:Record<string,string>, initial:string, changed:()=>void) {
  const box=el("fieldset","","choice-group");box.append(el("legend",title));
  const controls:HTMLInputElement[]=[];
  for(const [value,caption] of Object.entries(options)){
    const label=el("label","","choice "+value),radio=el("input");radio.type="radio";radio.name=name;
    radio.value=value;radio.checked=value===initial;radio.setAttribute("aria-label",caption);radio.onchange=changed;
    const icon=el("b",symbols[value]);icon.setAttribute("aria-hidden","true");
    label.append(radio,icon,document.createTextNode(caption));controls.push(radio);box.append(label);
  }
  return {box,get value(){return controls.find(c=>c.checked)?.value??initial;},
    set value(v:string){for(const c of controls)c.checked=c.value===v;}};
}
function categoryIcon(icon:string|undefined) {
  const paths:Record<string,string>={
    printer:"M5 9V3h14v6 M6 17H3V9h18v8h-3 M6 14h12v7H6z M16 12h2",
    building:"M3 21h18 M6 21V3h12v18 M9 7h1 M14 7h1 M9 11h1 M14 11h1 M10 21v-5h4v5",
    computer:"M3 4h18v13H3z M8 21h8 M12 17v4",software:"M3 4h18v16H3z M3 9h18",
    module:"M3 5h7l2 3h9v12H3z"};
  const ns="http://www.w3.org/2000/svg",svg=document.createElementNS(ns,"svg"),path=document.createElementNS(ns,"path");
  svg.setAttribute("viewBox","0 0 24 24");svg.setAttribute("aria-hidden","true");
  path.setAttribute("d",paths[icon??""]??paths.module);svg.append(path);return svg;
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
.staff-select, .staff-select::picker(select){appearance:base-select}
.staff-select{white-space:normal;overflow-wrap:anywhere;align-items:center;gap:8px}
.staff-select::picker(select){width:anchor-size(width);max-width:calc(100vw - 24px);max-height:45vh;overflow:auto;background:var(--paper);color:inherit;border:1px solid var(--line);border-radius:6px}
.staff-select option{white-space:normal;overflow-wrap:anywhere;padding:7px 9px}
.staff-select option:is(:focus,:hover){background:var(--ac-soft);color:inherit}
.staff-field{flex:1 1 130px;min-width:0}.staff-field>span{font-size:.78rem;font-weight:650;color:var(--secondary)}
.staff-fallback{margin-top:4px;border:1px solid var(--line);border-radius:5px;padding:7px 9px}
.staff-fallback summary,.staff-fallback label span{overflow-wrap:anywhere}
.staff-fallback summary,.staff-fallback label{cursor:pointer}
.staff-fallback fieldset{margin:7px 0 0;padding:0;max-height:40vh;overflow:auto;min-width:0;border:0}
.staff-fallback legend{position:absolute;clip-path:inset(50%);width:1px;height:1px;overflow:hidden}
.staff-fallback label{display:flex;align-items:start;gap:7px;padding:6px 0}.staff-fallback input{flex:none;width:auto}
.timeline{list-style:none;padding-left:2px;display:grid}.event{position:relative;margin-left:4px;padding:0 0 16px 17px;border-left:1px solid var(--line);display:grid;gap:3px}.event::before{content:"";position:absolute;top:6px;left:-4px;width:7px;height:7px;background:var(--secondary);border:1px solid var(--paper);border-radius:50%}.event.comment::before{background:var(--wine)}.event:last-child{padding-bottom:0;border-left-color:transparent}.event strong{font-size:.87rem}.event.comment p{background:var(--wash);border-radius:5px;padding:8px 10px;margin-top:3px}
.return-head{display:flex;align-items:center;gap:8px}
.draft-badge{position:relative;padding:3px 7px;border-radius:4px;color:light-dark(#795000,#f4cb79);background:light-dark(#fcf1d8,#463b26);font-size:.77rem;font-weight:650}
.draft-badge:is(:hover,:focus-visible)::after{content:attr(aria-description);position:absolute;z-index:3;top:calc(100% + 5px);inset-inline-end:0;width:min(220px,60vw);padding:8px 11px;border:1px solid var(--line);border-radius:5px;background:var(--paper);color:var(--ink);font-size:.78rem;font-weight:400;box-shadow:0 2px 8px #0002}
.choice-group{border:0;margin:0;padding:0;display:flex;flex-wrap:wrap;gap:6px}.choice-group legend{font-size:.79rem;font-weight:650;color:var(--secondary);padding:0 0 5px}
.choice{position:relative;display:inline-flex;align-items:center;justify-content:center;gap:6px;min-height:34px;padding:5px 10px;border:1px solid color-mix(in srgb,currentColor 36%,var(--paper));border-radius:6px;cursor:pointer;font-size:.85rem;background:var(--paper);white-space:nowrap}.choice input{position:absolute;opacity:0;width:100%;height:100%;inset:0;margin:0;cursor:pointer}.choice:has(:checked){background:color-mix(in srgb,currentColor 12%,var(--paper));box-shadow:inset 0 0 0 1px currentColor;border-color:currentColor;font-weight:700}.choice:has(:checked)::after{content:"✓";font-size:.72rem}.choice:has(:focus-visible){outline:2px solid var(--wine);outline-offset:3px}.choice:hover{background:color-mix(in srgb,currentColor 8%,var(--paper))}
.low{color:light-dark(#2d6c45,#9bdab0)}.normal{color:light-dark(#79500b,#f1c778)}.filters .primary{align-self:end;justify-self:start;min-height:35px}.filters:has(.primary){grid-template-columns:minmax(145px,1.5fr) repeat(2,minmax(80px,1fr)) auto}
.mention-area{position:relative}.suggest{position:absolute;z-index:4;width:min(330px,100%);max-height:215px;overflow:auto;overscroll-behavior:contain;border:1px solid var(--line);border-radius:8px;background:var(--paper);box-shadow:0 5px 20px #19131b25;padding:4px}
.suggest [role=option],.suggest .breadcrumb{display:flex;align-items:center;gap:8px;margin:0;width:100%;padding:5px 7px;border:0;border-radius:4px;cursor:pointer;text-align:left}.suggest [aria-selected=true]{background:var(--ac-soft);box-shadow:inset 3px 0 var(--wine)}.suggest [role=option]:hover{background:var(--wash)}.suggest svg,.mention-token svg{width:19px;height:19px;flex:none;fill:none;stroke:currentColor;stroke-width:1.7;stroke-linejoin:round;stroke-linecap:round;color:var(--wine)}.suggest .reference-label{display:grid;min-width:0}.suggest small{font-size:.73rem}.suggest strong{font-size:.84rem}.suggest .empty,.suggest .group-title{display:block;padding:5px 8px}.suggest .group-title{font-size:.68rem;font-weight:650;color:var(--secondary)}
@container(max-width:650px){.filters:has(.primary){grid-template-columns:1fr 1fr}}.edit-choices{display:grid;gap:11px}
.chips{display:flex;flex-wrap:wrap;gap:5px}.chip{display:inline-flex;align-items:center;gap:5px;background:var(--wash);padding:4px 7px;border-radius:5px;font-size:.83rem;border:1px solid var(--line)}.chip button{padding:0 4px;border:0;background:transparent}
.success{color:var(--ac-good,#286246)}.success:empty,.chips:empty{display:none}
@container(max-width:750px){.owner{display:none}th.identity{width:52%}.columns{grid-template-columns:minmax(0,1.6fr) minmax(155px,.8fr)}.surface{padding:13px}}
@container(max-width:550px){.columns{display:flex;flex-direction:column}.filters{grid-template-columns:1fr 1fr;gap:8px}.filters label:first-child{grid-column:1/-1}.tools{padding:7px;gap:4px}.tab,button{padding:6px 8px}table,tbody{display:block}thead{display:none}tbody tr{display:grid;grid-template-columns:auto 1fr;gap:6px 14px;padding:9px 10px}tbody td{padding:0}.identity{grid-column:1/-1}.surface{padding:12px}.head{align-items:start}.edit-row{display:grid;grid-template-columns:minmax(0,1fr)}.edit-row>button{justify-self:start}}

.mention-editor{min-height:8.2em;max-height:45vh;overflow:auto;white-space:pre-wrap;overflow-wrap:anywhere;padding:10px 12px;line-height:1.85;border:1px solid var(--line);border-radius:6px;background:var(--paper);color:inherit;cursor:text;caret-color:var(--wine)}
.mention-editor:focus{border-color:var(--wine);outline:2px solid color-mix(in srgb,var(--wine) 19%,transparent);outline-offset:1px}
.mention-caption{font-size:.78rem;font-weight:650;color:var(--secondary);margin-bottom:4px}
.mention-token{display:inline;border:1px solid color-mix(in srgb,var(--wine) 27%,var(--line));border-radius:5px;background:var(--ac-soft,#f5e7ec);color:var(--wine);font-size:.94em;font-weight:600;padding:1px 5px;box-decoration-break:clone;-webkit-box-decoration-break:clone}
.mention-token svg{width:.97em;height:.97em;vertical-align:-.11em;margin-inline-end:4px}.mention-editor .mention-token{cursor:pointer}.mention-editor .mention-token:hover{border-color:var(--wine)}
.chip svg{width:1em;height:1em;flex:none;fill:none;stroke:currentColor;stroke-width:1.7;stroke-linejoin:round;stroke-linecap:round;color:var(--secondary)}
`;

class TasksPanel extends HTMLElement implements AdminCoreModuleElement {
  client!: AdminCoreModuleClient;
  private readonly shadow=this.attachShadow({mode:"open"});
  private readonly body=el("div","","body");
  private readonly message=el("p","","error");
  private generation=0;
  private filters={status:"", priority:"", query:"", scope:"all"};
  private createDraft:MentionDraft & {priority:string}={runs:[],priority:"normal"};
  private edits=new Map<number,EditDraft>();
  private get hasCreateDraft() {
    return this.createDraft.priority!=="normal" || this.createDraft.runs.some(run=>typeof run!=="string" || run.length>0);
  }
  private updateDraftState() {
    const dirty=this.hasCreateDraft || [...this.edits.values()].some(draft=>
      draft.status!==undefined||draft.priority!==undefined||draft.assignee!==undefined||draft.comment.length>0);
    this.dispatchEvent(new CustomEvent("admincore-draft",{detail:{dirty},bubbles:true,composed:true}));
  }

  private accessState="";
  private refreshView:()=>void=()=>this.list();
  private reload:()=>Promise<void>=async()=>{};
  refresh() { return this.reload(); }
  private rights() { return [this.client.can("tasks.create"),this.client.can("tasks.manage"),this.client.isFeatureVisible("tasks.create-entry"),this.client.isFeatureVisible("tasks.authored-filter")].join(","); }
  private readonly accessChanged=()=>{const state=this.rights();if(state!==this.accessState){this.accessState=state;this.refreshView();}else void this.reload().catch(e=>this.report(e));};
  connectedCallback() {
    if(typeof this.client.isFeatureVisible!=="function"){
      const message=el("p","Оновіть сторінку, щоб відкрити нову версію Task Manager.");message.setAttribute("role","status");
      this.shadow.replaceChildren(message);return;
    }
    this.accessState=this.rights();this.addEventListener("admincore-access",this.accessChanged);
    this.message.setAttribute("role","alert");
    this.shadow.replaceChildren(el("style",styles),this.message,this.body);
    const context=this.client.context as {view?:string;references?:TicketRef[];objectId?:string}|null;
    if(context?.view==="create" && this.client.can("tasks.create")) {
      this.createDraft.runs=(context.references??[]).flatMap((ref,i):MentionRun[]=>i?[" ",ref]:[ref]); this.form();
    } else if(context?.objectId!==undefined) {
      const id=Number(context.objectId);
      if(Number.isSafeInteger(id)&&id>0)void this.detail(id);
      else {this.list();this.report("Некоректне посилання на заявку.");}
    } else this.list();
  }
  disconnectedCallback() { this.removeEventListener("admincore-access",this.accessChanged); ++this.generation; }
  private start() { this.message.textContent=""; this.body.replaceChildren(); this.reload=async()=>{}; this.updateDraftState(); return ++this.generation; }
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
    if(this.client.can("tasks.manage"))heading.append(this.action("Правила призначення",()=>this.assignmentSettings()));
    const query=el("input"); query.type="search"; query.maxLength=160; query.value=options.query;
    query.placeholder="Номер, опис або ім’я";
    const status=select({"":"Усі статуси",...statuses},options.status);
    const priority=select({"":"Усі пріоритети",...priorities},options.priority);
    const filters=group("filters",field("Пошук",query),field("Статус",status),field("Пріоритет",priority));
    if(this.client.can("tasks.create")&&this.client.isFeatureVisible("tasks.create-entry"))
      filters.append(this.action(this.hasCreateDraft?"Продовжити чернетку":"Нова заявка",()=>this.form(),"primary plus"));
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
      if(this.client.can("tasks.manage")) {
        const scopes:Record<string,string>={all:"Усі доступні",assigned:"Призначені мені",unassigned:"Непризначені"};
        if(this.client.isFeatureVisible("tasks.authored-filter"))scopes.authored="Створені мною";
        if(!(options.scope in scopes))options.scope="all";
        for(const [value,title] of Object.entries(scopes)){
          const b=this.action(title,async()=>{options.scope=value;setScope();await load();},"tab");
          b.setAttribute("aria-pressed",String(options.scope===value));tabs.append(b);
        }
      } else {options.scope="all";tabs.append(el("strong","Мої заявки"));}
    };
    this.reload=()=>load();
    setScope();
    status.onchange=priority.onchange=()=>void load();
    query.oninput=()=>{ clearTimeout(delay); ++request; delay=setTimeout(()=>{if(current())void load();},220); };
    query.onkeydown=e=>{if(e.key==="Enter"){e.preventDefault();void load();}};
    void load();
  }

  private async assignmentSettings() {
    const page=this.start();
    this.refreshView=()=>{if(!this.client.can("tasks.manage"))this.list();};
    this.body.append(group("return-head",this.back(),el("h2","Правила призначення")));
    try {
      const policy=await this.client.invoke<AssignmentPolicy>("assignment-settings");
      if(page!==this.generation)return;
      const mode=select({manual:"Вручну",fixed:"Постійному відповідальному"},policy.mode);
      const names:Record<string,string>=Object.create(null);
      names[""]="Оберіть працівника";
      for(const user of policy.staff)names[user.username]=user.displayName?user.displayName+" ("+user.username+")":user.username;
      if(policy.assignee&&!names[policy.assignee])names[policy.assignee]=policy.assignee+" · недоступний";
      const who=select(names,policy.assignee??"");
      who.dataset.choices=JSON.stringify(names);
      const picker=assigneeField(who);
      picker.redraw();
      const status=el("small");status.setAttribute("role","status");
      const save=this.action("Зберегти",async()=>{
        const current=await this.client.invoke<AssignmentPolicy>("set-assignment",{
          mode:mode.value,assignee:mode.value==="fixed"?who.value:null,revision:policy.revision
        });
        if(page!==this.generation)return;
        policy.revision=current.revision;
        status.textContent="Правило збережено.";
      },"primary");
      const sync=()=>{picker.field.hidden=mode.value!=="fixed";status.textContent="";};
      mode.onchange=who.onchange=sync;sync();
      this.body.append(section("Нові заявки",field("Режим призначення",mode),picker.field,
        el("small","Якщо працівник втратить доступ, нова заявка залишиться без відповідального."),
        group("actions",save,status)));
    } catch(e) {if(page===this.generation)this.report(e);}
  }

  private form() {
    this.refreshView=()=>this.client.can("tasks.create")?this.form():this.list();
    const page=this.start(), draft=this.createDraft;
    const rich=new MentionEditor(draft,this.shadow,msg=>this.report(msg)),editor=rich.field;
    const help=el("small","Введіть @, щоб додати об’єкт. Backspace після згадки відкриє її для редагування.");
    help.id="mention-help"; editor.setAttribute("aria-describedby",help.id);
    const picker=el("div","","suggest"); picker.id="task-matches"; picker.hidden=true;
    picker.setAttribute("role","listbox");picker.setAttribute("aria-label","Доступні об’єкти");
    editor.setAttribute("aria-controls",picker.id);editor.setAttribute("aria-autocomplete","list");
    const hint=el("span","Чернетка","draft-badge");hint.tabIndex=0;
    hint.setAttribute("aria-description","Введені дані доступні після повернення зі списку заявок. Вихід із модуля, закриття або перезавантаження сторінки видалить чернетку.");
    let choices:(()=>void)[]=[], cursor=0, serial=0, pending:ReturnType<typeof setTimeout>|undefined;
    let active:{start:number;end:number;query:string}|null=null, category:Category|undefined, categoryStart=-1;
    const place=()=>{
      const parent=picker.parentElement;if(!parent)return;
      const rect=editor.getBoundingClientRect(),root=parent.getBoundingClientRect();
      const cursorRect=rich.range()?.getClientRects()[0];
      const line=parseFloat(getComputedStyle(editor).lineHeight)||20;
      const y=Math.max(rect.top+4,Math.min(rect.bottom-line,cursorRect?.top??rect.top+8)),x=cursorRect?.left??rect.left+10;
      picker.style.left=Math.max(0,Math.min(x-root.left,parent.clientWidth-Math.min(330,parent.clientWidth)))+"px";
      const above=window.innerHeight-y-line<150&&y>220;
      picker.style.top=above?"auto":(y-root.top+line+3)+"px";
      picker.style.bottom=above?(parent.clientHeight-(y-root.top)+2)+"px":"auto";
    };
    const sync=()=>{hint.hidden=!this.hasCreateDraft;this.updateDraftState();};
    const close=()=>{
      clearTimeout(pending); ++serial; active=null; choices=[]; picker.hidden=true;
      editor.removeAttribute("aria-activedescendant"); picker.replaceChildren();
    };
    const token=()=>rich.query();
    const choose=(ref:TicketRef)=>{
      const typed=token();
      if(!active||!typed||typed.start!==active.start||typed.end!==active.end||typed.query!==active.query)return;
      if(rich.replace(typed.start,typed.end,ref)){category=undefined;close();sync();}
    };
    const paint=()=>{
      const rows=picker.querySelectorAll<HTMLElement>("[role=option]");
      rows.forEach((node,i)=>node.setAttribute("aria-selected",String(i===cursor)));
      const selected=rows.item(cursor);
      if(selected){editor.setAttribute("aria-activedescendant",selected.id);
        if(selected.offsetTop<picker.scrollTop)picker.scrollTop=selected.offsetTop;
        if(selected.offsetTop+selected.offsetHeight>picker.scrollTop+picker.clientHeight)
          picker.scrollTop=selected.offsetTop+selected.offsetHeight-picker.clientHeight;}
    };
    const enter=(next?:Category)=>{
      const t=token();if(!t)return;
      category=next;categoryStart=t.start;rich.replace(t.start,t.end,"@");sync();void search(true);
    };
    const search=async(force=false)=>{
      const typed=token();
      if(!typed){category=undefined;close();return;}
      if(!force&&active?.query===typed.query&&active?.start===typed.start&&active.end===typed.end)return;
      if(categoryStart!==typed.start)category=undefined;
      close();active=typed;
      const seq=serial;picker.hidden=false;picker.append(el("small","Пошук…","empty"));place();
      try{
        // A display name may be longer than a provider query. Keep the whole literal
        // editable and send a bounded prefix without cutting a surrogate pair.
        const prefix=typed.query.trim().slice(0,100).replace(/[\uD800-\uDBFF]$/u,"");
        const result=await this.client.invoke<ReferenceMenu>("reference-menu",{query:prefix,
          moduleId:category?.moduleId,entityType:category?.entityType});
        if(page!==this.generation||seq!==serial)return;
        cursor=0;picker.replaceChildren();
        const row=(title:string,subtitle:string|undefined,icon:string|undefined,run:()=>void)=>{
          const option=group("",group("reference-label",el("strong",title)));
          if(subtitle)option.firstElementChild!.append(el("small",subtitle));
          option.prepend(categoryIcon(icon));option.id="task-ref-"+choices.length;
          option.setAttribute("role","option");option.setAttribute("aria-label",title);
          option.onpointerdown=e=>e.preventDefault();option.onclick=run;picker.append(option);choices.push(run);
        };
        if(category){const back=el("button","‹  "+(category.categoryName||category.displayName),"breadcrumb");back.type="button";
          back.setAttribute("aria-label","До категорій");back.onpointerdown=e=>e.preventDefault();back.onclick=()=>enter();picker.append(back);}
        if(result.categories.length)picker.append(el("small","Категорії","group-title"));
        for(const c of result.categories)row(c.categoryName||c.displayName,"Відкрити категорію ›",c.icon,()=>enter(c));
        if(result.items.length&&!category)picker.append(el("small","Об’єкти","group-title"));
        for(const r of result.items)row(r.displayName,refDetails(r),r.icon??category?.icon,()=>choose(r));
        if(choices.length)paint();else picker.append(el("small","Доступних збігів немає.","empty"));
      }catch(e){if(page===this.generation&&seq===serial){
        choices=[];picker.replaceChildren(el("small",e instanceof Error?e.message:"Не вдалося отримати результати.","empty"));}}
    };
    const schedule=()=>{
      clearTimeout(pending);
      const t=token();if(!t){category=undefined;close();return;}
      if(active&&(active.start!==t.start||active.end!==t.end||active.query!==t.query))close();
      pending=setTimeout(()=>{if(page===this.generation&&this.shadow.activeElement===editor)void search();},140);
    };
    rich.changed=()=>{sync();schedule();};rich.moved=schedule;editor.onblur=()=>{category=undefined;close();};editor.onscroll=()=>{if(!picker.hidden)place();};
    editor.onkeyup=e=>{if(["ArrowLeft","ArrowRight","Home","End"].includes(e.key)||((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==="a"))schedule();};
    editor.onkeydown=e=>{
      if(e.isComposing)return;
      if(!picker.hidden&&e.key==="Escape"){e.preventDefault();category=undefined;close();return;}
      if(!picker.hidden&&category&&e.key==="ArrowLeft"&&!token()?.query){e.preventDefault();enter();return;}
      if(!choices.length)return;
      if(e.key==="ArrowDown"||e.key==="ArrowUp"){e.preventDefault();cursor=(cursor+(e.key==="ArrowDown"?1:-1)+choices.length)%choices.length;paint();}
      else if(e.key==="Enter"){e.preventDefault();choices[cursor]();}
    };
    this.reload=async()=>{if(this.shadow.activeElement===editor&&token())await search(true);else close();};
    const levels=choiceGroup("Пріоритет","priority",priorities,draft.priority,()=>{draft.priority=levels.value;sync();});
    sync();
    const submit=this.action("Створити заявку",async()=>{
      const payload=project(draft.runs);sync();if(!payload.description.trim()){editor.focus();throw new Error("Введіть опис заявки.");}
      const made=await this.client.invoke<{id:number}>("create",{description:payload.description,priority:draft.priority,references:payload.references.map(identity),mentions:payload.mentions});
      this.createDraft={runs:[],priority:"normal"};
      this.updateDraftState();
      if(page===this.generation)await this.detail(made.id);
    },"primary");
    const form=group("surface form",group("mention-area",el("div","Опис заявки","mention-caption"),editor,help,picker),levels.box,group("submit",submit));
    this.body.append(group("return-head",this.back(),el("h2","Нова заявка"),hint),form);rich.focus();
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
    const status=choiceGroup("Статус","edit-status",statuses,"new",()=>sync());
    const priority=choiceGroup("Пріоритет","edit-priority",priorities,"normal",()=>sync());
    const who=el("select"),comment=el("textarea");
    const assignee = assigneeField(who);
    comment.rows=2;comment.maxLength=4000;comment.value=draft.comment;
    const note=el("small","","draft");
    const sync=()=>{
      if(!ticket)return;
      draft.status=status.value===ticket.status?undefined:status.value;
      draft.priority=priority.value===ticket.priority?undefined:priority.value;
      draft.assignee=who.value===(ticket.assignee??"")?undefined:who.value;
      draft.comment=comment.value;
      note.textContent=draft.status!==undefined||draft.priority!==undefined||draft.assignee!==undefined||draft.comment?"Є незбережені зміни":"";
      this.updateDraftState();
    };
    who.onchange=comment.oninput=sync;
    const save=async(kind:"update"|"comment")=>{
      if(writing||!ticket)return;
      const s=status.value,p=priority.value,a=who.value,body=comment.value;
      if(kind==="comment"&&!body.trim()){comment.focus();throw new Error("Введіть коментар.");}
      writing=true;
      try{
        await this.client.invoke(kind,kind==="update"?{id,revision,status:s,priority:p,assignee:a||null}:{id,revision,text:body});
        if(kind==="update"){
          if(status.value===s)delete draft.status;
          if(priority.value===p)delete draft.priority;
          if(who.value===a)delete draft.assignee;
        }else if(comment.value===body){comment.value="";draft.comment="";}
        this.updateDraftState();
        if(page===this.generation){msg.textContent=kind==="update"?"Зміни збережено.":"Коментар додано.";await load();}
      }finally{writing=false;}
    };
    if(canManage){
      const update=this.action("Зберегти зміни",()=>save("update"),"primary");
      const send=this.action("Додати коментар",()=>save("comment"));
      main.append(section("Обробка заявки",group("edit-choices",status.box,priority.box),group("edit-row",assignee.field,update),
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
        const legacy=showDescription(description,t);
        for(const ref of legacy){const tag=el("span","","chip");tag.append(categoryIcon(ref.icon),document.createTextNode(ref.displayName+" · "+refDetails(ref)));refs.append(tag);}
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
        const title=e.kind==="created"?"Створено заявку":e.kind==="auto_assignee"?"Автоматично призначено · "+e.after:e.kind==="comment"?"Коментар":e.kind==="status"?
          "Статус · "+statuses[e.before!]+" → "+statuses[e.after!]:e.kind==="priority"?
          "Пріоритет · "+priorities[e.before!]+" → "+priorities[e.after!]:"Відповідальний · "+(e.before||"Не призначено")+" → "+(e.after||"Не призначено");
        node.append(el("strong",title),el("small",(e.actorName||e.actor)+" · "+time(e.at)));
        if(e.kind==="comment")node.append(el("p",e.after??"","prose"));timeline.prepend(node);
      }
      if(canManage){
        const options:Record<string,string>=Object.create(null);options[""]="Не призначено";
        for(const s of staff)options[s.username]=s.displayName?s.displayName+" ("+s.username+")":s.username;
        if(t.assignee&&!options[t.assignee])options[t.assignee]=t.assignee;
        const signature=JSON.stringify(options);
        if(who.dataset.choices!==signature){who.replaceChildren(...Object.entries(options).map(([v,n])=>new Option(n,v)));who.dataset.choices=signature;}
        status.value=draft.status??t.status;priority.value=draft.priority??t.priority;who.value=draft.assignee??t.assignee??"";assignee.redraw();sync();
      }
      if(first)this.body.append(columns);
    };
    this.reload=load;
    try{await load();}catch(e){if(page===this.generation)this.report(e);}
  }
}
customElements.define("ac-tasks",TasksPanel);
