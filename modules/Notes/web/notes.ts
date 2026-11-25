interface Note { id: number; text: string; createdAt: string }

const styles = `
  :host { display: block; color: #18373a; }
  * { box-sizing: border-box; }
  section { background: white; border: 1px solid #cedad7; border-radius: .75rem; margin-bottom: 1.2rem; padding: clamp(1rem, 2.5vw, 1.6rem); }
  h2 { font-size: 1.18rem; font-weight: 640; margin: 0; }
  form { display: grid; gap: .85rem; }
  label { font-weight: 630; font-size: 1.18rem; }
  textarea { min-height: 6rem; resize: vertical; width: 100%; padding: .8rem; border: 1px solid #adbfba; border-radius: .45rem; font: inherit; line-height: 1.5; }
  textarea::placeholder { color: #677d79; }
  .actions, header { display: flex; align-items: center; justify-content: space-between; gap: .75rem; flex-wrap: wrap; }
  button { border-radius: .45rem; border: 1px solid #b7c9c5; background: white; color: #174941; font: inherit; font-weight: 600; padding: .6rem .95rem; cursor: pointer; }
  button:hover { background: #eff6f2; }
  button:focus-visible, textarea:focus-visible { outline: 3px solid #138c81; outline-offset: 3px; }
  button:disabled { opacity: .65; cursor: wait; }
  .save { background: #03675a; color: white; border-color: #03675a; }
  .save:hover { background: #04574d; }
  small, time, .empty { color: #546c6c; }
  .error { color: #9c302a; }
  .error:empty { display: none; }
  ul { list-style: none; padding: 0; margin: .9rem 0 0; }
  li { padding: 1rem 0; border-top: 1px solid #e2e9e7; }
  li:last-child { padding-bottom: 0; }
  li p { margin: 0 0 .45rem; white-space: pre-wrap; overflow-wrap: anywhere; line-height: 1.5; }
  time { font-size: .85rem; }
  :host { color:var(--ac-text,#282125); }
  section,textarea,button { color:var(--ac-text,#282125);background:var(--ac-panel,#fff);border-color:var(--ac-border,#dfd7da); }
  textarea::placeholder,small,time,.empty { color:var(--ac-muted,#675a62); }
  button:hover { background:var(--ac-soft,#f5e6eb); }
  .save,.save:hover { background:#800020;color:white;border-color:#800020; }
  .error {color:var(--ac-accent,#800020);} li{border-color:var(--ac-border,#dfd7da);}
`;

class NotesPanel extends HTMLElement implements AdminCoreModuleElement {
  client!: AdminCoreModuleClient;
  private readonly panel = this.attachShadow({mode: "open"});
  private latestRequest = 0;
  private readonly timeFormat = new Intl.DateTimeFormat("uk-UA", {dateStyle: "medium", timeStyle: "short"});

  connectedCallback() {
    this.panel.innerHTML = '<style>' + styles + '</style><section><form><label for="note-text">Нова нотатка</label><textarea id="note-text" maxlength="4000" required placeholder="Введіть текст нотатки"></textarea><div class="actions"><small>До 4000 символів</small><button class="save" type="submit">Зберегти</button></div></form></section><section><header><h2>Останні нотатки</h2><button class="refresh" type="button">Оновити список</button></header><p class="error" role="alert"></p><div class="notes" aria-live="polite"></div></section>';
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
