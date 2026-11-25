interface Note { id: number; text: string; createdAt: string }

const styles = `
:host{display:block;color:var(--ac-text,#25232a);font:inherit}*{box-sizing:border-box}h2,h3,p{margin:0}
h2{font-size:clamp(24px,2.4vw,32px);letter-spacing:-.045em;margin-bottom:18px}h3,label{font-size:16px;font-weight:650;letter-spacing:-.025em}
.columns{display:grid;grid-template-columns:minmax(0,1.25fr) minmax(240px,.75fr);grid-template-areas:"journal compose";gap:20px;align-items:start}
section{background:var(--ac-panel,#fff);border:1px solid var(--ac-border,#dedbd7);border-radius:10px;padding:18px 20px;min-width:0}.compose{grid-area:compose}.journal{grid-area:journal}
form{display:grid;gap:12px}textarea{background:var(--ac-panel,#fff);color:inherit;min-height:105px;width:100%;resize:vertical;padding:10px;border:1px solid var(--ac-border);border-radius:7px;font:inherit}
.actions,header{display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap}small,time,.empty{color:var(--ac-muted);font-size:12px}
button{border:1px solid var(--ac-border);border-radius:7px;padding:7px 11px;background:var(--ac-panel);color:inherit;font:inherit;font-weight:560;font-size:13px;cursor:pointer}button:hover{background:var(--ac-wash)}.save,.save:hover{background:var(--ac-accent);color:var(--ac-on-accent)}.error{color:var(--ac-error)}.error:empty{display:none}
button:focus-visible,textarea:focus-visible{outline:2px solid var(--ac-accent);outline-offset:3px}ul{list-style:none;margin:12px 0 0;padding:0}li{display:grid;gap:4px;border-top:1px solid var(--ac-border);padding:13px 0}li p{white-space:pre-wrap;overflow-wrap:anywhere}.empty{margin-top:12px}
@media(max-width:950px){.columns{grid-template-columns:1fr;grid-template-areas:"compose" "journal"}section{padding:16px}}
`;

class NotesPanel extends HTMLElement implements AdminCoreModuleElement {
  client!: AdminCoreModuleClient;
  private readonly panel = this.attachShadow({mode: "open"});
  private latestRequest = 0;
  private readonly timeFormat = new Intl.DateTimeFormat("uk-UA", {dateStyle: "medium", timeStyle: "short"});

  connectedCallback() {
    this.panel.innerHTML = '<style>' + styles + '</style><h2>Нотатки</h2><div class="columns"><section class="compose"><form><label for="note-text">Нова нотатка</label><textarea id="note-text" maxlength="4000" required placeholder="Введіть текст нотатки"></textarea><div class="actions"><small>До 4000 символів</small><button class="save" type="submit">Зберегти</button></div></form></section><section class="journal"><header><h3>Останні нотатки</h3><button class="refresh" type="button">Оновити список</button></header><p class="error" role="alert"></p><div class="notes" aria-live="polite"></div></section></div>';
    this.panel.querySelector("form")!.addEventListener("submit", async event => {
      event.preventDefault();
      const textarea = this.panel.querySelector("textarea")!;
      const save = this.panel.querySelector<HTMLButtonElement>(".save")!;
      if (save.disabled) return;
      if (!textarea.value.trim()) { this.report("Введіть текст нотатки."); return; }
      save.disabled = true;
      textarea.readOnly = true;
      try {
        await this.client.invoke<Note>("create", {text: textarea.value});
        textarea.value = "";
        await this.loadNotes();
      } catch (e) { this.report(e); }
      finally { save.disabled = false; textarea.readOnly = false; }
    });
    this.panel.querySelector(".refresh")!.addEventListener("click", () => void this.loadNotes());
    void this.loadNotes();
  }

  private async loadNotes() {
    const version = ++this.latestRequest;
    this.report("");
    try {
      const notes = await this.client.invoke<Note[]>("list");
      if (version !== this.latestRequest) return;
      const list = document.createElement("ul");
      for (const note of notes) {
        const item = document.createElement("li");
        const content = document.createElement("p");
        content.textContent = note.text;
        const time = document.createElement("time");
        time.dateTime = note.createdAt;
        time.textContent = this.timeFormat.format(new Date(note.createdAt));
        item.append(content, time);
        list.append(item);
      }
      const target = this.panel.querySelector(".notes")!;
      if (notes.length) target.replaceChildren(list);
      else target.innerHTML = '<p class="empty">Поки немає нотаток.</p>';
    } catch (e) { if (version === this.latestRequest) this.report(e); }
  }

  private report(value: unknown) {
    this.panel.querySelector(".error")!.textContent = value instanceof Error ? value.message : String(value);
  }
}

customElements.define("ac-notes", NotesPanel);
export {};
