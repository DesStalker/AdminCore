interface Printer { id: string; name: string; location: string; administrativeState: string }
interface Staff { username: string; displayName: string | null }
interface Profile { displayName: string | null; workplace: string | null; contact: string | null; notes: string | null }
interface Ticket {
  id: number; description: string; priority: string; status: string; author: string; authorName: string | null;
  profile: Profile | null; printer: Printer | null; assignee: string | null; revision: number; createdAt: string; updatedAt: string;
}
interface Change { id: number; kind: string; actor: string; actorName: string | null; before: string | null; after: string | null; at: string }
interface Detail { ticket: Ticket; history: Change[] }
interface Page { items: Ticket[]; nextBeforeId: number | null }
const statuses: Record<string,string> = {new:"Нова", in_progress:"У роботі", completed:"Завершена"};
const priorities: Record<string,string> = {low:"Низький", normal:"Звичайний", high:"Високий"};
const time = (date: string) => new Date(date).toLocaleString("uk-UA", {dateStyle:"medium",timeStyle:"short"});
const displayPrinter = (p: Printer) => [p.name, p.location].filter(Boolean).join(" · ");
function el<K extends keyof HTMLElementTagNameMap>(tag: K, text = ""): HTMLElementTagNameMap[K] {
  const node = document.createElement(tag); if (text) node.textContent = text; return node;
}
function select(values: Record<string,string>, chosen: string) {
  const node = el("select"); for (const [key,title] of Object.entries(values)) node.add(new Option(title,key));
  node.value = chosen; return node;
}
function field(label: string, control: HTMLElement) {
  const node = el("label"); node.append(el("span",label),control); return node;
}
function row(...children: HTMLElement[]) { const box = el("div"); box.className="row"; box.append(...children); return box; }
function button(name: string, run: () => void | Promise<void>, report: (e: unknown) => void, primary = false) {
  const b = el("button", name); b.type="button"; if (primary) b.className="primary";
  b.onclick=async () => { if (b.disabled) return; b.disabled=true; try { await run(); } catch(e) { report(e); } finally { b.disabled=false; } };
  return b;
}
const css = `
:host{display:block;color:var(--ac-text,#31232b)} *{box-sizing:border-box}
section{background:var(--ac-panel,#fff);border:1px solid var(--ac-border,#dfd2d8);border-radius:12px;padding:clamp(14px,2.5vw,26px)}
section>button{justify-self:start}
h2,h3,p{margin:0} h2{font-size:1.25rem}h3{font-size:1rem}
.row{display:flex;flex-wrap:wrap;gap:10px;align-items:center}.stack,section,label,ul{display:grid;align-content:start;gap:12px}
label{font-weight:600;gap:5px}textarea,input,select,button{font:inherit;color:inherit;border:1px solid var(--ac-border,#bfadb5);border-radius:6px;background:var(--ac-panel,#fff);padding:8px 12px;max-width:100%}
textarea{resize:vertical;min-height:6rem;width:100%}button{cursor:pointer}button:hover{background:var(--ac-soft,#f5e7ed)}
.primary{background:var(--ac-accent,#862345);color:var(--ac-on-accent,#fff);border-color:transparent}.primary:hover{filter:brightness(.91);background:var(--ac-accent,#862345)}
button:focus-visible,input:focus-visible,textarea:focus-visible,select:focus-visible{outline:2px solid var(--ac-accent,#862345);outline-offset:2px}
small,time{color:var(--ac-muted,#705c66)}.error:empty{display:none}.error{border-inline-start:3px solid var(--ac-accent,#862345);padding-inline-start:8px}
ul{list-style:none;padding:0;margin:0}.entry,.event{padding:10px 0;border-top:1px solid var(--ac-border,#dfd2d8);display:grid;gap:5px}.entry button{text-align:left;justify-self:start}
.text{overflow-wrap:anywhere;white-space:pre-wrap}dl{display:grid;grid-template-columns:minmax(5rem,auto) 1fr;gap:6px 12px;margin:0}dd{margin:0;overflow-wrap:anywhere}dt{color:var(--ac-muted,#705c66)}
button:disabled{opacity:.65;cursor:wait}
`;
class TasksPanel extends HTMLElement implements AdminCoreModuleElement {
  client!: AdminCoreModuleClient;
  private readonly panel=this.attachShadow({mode:"open"});
  private readonly area=el("section");
  private readonly feedback=el("p");
  private generation=0;
  private statusFilter="";
  private mine=false;
  private readonly report=(e: unknown) => { this.feedback.textContent=e instanceof Error?e.message:String(e); };
  private action(name: string, fn: () => void | Promise<void>, primary=false) { return button(name,fn,this.report,primary); }
  connectedCallback() {
    this.feedback.setAttribute("role","alert"); this.feedback.className="error";
    const style=el("style",css); this.panel.replaceChildren(style,this.area);
    const context=this.client.context as {view?:string;printer?:Printer}|null;
    if(context?.view==="create" && this.client.can("tasks.create")) this.createForm(context.printer);
    else this.listView();
  }
  private start(title: string) {
    this.generation++; this.report(""); this.area.replaceChildren(el("h2",title),this.feedback); return this.generation;
  }
  private back() { return this.action("До списку",()=>this.listView()); }
  private listView() {
    const generation=this.start("Список заявок"), toolbar=row(), list=el("ul"), pages=row();
    this.area.append(toolbar,list,pages);
    const status=select({"":"Усі статуси",...statuses},this.statusFilter);
    status.onchange=()=>{ this.statusFilter=status.value;this.listView(); }; toolbar.append(field("Статус",status));
    if(this.client.can("tasks.manage")) {
      const scope=select({all:"Усі заявки",mine:"Лише мої"},this.mine?"mine":"all");
      scope.onchange=()=>{this.mine=scope.value==="mine";this.listView();};toolbar.append(field("Показати",scope));
    }
    toolbar.append(this.action("Оновити",()=>this.listView()));
    if(this.client.can("tasks.create")) toolbar.append(this.action("Нова заявка",()=>this.createForm(),true));
    const load=async (beforeId: number|null=null)=>{
      const data=await this.client.invoke<Page>("list",{status:this.statusFilter,mine:this.mine,beforeId});
      if(generation!==this.generation)return;
      for(const t of data.items){
        const item=el("li"); item.className="entry";
        const name="#"+t.id+" · "+t.description.slice(0,95);
        item.append(this.action(name,()=>this.open(t.id)),el("small",[statuses[t.status],priorities[t.priority],t.authorName||t.author,time(t.createdAt)].join(" · ")));
        list.append(item);
      }
      if(!list.children.length)list.append(el("li","Заявок немає."));
      pages.replaceChildren();if(data.nextBeforeId)pages.append(this.action("Ще заявки",()=>load(data.nextBeforeId)));
    };
    void load().catch(e=>{if(this.generation===generation)this.report(e);});
  }
  private createForm(prefilled?: Printer) {
    const generation=this.start("Нова заявка"), description=el("textarea"); description.maxLength=8000;
    const priority=select(priorities,"normal"), query=el("input"), results=row(), current=row();
    let chosen=prefilled; query.maxLength=100; query.type="search";
    const selected=()=>{
      current.replaceChildren();
      if(chosen)current.append(el("span",displayPrinter(chosen)),this.action("Від’єднати принтер",()=>{chosen=undefined;selected();}));
    };
    selected();
    const search=this.action("Пошук принтера",async()=>{
      results.replaceChildren();
      let matches:Printer[];
      try { matches=await this.client.invoke<Printer[]>("printers",{query:query.value}); }
      catch { throw new Error("Пошук принтерів недоступний. Заявку можна створити без принтера."); }
      if(generation!==this.generation)return;
      if(!matches.length)results.append(el("small","Принтерів не знайдено."));
      for(const printer of matches)results.append(this.action(displayPrinter(printer),()=>{chosen=printer;selected();results.replaceChildren();this.report("");}));
    });
    query.onkeydown=e=>{if(e.key==="Enter"){e.preventDefault();search.click();}};
    const submit=this.action("Створити заявку",async()=>{
      if(!description.value.trim()){description.focus();throw new Error("Введіть опис заявки.");}
      const {id}=await this.client.invoke<{id:number}>("create",{description:description.value,priority:priority.value,printerId:chosen?.id??null});
      if(generation===this.generation)await this.open(id);
    },true);
    this.area.append(field("Опис заявки",description),field("Пріоритет",priority),current);
    if(this.client.hasCapability("printers","printers.search")) this.area.append(row(field("Принтер (необов’язково)",query),search),results);
    else this.area.append(el("small","Пошук принтерів недоступний. Заявку можна створити без принтера."));
    this.area.append(row(submit,this.back()));
  }
  private async open(id: number) {
    const generation=this.start("Заявка #"+id);this.area.append(this.back());
    const {ticket:t,history}=await this.client.invoke<Detail>("get",{id});
    if(generation!==this.generation)return;
    const text=el("p",t.description);text.className="text";
    const facts=el("dl");
    const fact=(label: string,value: string|null|undefined)=>{if(value)facts.append(el("dt",label),el("dd",value));};
    fact("Статус",statuses[t.status]);fact("Пріоритет",priorities[t.priority]);fact("Автор",t.authorName?t.authorName+" ("+t.author+")":t.author);
    fact("Створено",time(t.createdAt));fact("Відповідальний",t.assignee||"Не призначено");if(t.printer)fact("Принтер",displayPrinter(t.printer));
    if(t.profile){fact("Місце роботи",t.profile.workplace);fact("Контакт",t.profile.contact);fact("Примітки профілю",t.profile.notes);}
    this.area.append(text,facts,this.action("Оновити картку",()=>this.open(id)));
    const historyList=el("ul");
    for(const event of history){
      const item=el("li");item.className="event";
      let text=event.kind==="created"?"Створено заявку":event.after??"";
      if(event.kind==="status")text="Статус · "+statuses[event.before!]+" → "+statuses[event.after!];
      if(event.kind==="assignee")text="Відповідальний · "+(event.before||"Не призначено")+" → "+(event.after||"Не призначено");
      const body=el("span",text);body.className="text";item.append(body,el("small",(event.actorName||event.actor)+" · "+time(event.at)));historyList.append(item);
    }
    if(this.client.can("tasks.manage")){
      const staff=await this.client.invoke<Staff[]>("staff");
      if(generation!==this.generation)return;
      const options: Record<string,string>={"":"Не призначено"};
      for(const person of staff)options[person.username]=person.displayName?person.displayName+" ("+person.username+")":person.username;
      if(t.assignee && !(t.assignee in options))options[t.assignee]=t.assignee;
      const status=select(statuses,t.status),assignee=select(options,t.assignee||""),comment=el("textarea");comment.maxLength=4000;
      const save=this.action("Зберегти зміни",async()=>{await this.client.invoke("update",{id,revision:t.revision,status:status.value,assignee:assignee.value||null});if(generation===this.generation)await this.open(id);},true);
      const send=this.action("Додати коментар",async()=>{await this.client.invoke("comment",{id,revision:t.revision,text:comment.value});if(generation===this.generation)await this.open(id);});
      this.area.append(el("h3","Обробка заявки"),row(field("Новий статус",status),field("Призначити",assignee),save),field("Коментар",comment),row(send));
    }
    this.area.append(el("h3","Історія заявки"),historyList);
  }
}
customElements.define("ac-tasks",TasksPanel);
export {};
