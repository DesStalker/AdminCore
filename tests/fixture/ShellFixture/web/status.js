class ShellFixtureStatus extends HTMLElement {
  async connectedCallback() {
    if (this.client.context.surface === "trigger") return;
    this.style.cssText = "display:block;padding:16px;color:var(--ac-text)";
    this.textContent = "Завантаження…";
    try {
      const result = await this.client.invoke("status");
      if (this.isConnected) this.textContent = result.label;
    } catch (error) {
      if (this.isConnected) this.textContent = error.message;
    }
  }
}
customElements.define("ac-shell-fixture", ShellFixtureStatus);
