customElements.define("ac-reference-fixture", class extends HTMLElement {
    connectedCallback() {
        if (!this.client?.isFeatureVisible) { this.textContent = "Оновіть сторінку для роботи з довідником."; return; }
        this.addEventListener("admincore-access", this.render);
        this.render();
    }
    disconnectedCallback() { this.removeEventListener("admincore-access", this.render); }
    render = () => {
        this.replaceChildren();
        const heading = document.createElement("h2");
        heading.textContent = "Довідник приміщень";
        this.append(heading);
        if (this.client.isFeatureVisible("reference-fixture.room-list")) {
            const button = document.createElement("button");
            button.className = "button";
            button.textContent = "Показати приміщення";
            button.onclick = async () => {
                try {
                    const items = await this.client.invoke("list");
                    this.querySelector("ul")?.remove();
                    const list = document.createElement("ul");
                    for (const room of items) {
                        const li = document.createElement("li");
                        li.textContent = room.displayName;
                        list.append(li);
                    }
                    this.append(list);
                } catch { button.textContent = "Повторити завантаження"; }
            };
            this.append(button);
        }
    };
});
