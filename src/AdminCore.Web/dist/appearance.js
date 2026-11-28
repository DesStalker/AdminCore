import { element, icon } from "./ui.js";
export function setTheme(theme) {
    document.documentElement.dataset.theme = theme;
    localStorage.setItem("admincore.theme", theme);
}
export function appearanceChoices() {
    const section = element("section", "", "surface appearance-section");
    section.append(element("h2", "Оформлення"));
    const choices = element("div", "", "theme-choices");
    choices.setAttribute("role", "radiogroup");
    choices.setAttribute("aria-label", "Тема оформлення");
    for (const theme of ["light", "dark"]) {
        const label = element("label", "", "theme-option");
        const control = element("input");
        control.type = "radio";
        control.name = "appearance";
        control.value = theme;
        control.checked = document.documentElement.dataset.theme === theme;
        control.onchange = () => { if (control.checked)
            setTheme(theme); };
        const preview = element("span", "", "theme-preview " + theme);
        preview.setAttribute("aria-hidden", "true");
        const rail = element("span", "", "preview-rail");
        const main = element("span", "", "preview-main");
        rail.append(element("i"), element("i"), element("i"));
        main.append(element("i"), element("i"), element("i"));
        preview.append(rail, main);
        const caption = element("span", "", "theme-caption");
        caption.innerHTML = icon(theme === "light" ? "sun" : "moon", 16);
        caption.append(theme === "light" ? "Світла" : "Темна");
        label.append(control, preview, caption);
        choices.append(label);
    }
    section.append(choices);
    return section;
}
