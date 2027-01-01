import { language, providerName, t } from "./i18n.js";
import { openActivity } from "./activity.js";
import { $, api, button, close, dialog, editor, el, field, handle, isFinal, notice, option, slotIssues, toast } from "./ui.js";

let app;
let selectedProvider;

function actions(...buttons) {
    $("dialogActions").replaceChildren(...buttons);
}
function select(entries, selected) {
    const control = el("select");
    for (const [value,text] of Object.entries(entries)) control.add(option(text,value));
    if (selected) control.value = selected;
    return control;
}
function section(title, text) {
    const box = el("div");
    box.append(el("h3",title),el("div",text,"box-text"));
    return box;
}
export function conflict(state, slot, latest, reload) {
    state.conflict = true;
    const item = state.item;
    // Reopening the comparison after "Keep editing" must capture both current inputs together.
    const compared = state.dirty ? "current" : slot;
    const field = editor();
    const text = field.value !== field.dataset.saved ? field.value : item[compared]?.text ?? "";
    const comment = $("comment").value;
    const body = dialog(t("conflict"),true);
    body.append(el("p",t("conflictNote")));
    body.append(section(t("localEdit"),text));
    body.append(section(t("diskVersion"),latest?.[compared]?.text ?? t("itemMissing")));
    if (state.useCandidate && latest && item.candidate.snapshot !== latest.candidate?.snapshot) {
        body.append(section(t("diskCandidate"),latest.candidate?.text ?? t("itemMissing")));
    }
    if (state.useCandidate && latest?.status?.candidate?.needsReview) {
        body.append(el("p",t("outdatedSuggestion")));
    }
    if (comment || latest?.comment || item.comment) {
        body.append(section(t("localComment"),comment));
        body.append(section(t("diskComment"),latest?.comment ?? ""));
    }
    if (latest?.source !== item.source && latest?.source) {
        body.append(section(t("latestSource"),latest.source));
    }
    const copy = button(t("copyEdit"),async () => {
        const parts = text ? [text] : [];
        if (comment) parts.push(t("comment") + "\n" + comment);
        await navigator.clipboard.writeText(parts.join("\n\n"));
        copy.textContent = t("copied");
    });
    actions(copy,button(t("keepEdit"),close),button(t("discardReload"),async () => {
        close();
        state.dirty = false;
        await reload();
    },"primary"));
    notice("saveStopped",() => {
        if (state.item !== item) return toast("reviewChanged");
        conflict(state,slot,latest,reload);
    },"differences");
}

function clearTranslation() {
    const {item} = app.state;
    const body = dialog(t("confirmClear"));
    body.append(el("strong",item.key,"mono"),el("p",t("clearWarning",{language:language(item.locale)})));
    actions(button(t("cancel"),close),button(t("deleteTranslation"),async () => {
        close();
        if (app.state.item !== item) return toast("reviewChanged");
        await app.write("clear-translation");
    },"destructive"));
}

function remarks() {
    const state = app.state;
    const item = state.item;
    const body = dialog(t("notes"));
    const reason = el("input");
    reason.value = state.reason;
    const severity = select({"":t("notRated"),info:t("info"),warning:t("warning"),error:t("error")},state.severity);
    body.append(field(t("reason"),reason),field(t("severity"),severity),
        el("p",t("notesHelp"),"muted"));
    actions(button(t("cancel"),close),button(t("applyNotes"),() => {
        close();
        if (state.item !== item) return toast("reviewChanged");
        state.reason = reason.value;
        state.severity = severity.value;
        $("remarks").classList.toggle("active",!!(state.reason || state.severity));
    },"primary"));
}

function findings(item,slot) {
    const entries = [];
    if (item.status?.[slot]?.sealValid === false) entries.push(el("p",t("invalidProof"),"danger"));
    for (const [index,issue] of slotIssues(item,slot).entries()) {
        const box = section((issue.resolved ? t("handled") + " · " : "") + issue.code + " · " + t(issue.severity),issue.message);
        if (issue.suggestion) box.append(el("p",issue.suggestion,"muted"));
        if (!issue.resolved) {
            const resolve = button(t("resolve"),async () => {
                close();
                if (app.state.item !== item) return toast("reviewChanged");
                await app.write("resolve",{slot,issue:index});
            });
            resolve.disabled = app.state.dirty || app.state.busy;
            box.append(resolve);
        }
        entries.push(box);
    }
    for (const d of item.diagnostics) {
        // Source diagnostics have no translation slot and stay with the source context.
        if ((d.slot === "candidate") !== (slot === "candidate")) continue;
        entries.push(section(d.code + " · " + d.line + ":" + d.column,d.message));
    }
    return entries;
}

function context() {
    const {item} = app.state;
    const issues = findings(item,"current");
    const body = dialog(t(issues.length ? "detailsTitle" : "details"));
    body.append(el("strong",item.key,"mono message-key"));
    if (item.desc) body.append(section(t("fieldDescription"),item.desc));
    if (item.screen) body.append(section(t("screen"),item.screen));
    if (item.terms.length) body.append(section(t("terms"),item.terms.map(term =>
        term.source + " → " + term.forms.join(" / ") + " · " + t(term.policy)).join("\n")));
    if (item.neighbors.length) {
        const nearby = el("div",null,"nearby");
        nearby.append(el("h3",t("nearby")));
        for (const neighbor of item.neighbors) {
            const text = el("div",null,"box-text");
            text.append(el("div",neighbor.key,"mono muted"),el("div",neighbor.source));
            nearby.append(text);
        }
        body.append(nearby);
    }
    body.append(...issues);
    if (body.childElementCount === 1) body.append(el("p",t("noContext"),"muted"));
    actions(button(t("close"),close));
}

function candidate() {
    const {item} = app.state;
    const body = dialog(t("candidate"));
    const text = el("div",item.candidate.text,"box-text");
    text.id = "proposalText";
    text.lang = item.locale;
    text.dir = "auto";
    body.append(el("strong",item.key,"mono message-key"),text,...findings(item,"candidate"));
    function decision(action,style) {
        const control = button(t(action),async () => {
            close();
            if (app.state.item !== item) return toast("reviewChanged");
            await app.write(action,{slot:"candidate",text:item.candidate.text});
        },style);
        control.id = action;
        control.disabled = app.state.dirty || app.state.busy || action === "accept" && isFinal(item);
        return control;
    }
    actions(button(t("close"),close),decision("reject","danger"),decision("accept","primary"));
}

function providerPicker(providers) {
    const picker = el("select");
    picker.id = "aiProvider";
    function group(label,entries) {
        const options = el("optgroup");
        options.label = t(label);
        for (const id of Object.keys(entries)) {
            options.append(option(providerName(id),id));
        }
        picker.append(options);
    }
    group("headlessProviders",providers.headless);
    group("apiProviders",providers.api);
    const ready = Object.keys(providers.availability).filter(id => providers.availability[id] === "ready");
    // The dialog opens with translation selected.
    const preferred = selectedProvider || ready.find(id => !providers.missingModels[id]?.includes("translate")) || ready[0];
    if (preferred) picker.value = preferred;
    return picker;
}

function confirmJob(result, role, range, provider, locale) {
    const popup = $("jobConfirmation");
    const included = result.results.filter(row => row.status === "planned");
    const count = included.length;
    const excluded = result.results.length - count;
    const name = provider.selectedOptions[0].textContent;
    const details = [role.selectedOptions[0].textContent];
    if (locale) details.push(language(locale));
    details.push(range.selectedOptions[0].textContent,name);
    if (excluded) details.push(t("jobExcluded",{count:excluded}));
    $("jobCount").textContent = t(count === 1 ? "jobSingle" : "jobSummary",{count});
    $("jobDetails").textContent = details.join(" · ");
    const keys = range.value === "all" ? [] : included.slice(0,8).map(row => row.key);
    if (keys.length && count > keys.length) keys.push("…");
    $("jobKeys").textContent = keys.join("\n");
    const canRun = count > 0 && !!result.confirmation;
    const empty = role.value === "review" ? "reviewEmpty" : "jobEmpty";
    const send = provider.value === "custom-cli" ? "jobCustom" : result.localRelays.includes(provider.value) ? "jobRelay" : "jobSend";
    $("jobHint").textContent = t(!count ? empty : canRun ? send : "jobPreviewOnly",{provider:name});
    $("confirmJob").hidden = !canRun;
    $("cancelJobStart").textContent = t(canRun ? "cancel" : "close");
    // Escape leaves returnValue unchanged, including after a previous successful confirmation.
    popup.returnValue = "";
    popup.showModal();
    return new Promise(resolve => {
        popup.addEventListener("close",() => resolve(canRun && popup.returnValue === "confirm"),{once:true});
    });
}

async function ai() {
    const initial = await api("ai");
    if (initial.running) return openActivity();
    const state = app.state;
    const body = dialog(t("ai"));
    const tasks = {translate:t("translate")};
    if (state.page.reviewEnabled) tasks.review = t("reviewExisting");
    tasks["lint-source"] = t("lint");
    const role = select(tasks);
    role.id = "aiTask";
    const range = el("select");
    range.id = "aiScope";
    if (state.checked.size) range.add(option(t("selectedMessages",{count:state.checked.size}),"selected"));
    if (state.item) range.add(option(t("currentMessage"),"current"));
    range.add(option(t("project"),"all"));
    const provider = providerPicker(initial.providers);
    const fields = el("div",null,"ai-fields");
    const task = field(t("task",{language:language(state.locale)}),role);
    role.onchange = () => {
        const subject = role.value === "lint-source" ? t("source") : language(state.locale);
        task.firstChild.textContent = t("task",{language:subject});
        updateProvider();
    };
    fields.append(task,field(t("scope"),range));
    const note = el("div");
    note.id = "providerNote";
    note.setAttribute("role","status");
    body.append(fields,field(t("aiProvider"),provider),note);
    if (initial.report || initial.diagnostic) body.append(button(t("lastResults"),openActivity,"quiet"));
    let revision = 0;
    const start = button(t("startJob"),plan,"primary");
    start.id = "startJob";
    body.oninput = () => {
        revision++;
        body.querySelector(".failure")?.remove();
    };
    function updateProvider() {
        const id = provider.value;
        const settings = initial.providers;
        const status = settings.availability[id];
        const missing = settings.missingModels[id]?.includes(role.value);
        const ready = status === "ready" && !missing;
        const cli = id in settings.headless && id !== "custom-cli";
        const label = ready ? cli ? "cliInstalled" : "providerReady" : "previewOnly";
        let hint;
        if (missing) hint = "modelMissing";
        else if (id === "custom-cli") hint = ready ? "customHint" : "customSettings";
        else if (id === "custom-api") hint = ready ? "customApiHint" : "customApiSettings";
        else if (cli) {
            if (ready) hint = "cliHint";
            else hint = status === "E-AI-TOOL" ? "cliMissing" : status === "E-AI-CONTEXT" ? "cliContext" : "cliSettings";
        } else {
            hint = !ready ? "apiSettings" : settings.localRelays.includes(id) ? "relayHint" : "apiHint";
        }
        const name = id === "chatgpt" ? "OpenAI" : provider.selectedOptions[0].textContent;
        note.replaceChildren(el("strong",t(label)),el("p",t(hint,{provider:name})));
    }
    provider.onchange = () => {
        selectedProvider = provider.value;
        updateProvider();
    };
    updateProvider();
    async function plan() {
        const ids = range.value === "all" ? [] : range.value === "current" ? [state.item?.id].filter(Boolean) : [...state.checked];
        if (range.value !== "all" && !ids.length) throw new Error(t("selectFirst"));
        if (state.dirty) throw new Error(t("saveFirst"));
        const operation = role.value;
        const request = {operation, locale:operation === "lint-source" ? "" : state.locale, ids, dryRun:true};
        if (operation === "translate") request.draftOnly = true;
        const planned = revision;
        const active = () => start.isConnected && $("modal").open;
        body.querySelector(".failure")?.remove();
        start.disabled = true;
        start.textContent = t("countingJob");
        try {
            const result = await api("ai/plan?provider=" + provider.value,request);
            if (!active() || revision !== planned) return;
            initial.providers.availability = result.availability;
            initial.providers.missingModels = result.missingModels;
            initial.providers.localRelays = result.localRelays;
            updateProvider();
            start.textContent = t("startJob");
            const accepted = await confirmJob(result,role,range,provider,request.locale);
            if (!accepted || !active() || revision !== planned) return;
            await api("ai/start",{confirmation:result.confirmation});
            if (active()) await openActivity(true);
        } finally {
            start.textContent = t("startJob");
            start.disabled = false;
            if (active() && revision === planned) start.focus();
        }
    }
    actions(button(t("close"),close),start);
}

export function tools(bridge) {
    app = bridge;
    $("context").onclick = context;
    $("proposalHint").onclick = candidate;
    $("clearTranslation").onclick = clearTranslation;
    $("remarks").onclick = remarks;
    $("ai").onclick = () => handle(ai);
}
