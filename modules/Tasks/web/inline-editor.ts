type MentionRun = string | TicketRef;
interface Caret { anchor:number; focus:number }
interface MentionDraft { runs:MentionRun[]; caret?:Caret }
interface MentionOffset {start:number;length:number;moduleId:string;entityType:string;entityId:string}
const spelling=(ref:TicketRef)=>"@"+ref.displayName;
const runText=(run:MentionRun)=>typeof run==="string"?run:spelling(run);

function project(runs:MentionRun[]) {
  let description="";
  const references:TicketRef[]=[],mentions:MentionOffset[]=[];
  for(const run of runs){
    const text=runText(run);
    if(typeof run!=="string"){
      if(!references.some(ref=>sameRef(ref,run)))references.push(run);
      mentions.push({start:description.length,length:text.length,...identity(run)});
    }
    description+=text;
  }
  return {description,references,mentions};
}
function chip(ref:TicketRef,editable:boolean) {
  const node=el("span","","mention-token");
  node.append(categoryIcon(ref.icon),document.createTextNode(spelling(ref)));
  node.title=refDetails(ref);
  if(editable){
    node.contentEditable="false";
    node.setAttribute("role","button");
    node.setAttribute("aria-label","Редагувати згадку "+ref.displayName);
  }
  return node;
}
function showDescription(node:HTMLElement,ticket:Ticket) {
  const text=ticket.description, displayed:TicketRef[]=[];
  let end=0;
  node.replaceChildren();
  for(const mention of ticket.mentions??[]){
    const ref=ticket.references.find(r=>sameRef(r,mention));
    if(!ref||mention.start<end||text.slice(mention.start,mention.start+mention.length)!==spelling(ref))continue;
    node.append(document.createTextNode(text.slice(end,mention.start)),chip(ref,false));
    displayed.push(ref);end=mention.start+mention.length;
  }
  node.append(document.createTextNode(text.slice(end)));
  return ticket.references.filter(ref=>!displayed.some(r=>sameRef(r,ref)));
}

// The browser edits ordinary text and owns IME composition. An object is a single
// noneditable DOM node. Only known nodes carry identity; pasted text never does.
class MentionEditor {
  readonly field=el("div","","mention-editor");
  private readonly objects=new WeakMap<Node,TicketRef>();
  private readonly undo:MentionDraft[]=[];
  private readonly redo:MentionDraft[]=[];
  private before?:MentionDraft;
  private composing=false;
  private editingStart?:number;
  changed:()=>void=()=>{};
  moved:()=>void=()=>{};
  readonly maxLength=8000;

  constructor(readonly draft:MentionDraft,private readonly shadow:ShadowRoot,private readonly error:(v:string)=>void){
    const field=this.field;
    field.contentEditable="true";field.spellcheck=true;
    field.setAttribute("role","textbox");field.setAttribute("aria-multiline","true");
    field.setAttribute("aria-label","Опис заявки");
    this.render(draft.runs);
    field.addEventListener("beforeinput",e=>this.beforeInput(e));
    field.addEventListener("input",()=>{if(!this.composing)this.afterInput();});
    field.addEventListener("compositionstart",()=>{this.before=this.snapshot();this.composing=true;this.moved();});
    field.addEventListener("compositionend",()=>{this.composing=false;this.afterInput();});
    field.addEventListener("keydown",e=>{
      if(e.isComposing||this.composing)return;
      if((e.ctrlKey||e.metaKey)&&!e.altKey&&["z","y"].includes(e.key.toLowerCase())){
        e.preventDefault();this.history(e.key.toLowerCase()==="y"||e.shiftKey);return;
      }
      if((e.key==="ArrowLeft"||e.key==="ArrowRight")&&!e.ctrlKey&&!e.metaKey&&!e.altKey){
        const caret=this.selection();if(!caret||(!e.shiftKey&&caret.anchor!==caret.focus))return;
        const side=e.key==="ArrowLeft"?"left":"right", hit=this.adjacent(caret.focus,side);
        if(hit){e.preventDefault();const next=side==="left"?hit.start:hit.end;
          this.select({anchor:e.shiftKey?caret.anchor:next,focus:next});this.moved();}
      }
    });
    field.addEventListener("paste",e=>{e.preventDefault();const text=e.clipboardData?.getData("text/plain");if(text)this.replaceSelection(text.replace(/\r\n?/g,"\n"));});
    for(const type of ["copy","cut"] as const)field.addEventListener(type,e=>{
      const c=this.selection();if(!c||c.anchor===c.focus)return;
      e.preventDefault();const plain=project(this.draft.runs).description;
      e.clipboardData?.setData("text/plain",plain.slice(Math.min(c.anchor,c.focus),Math.max(c.anchor,c.focus)));
      if(type==="cut")this.replaceSelection("");
    });
    field.addEventListener("drop",e=>{
      e.preventDefault();const text=e.dataTransfer?.getData("text/plain");if(!text)return;
      const point=document.caretPositionFromPoint?.(e.clientX,e.clientY,{shadowRoots:[this.shadow]});
      if(point&&field.contains(point.offsetNode)){const at=this.offset(point.offsetNode,point.offset);this.select({anchor:at,focus:at});}
      this.replaceSelection(text.replace(/\r\n?/g,"\n"));
    });
    let pointerStart:{x:number;y:number}|undefined;
    field.addEventListener("pointerdown",e=>{pointerStart={x:e.clientX,y:e.clientY};});
    field.addEventListener("click",e=>{
      const target=e.target instanceof Element?e.target.closest(".mention-token"):null;
      const dragged=pointerStart && Math.hypot(e.clientX-pointerStart.x,e.clientY-pointerStart.y)>4;
      pointerStart=undefined;
      if(target&&!dragged){let start=0;for(const run of this.parts()){
        if(run.node===target){this.unresolve(start,run.value as TicketRef);return;}start+=runText(run.value).length;
      }}
      this.rememberCaret();this.moved();
    });
    field.addEventListener("keyup",()=>{this.rememberCaret();});
    field.addEventListener("pointerup",()=>{this.rememberCaret();if(this.range()?.collapsed===false)this.moved();});
  }

  private selectionObject(){
    const root=this.shadow as ShadowRoot & {getSelection?:()=>Selection|null};
    return root.getSelection?.()??window.getSelection();
  }
  range(){
    const s=this.selectionObject();
    return s&&s.rangeCount&&this.field.contains(s.anchorNode)&&this.field.contains(s.focusNode)?s.getRangeAt(0):null;
  }
  private offset(node:Node,index:number){
    const range=document.createRange();range.selectNodeContents(this.field);range.setEnd(node,index);
    return range.toString().length;
  }
  private selection():Caret|null {
    const s=this.selectionObject();if(!s?.anchorNode||!s.focusNode||!this.range())return null;
    return {anchor:this.offset(s.anchorNode,s.anchorOffset),focus:this.offset(s.focusNode,s.focusOffset)};
  }
  private parts():{node:Node;value:MentionRun}[] {
    const parts:{node:Node;value:MentionRun}[]=[];
    const visit=(node:Node)=>{
      const ref=this.objects.get(node);
      if(ref)parts.push({node,value:ref});
      else if(node.nodeType===Node.TEXT_NODE)parts.push({node,value:node.textContent??""});
      else node.childNodes.forEach(visit);
    };
    this.field.childNodes.forEach(visit);return parts;
  }
  private read(){
    const runs:MentionRun[]=[];
    for(const {value} of this.parts()){
      if(typeof value==="string"){
        if(!value)continue;
        if(typeof runs.at(-1)==="string"){runs[runs.length-1]+=value;continue;}
      }
      runs.push(value);
    }
    return runs;
  }
  private point(offset:number):[Node,number] {
    let start=0;
    for(const {node,value} of this.parts()){
      const end=start+runText(value).length;
      if(offset<=end){
        if(typeof value==="string")return [node,Math.max(0,offset-start)];
        const parent=node.parentNode!,index=Array.prototype.indexOf.call(parent.childNodes,node);
        return [parent,index+(offset>start?1:0)];
      }
      start=end;
    }
    return [this.field,this.field.childNodes.length];
  }
  private select(c:Caret){
    this.field.focus({preventScroll:true});
    const [a,ai]=this.point(c.anchor),[b,bi]=this.point(c.focus);
    this.selectionObject()?.setBaseAndExtent(a,ai,b,bi);this.draft.caret={...c};
  }
  focus(){const end=project(this.draft.runs).description.length;this.select(this.draft.caret??{anchor:end,focus:end});}
  private rememberCaret(){const c=this.selection();if(c)this.draft.caret=c;}
  private snapshot():MentionDraft{this.rememberCaret();return {runs:[...this.draft.runs],caret:this.draft.caret&&{...this.draft.caret}};}
  private render(runs:MentionRun[]){
    const elements=runs.map(run=>{
      if(typeof run==="string")return document.createTextNode(run);
      const n=chip(run,true);this.objects.set(n,run);return n;
    });
    this.field.replaceChildren(...elements);
    this.trailingLine();
  }
  private trailingLine(){
    // Chromium needs a final line box to place the caret after a terminal newline.
    // Without it, clipboard or IME input can land before that newline.
    const sentinel=this.field.querySelector("br[data-caret-end]");
    const last=this.field.textContent??"";
    if(last.endsWith("\n")){
      if(!sentinel){const br=document.createElement("br");br.dataset.caretEnd="";this.field.append(br);}
    }else sentinel?.remove();
  }
  private adjacent(at:number,side:"left"|"right"){
    let start=0;
    for(const value of this.draft.runs){const end=start+runText(value).length;
      if(typeof value!=="string" && (side==="left"?end===at:start===at))return {start,end,value};
      start=end;
    }
    return null;
  }
  private restore(snapshot:MentionDraft){
    this.before=undefined;this.editingStart=undefined;
    this.draft.runs=[...snapshot.runs];this.draft.caret=snapshot.caret;
    this.render(this.draft.runs);this.focus();this.changed();
  }
  private history(forward:boolean){
    const from=forward?this.redo:this.undo,to=forward?this.undo:this.redo;
    const snapshot=from.pop();if(snapshot){to.push(this.snapshot());this.restore(snapshot);}
  }
  private record(before:MentionDraft){
    this.undo.push(before);if(this.undo.length>120)this.undo.shift();this.redo.length=0;
  }
  private afterInput(){
    const before=this.before??this.snapshot(), runs=this.read();this.before=undefined;
    if(project(runs).description.length>this.maxLength){this.restore(before);this.error("Опис може містити до 8000 символів.");return;}
    if(JSON.stringify(runs)!==JSON.stringify(before.runs))this.record(before);
    this.draft.runs=runs;this.trailingLine();this.rememberCaret();this.changed();
  }
  private beforeInput(e:InputEvent){
    if(e.isComposing||this.composing)return;
    const type=e.inputType;
    if(type.startsWith("format")){e.preventDefault();return;}
    if(type==="historyUndo"||type==="historyRedo"){e.preventDefault();this.history(type==="historyRedo");return;}
    if(type==="insertParagraph"||type==="insertLineBreak"){e.preventDefault();this.replaceSelection("\n");return;}
    const c=this.selection();
    if(c&&c.focus===c.anchor&&(type==="deleteContentBackward"||type==="deleteContentForward")){
      const hit=this.adjacent(c.focus,type==="deleteContentBackward"?"left":"right");
      if(hit){e.preventDefault();
        if(type==="deleteContentBackward")this.unresolve(hit.start,hit.value);
        else this.replace(hit.start,hit.end,"");return;
      }
    }
    if(c&&c.focus!==c.anchor&&type.startsWith("delete")){e.preventDefault();this.replaceSelection("");return;}
    if(c&&c.focus!==c.anchor&&type==="insertText"&&e.data!==null){e.preventDefault();this.replaceSelection(e.data);return;}
    this.before=this.snapshot();
  }
  private replaceSelection(value:string){
    const c=this.selection()??this.draft.caret;
    if(c)this.replace(Math.min(c.anchor,c.focus),Math.max(c.anchor,c.focus),value);
  }
  private unresolve(start:number,ref:TicketRef){
    this.editingStart=start;
    this.replace(start,start+spelling(ref).length,spelling(ref));
  }
  replace(start:number,end:number,value:MentionRun){
    const before=this.snapshot();let offset=0;
    const head:MentionRun[]=[],tail:MentionRun[]=[];
    for(const run of this.draft.runs){
      const until=offset+runText(run).length;
      if(until<=start)head.push(run);
      else if(offset>=end)tail.push(run);
      else if(typeof run==="string"){
        if(start>offset)head.push(run.slice(0,start-offset));
        if(end<until)tail.push(run.slice(end-offset));
      }
      offset=until;
    }
    const middle=value===""?[]:[value],runs=[...head,...middle,...tail],payload=project(runs);
    if(payload.description.length>this.maxLength||payload.mentions.length>100||payload.references.length>12){
      this.error("До 8000 символів, 12 різних об’єктів і 100 згадок.");return false;
    }
    this.record(before);
    const at=project(head).description.length+runText(value).length;
    this.render(runs);this.draft.runs=this.read();this.select({anchor:at,focus:at});this.changed();return true;
  }
  query(){
    if(this.composing)return null;
    const c=this.selection();if(!c||c.anchor!==c.focus)return null;
    const end=c.focus,text=project(this.draft.runs).description;
    // Text in an existing resolved token must never start another search.
    let offset=0,plainStart=0;
    for(const run of this.draft.runs){const next=offset+runText(run).length;
      if(typeof run!=="string"&&offset<end){if(end<next)return null;plainStart=next;}
      offset=next;
    }
    if(this.editingStart!==undefined&&this.editingStart>=plainStart&&this.editingStart<end&&text[this.editingStart]==="@"){
      const query=text.slice(this.editingStart+1,end);
      if(!/[\r\n]/u.test(query))return {start:this.editingStart,end,query};
    }
    this.editingStart=undefined;
    const match=/(?:^|[\s(])@([^@\r\n]{0,100})$/u.exec(text.slice(plainStart,end));
    return match?{start:end-match[1].length-1,end,query:match[1]}:null;
  }
}
