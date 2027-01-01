import { $, handle } from "./ui.js";

export function setupAutosave(state,save) {
    const checkbox = $("autosave");
    const preference = "locc.studio.autosave=1";
    let timer, composing;

    function tick() {
        if (!state.dirty || $("save").disabled || state.conflict || state.autosave === "paused") return;
        if (composing?.isConnected || $("modal").open || $("definitionDialog").open) return;
        handle(save);
    }

    function schedule() {
        clearInterval(timer);
        const available = state.item?.state === "pending";
        $("autosaveOption").hidden = !available;
        if (available && checkbox.checked) timer = setInterval(tick,10000);
    }

    checkbox.checked = document.cookie.split("; ").includes(preference);
    checkbox.onchange = () => {
        document.cookie = preference + "; Path=/; SameSite=Strict; Max-Age=" + (checkbox.checked ? 31536000 : 0);
        schedule();
    };
    document.addEventListener("compositionstart",event => composing = event.target);
    document.addEventListener("compositionend",() => composing = null);
    return schedule;
}
