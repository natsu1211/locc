import { t } from "./i18n.js";
import { $, button, close, dialog, el } from "./ui.js";

const apple = /Mac|iPhone|iPad/.test(navigator.platform);
const command = apple ? "⌘" : "Ctrl";
const alternate = apple ? "⌥" : "Alt";

function showShortcuts() {
    const body = dialog(t("shortcuts"));
    function section(title, rows) {
        const group = el("div",null,"shortcuts");
        group.append(el("h3",t(title)));
        for (const [key,...keys] of rows) {
            const row = el("div",null,"row");
            row.append(el("span",t(key),"grow"));
            for (const value of keys) row.append(el("kbd",value));
            group.append(row);
        }
        body.append(group);
    }
    section("navigate",[
        ["search",command,"K"],
        ["previous",alternate,"↑"],
        ["next",alternate,"↓"],
        ["shortcutEdit","Enter"],
        ["shortcutFocus",command,"."],
        ["shortcutHelp",command,"/"]
    ]);
    const separate = $("reviewEnabled").checked;
    section("editing",[
        ["shortcutSave",command,"S"],
        [separate ? "shortcutApprove" : "finishTranslation",command,"Shift","Enter"]
    ]);
    body.append(el("p",t(separate ? "shortcutNote" : "translationShortcuts"),"muted"));
    $("dialogActions").replaceChildren(button(t("close"),close));
}

export function setupShortcuts() {
    $("shortcuts").onclick = showShortcuts;
    $("searchShortcut").textContent = command + " K";
    document.addEventListener("keydown", event => {
        if (event.defaultPrevented || event.isComposing || $("modal").open || $("definitionDialog").open) return;
        const key = event.key.toLowerCase();
        const mod = event.ctrlKey || event.metaKey;
        const focused = $("shell").classList.contains("reviewing");
        if (mod && key === "k") {
            event.preventDefault();
            if (focused) $("focusReview").click();
            $("side").classList.remove("open");
            $("query").focus();
            $("query").select();
            return;
        }
        if (mod && key === "/") {
            event.preventDefault();
            showShortcuts();
            return;
        }
        if ($("editor").hidden) return;
        let action;
        if (key === "escape" && focused || mod && key === ".") {
            action = "focusReview";
        } else if (event.altKey && !mod && (key === "arrowup" || key === "arrowdown")) {
            action = key === "arrowup" ? "prev" : "next";
        } else if (mod && (key === "s" || key === "enter") && event.target.matches("#text-current, #text-review, #comment")) {
            if (key === "enter" && event.shiftKey) {
                action = $("complete").hidden ? "approve" : "complete";
            } else {
                action = $("save").hidden ? "syncReview" : "save";
            }
        } else {
            return;
        }
        // The buttons own enablement and conflict checks.
        event.preventDefault();
        if (!event.repeat && !$(action).hidden) $(action).click();
    });
}
