import { t } from "./i18n.js";
import { $, api, button, el, field, icon, option } from "./ui.js";

function input(name, value, multiline = false) {
    const node = el(multiline ? "textarea" : "input", null, "argument-" + name);
    if (multiline) node.rows = 1;
    node.value = value;
    // Textareas normalize line breaks. Keep untouched original values when a different field changes.
    node.original = value;
    node.spellcheck = false;
    node.autocomplete = "off";
    return node;
}

function read(node) {
    return node.original?.replace(/\r\n?/g,"\n") === node.value ? node.original : node.value;
}

function select(name, choices, value, localize = false) {
    const node = el("select",null,"argument-" + name);
    for (const choice of choices) node.add(option(localize ? t(choice) : choice,choice));
    node.value = value;
    return node;
}

function removeButton(label, target) {
    const remove = button("", () => {
        target.remove();
        $("definitionFields").dispatchEvent(new Event("input"));
    },"icon danger");
    remove.append(icon("close"));
    remove.title = t(label);
    remove.setAttribute("aria-label",remove.title);
    return remove;
}

function list(name, items, title, prompt) {
    const rows = el("div");
    rows.className = "argument-values";
    rows.dataset.title = t(title);
    function append(value) {
        const row = el("div",null,"argument-value-row");
        const item = input(name,value,true);
        item.setAttribute("aria-label",t(title));
        row.append(item,removeButton("removeValue",row));
        rows.append(row);
        return item;
    }
    for (const value of items || []) append(value);
    const add = button(t(prompt),() => {
        append("").focus();
        $("definitionFields").dispatchEvent(new Event("input"));
    },"quiet add-" + name);
    add.prepend(icon("plus"));
    return {rows,add};
}

function addArgument(name = "", arg = {}) {
    const card = el("div",null,"argument-card");
    card.original = arg;
    const head = el("div",null,"argument-head");
    const key = input("name",name);
    const type = select("type",["string","int","enum","message"],arg.type || "string");
    const usage = select("usage",["required","optional","selector"],arg.usage || "required",true);
    head.append(field(t("argumentName"),key),field(t("argumentType"),type),
        field(t("argumentUsage"),usage),removeButton("removeArgument",card));
    const desc = input("desc",arg.desc || "",true);
    const values = list("value",arg.values,"argumentValues","addValue");
    const examples = list("example",arg.examples,"argumentExamples","addExample");
    const actions = el("div",null,"argument-actions");
    actions.append(values.add,examples.add);
    type.onchange = () => values.rows.hidden = values.add.hidden = type.value !== "enum";
    type.onchange();
    card.append(head,field(t("fieldDescription"),desc),values.rows,examples.rows,actions);
    $("argumentList").append(card);
    return key;
}

function argumentsFromForm() {
    const args = Object.create(null);
    for (const card of $("argumentList").children) {
        const value = name => read(card.querySelector(".argument-" + name));
        const values = name => Array.from(card.querySelectorAll(".argument-" + name),read);
        const name = value("name");
        if (!name || Object.hasOwn(args,name)) {
            card.querySelector(".argument-name").focus();
            throw new Error(t("argumentDuplicate"));
        }
        const arg = {type:value("type")};
        if (value("usage") !== "required" || card.original.usage) arg.usage = value("usage");
        if (arg.type === "enum") arg.values = values("value");
        if (value("desc") || card.original.desc === "") arg.desc = value("desc");
        const examples = values("example");
        if (examples.length || card.original.examples?.length === 0) arg.examples = examples;
        args[name] = arg;
    }
    return args;
}

function describe(source) {
    const lines = [source.key,source.text,source.desc];
    for (const [name, arg] of Object.entries(source.args)) {
        lines.push(["$" + name,arg.type,t(arg.usage || "required"),arg.desc].filter(Boolean).join(" · "));
        if (arg.values) lines.push(t("argumentValues") + "  " + JSON.stringify(arg.values));
        if (arg.examples) lines.push(t("argumentExamples") + "  " + JSON.stringify(arg.examples));
    }
    return lines.join("\n");
}

function showError(error) {
    const d = error.diagnostic;
    const notice = $("definitionError");
    notice.textContent = d ? d.code + " · " + d.line + ":" + d.column + "  " + d.message : error.message;
    notice.hidden = false;
    notice.onclick = () => {
        if (!d) return;
        const field = $("definitionText");
        const offset = field.value.split("\n").slice(0,d.line - 1).reduce((n,line) => n + line.length + 1,0);
        field.focus();
        field.setSelectionRange(offset + d.column - 1,offset + d.column);
    };
}

// A separate modal keeps the active translation and its review token intact while editing the source.
export async function editDefinition(id, locale) {
    const dialog = $("definitionDialog");
    const fields = $("definitionFields");
    const save = $("saveDefinition");
    const conflict = $("definitionConflict");
    const key = $("definitionKey");
    const text = $("definitionText");
    const desc = $("definitionDesc");
    const create = !id;
    let original, openedArgs, result, dirty = false, saving = false;
    const done = new Promise(resolve => dialog.onclose = () => resolve(result));
    function update() {
        fields.disabled = saving || !!original.generated;
        $("closeDefinition").disabled = $("cancelDefinition").disabled = saving;
        save.disabled = saving || !dirty || !conflict.hidden;
        save.textContent = t(saving ? "savingDefinition" : create ? "newMessage" : "saveDefinition");
    }
    function changed() {
        dirty = true;
        $("definitionError").hidden = true;
        update();
    }
    function fill(source) {
        key.value = source.key;
        text.value = text.original = source.text;
        text.rows = Math.min(8, Math.max(3, text.value.split("\n").length));
        text.setSelectionRange(0,0);
        text.scrollTop = 0;
        text.lang = $("definitionLanguage").textContent = source.sourceLocale;
        desc.value = desc.original = source.desc;
        $("argumentList").replaceChildren();
        for (const [name, arg] of Object.entries(source.args)) addArgument(name,arg);
    }
    function load(source) {
        original = source;
        dirty = false;
        fill(source);
        openedArgs = JSON.stringify(argumentsFromForm());
        $("generatedSource").hidden = !source.generated;
        $("cancelDefinition").textContent = t(source.generated ? "close" : "cancel");
        save.hidden = $("definitionHint").hidden = $("addArgument").hidden = !!source.generated;
        conflict.hidden = $("definitionError").hidden = true;
        update();
    }
    function compare(latest) {
        conflict.replaceChildren(el("strong",t("conflict")),el("p",t("definitionCompare")),
            el("div",describe(latest),"box-text"));
        const row = el("div",null,"row");
        row.append(button(t("useLatest"),() => {
            if (confirm(t("definitionDiscard"))) load(latest);
        }));
        if (!latest.generated) {
            const keep = button(t("keepDefinition"),() => {
                // Reapply only fields edited locally. An untouched key must follow an external rename.
                try {
                    const draft = {...latest};
                    if (key.value !== original.key) draft.key = key.value;
                    if (read(text) !== original.text) draft.text = read(text);
                    if (read(desc) !== original.desc) draft.desc = read(desc);
                    const args = argumentsFromForm();
                    if (JSON.stringify(args) !== openedArgs) draft.args = args;
                    load(latest);
                    fill(draft);
                    changed();
                } catch (error) {
                    showError(error);
                }
            },"primary");
            keep.id = "keepDefinition";
            row.append(keep);
        }
        conflict.append(row);
        conflict.hidden = false;
        conflict.scrollIntoView({block:"nearest"});
    }
    async function submit() {
        if (save.disabled || save.hidden) return;
        saving = true;
        update();
        try {
            const args = argumentsFromForm();
            result = await api("source",{edit:original.edit,key:key.value,text:read(text),desc:read(desc),args});
            dirty = false;
            dialog.close();
        } catch (error) {
            if (error.status === 409 && error.latest) {
                compare(error.latest);
            } else {
                showError(error.status === 409 ? new Error(t("definitionMissing")) : error);
            }
        } finally {
            saving = false;
            update();
        }
    }
    function cancel() {
        if (!saving && (!dirty || confirm(t("definitionDiscard")))) dialog.close();
    }
    function unloading(event) {
        if (dirty) {
            event.preventDefault();
            event.returnValue = "";
        }
    }
    $("definitionTitle").textContent = t(create ? "newMessage" : "editDefinition");
    $("addArgument").onclick = () => {
        addArgument().focus();
        changed();
    };
    fields.oninput = changed;
    $("cancelDefinition").onclick = $("closeDefinition").onclick = cancel;
    dialog.oncancel = event => {
        event.preventDefault();
        cancel();
    };
    dialog.onkeydown = event => {
        if (!event.isComposing && (event.metaKey || event.ctrlKey) && event.key.toLowerCase() === "s") {
            event.preventDefault();
            if (!event.repeat) save.click();
        }
    };
    save.onclick = submit;
    load(create ? {key:"",text:"",desc:"",args:{},edit:null,sourceLocale:locale} : await api("source/" + id));
    dialog.showModal();
    dialog.querySelector(".definition-body").scrollTop = 0;
    (create ? key : text).focus();
    window.addEventListener("beforeunload",unloading);
    await done;
    window.removeEventListener("beforeunload",unloading);
    return result;
}
