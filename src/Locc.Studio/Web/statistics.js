import { language, number, providerName, t } from "./i18n.js";
import { $, api, button, close, dialog, el, handle, icon, option } from "./ui.js";

const checks = "ai/source-checks";
const severities = ["error","warning","info"];
const states = {completed:"complete",failed:"failed",cancelled:"cancelled"};
let editSource, latest, revision = 0;

export function refreshStatisticsLabel() {
    const count = latest?.remaining ?? 0;
    const badge = $("sourceCheckCount");
    badge.hidden = !count;
    badge.textContent = count > 99 ? "99+" : count ? number(count) : "";
    const label = [t("statistics"),count && t("pendingSourceCount",{count})].filter(Boolean).join(" · ");
    $("calibration").title = label;
    $("calibration").setAttribute("aria-label",label);
}

export async function refreshSourceChecks() {
    const request = ++revision;
    const {runs} = await api(checks);
    if (request === revision) {
        latest = runs[0];
        refreshStatisticsLabel();
    }
    return runs;
}

export function setupStatistics(edit) {
    editSource = edit;
    $("calibration").onclick = () => handle(openStatistics);
    handle(refreshSourceChecks);
}

function control(type, id, label) {
    const node = el(type);
    node.id = id;
    node.setAttribute("aria-label",t(label));
    return node;
}

async function translations(root) {
    const host = el("section",null,"translation-stats");
    root.replaceChildren(host);
    const rows = await api("calibration");
    if (!rows.length) {
        host.append(el("h3",t("noSuggestions")),el("p",t("statsEmpty"),"muted"));
        return;
    }
    const totals = el("div",null,"review-totals");
    for (const [key,field] of [["unchanged","approved"],["corrected","corrected"],["declined","rejected"],
        ["adopted","accepted"],["unreviewed","unreviewed"]]) {
        const item = el("div",null,"muted");
        item.dataset.total = key;
        item.append(t(key),el("strong",number(rows.reduce((total,row)=>total + row[field],0))));
        totals.append(item);
    }
    const table = el("table");
    const header = el("tr");
    for (const key of ["language","tier","model","prompt","unchanged","corrected","declined","adopted","unreviewed","severityHeader"]) {
        header.append(el("th",t(key)));
    }
    table.append(header);
    for (const r of rows) {
        const tr = el("tr");
        const severity = severities.map(key => number(r.severity[key])).join(" / ");
        for (const value of [language(r.locale),r.tier,r.model,r.prompt || "—",r.approved,r.corrected,r.rejected,r.accepted,r.unreviewed,severity]) {
            tr.append(el("td",value));
        }
        table.append(tr);
    }
    const scroll = el("div",null,"review-breakdown");
    scroll.tabIndex = 0;
    scroll.append(table);
    host.append(totals,el("p",t($("reviewEnabled").checked ? "statsNote" : "singleStageStats"),"muted"),scroll);
}

function runLabel(run) {
    const time = new Date(run.startedAt).toLocaleString(document.documentElement.lang,{hourCycle:"h23"});
    const provider = providerName(run.provider);
    return [time,provider,run.status !== "completed" && t(states[run.status])].filter(Boolean).join(" · ");
}

function finding(issue) {
    const row = el("div",null,"inspection-issue");
    const title = el("div",null,"row");
    title.append(el("span",t(issue.severity),"inspection-level " + issue.severity),el("code",issue.code,"muted"));
    row.append(title,el("p",issue.message));
    if (issue.suggestion) {
        const suggestion = el("div",null,"inspection-advice");
        suggestion.append(el("strong",t("sourceAdvice")),el("p",issue.suggestion));
        row.append(suggestion);
    }
    return row;
}

function sourceResults(root, run) {
    const view = el("section",null,"source-report");
    const summary = el("div",null,"row");
    summary.id = "checkSummary";
    summary.setAttribute("role","status");
    const search = control("input","checkSearch","checkSearch");
    search.type = "search";
    search.placeholder = t("checkSearch");
    const severity = control("select","checkSeverity","checkSeverity");
    const pending = el("input");
    pending.type = "checkbox";
    pending.id = "pendingChecks";
    const label = el("label");
    label.append(pending,t("onlyPendingChecks"));
    const tools = el("div",null,"row check-tools");
    tools.append(search,severity,label);
    const workspace = el("div",null,"check-workspace");
    const list = control("div","checkList","checkMessages");
    list.setAttribute("role","group");
    const right = el("section",null,"check-reader");
    const details = el("div");
    details.id = "checkDetails";
    details.tabIndex = 0;
    const actions = el("div",null,"row check-actions");
    actions.hidden = true;
    const position = el("span",null,"muted");
    const previous = button("",()=>select(index-1),"icon compact");
    const next = button("",()=>select(index+1),"icon compact");
    for (const [btn,direction,key] of [[previous,"up","previous"],[next,"down","next"]]) {
        btn.append(icon(direction));
        btn.title = t(key);
        btn.setAttribute("aria-label",btn.title);
    }
    const confirm = button("",toggle,"primary");
    confirm.id = "confirmFinding";
    confirm.title = t("confirmFindingHint");
    actions.append(previous,position,next,el("span",null,"grow"),confirm);
    right.append(details,actions);
    workspace.append(list,right);
    view.append(summary,tools,workspace);
    root.replaceChildren(view);

    let items = [], filtered = [], index = 0;
    function counts() {
        summary.replaceChildren(el("b",t("checkSummary",{done:run.checkedCount,total:run.total,issues:run.issueCount})),
            el("span",t("pendingSourceCount",{count:run.remaining}),run.remaining ? "remaining" : "seen"));
        if (run.status !== "completed") summary.append(el("span",t("checkIncomplete"),"warning"));
        if (latest?.id === run.id) {
            latest.remaining = run.remaining;
            refreshStatisticsLabel();
        }
    }
    function select(target) {
        const item = filtered[target];
        actions.hidden = !item;
        if (!item) {
            const done = pending.checked && !run.remaining;
            details.replaceChildren(el("p",t(done ? "checksDone" : "noMatchingChecks"),"muted"));
            return;
        }
        list.children[index]?.setAttribute("aria-pressed","false");
        index = target;
        const btn = list.children[index];
        btn.setAttribute("aria-pressed","true");
        btn.scrollIntoView({block:"nearest",inline:"nearest"});
        previous.disabled = index === 0;
        next.disabled = index === filtered.length-1;
        position.textContent = number(index+1) + " / " + number(filtered.length);
        confirm.setAttribute("aria-pressed",String(item.confirmed));
        confirm.classList.toggle("primary",!item.confirmed);
        confirm.replaceChildren(icon(item.confirmed ? "undo" : "check"),t(item.confirmed ? "undoFinding" : "confirmFinding"));
        const head = el("div",null,"row inspection-heading");
        head.append(el("strong",item.currentKey ?? item.key,"mono grow"));
        if (item.id) {
            const edit = button(t("inspectSource"),async () => {
                const saved = await editSource(item.id);
                if (saved && view.isConnected) await load(item.key);
            },"quiet");
            edit.prepend(icon("edit"));
            edit.id = "inspectSource";
            head.append(edit);
        }
        details.replaceChildren(head);
        if (!item.id) details.append(el("p",t("sourceMissing"),"warning"));
        else {
            if (item.currentKey !== item.key) details.append(el("p",t("checkedKey",{key:item.key}),"muted"));
            if (item.changed) details.append(el("p",t("sourceUpdated"),"warning"));
            if (item.legacy) details.append(el("p",t("legacyCheck"),"muted"));
            details.append(el("p",item.source,"inspection-text"));
        }
        // Confirmation covers the whole message, so keep every finding visible.
        const matches = issue => issue.severity === severity.value;
        const issues = severity.value ? item.issues.toSorted((a,b)=>matches(b)-matches(a)) : item.issues;
        for (const issue of issues) details.append(finding(issue));
        details.scrollTop = 0;
    }
    function filter(prefer = null) {
        const query = search.value.trim().toLowerCase();
        filtered = items.filter(item => {
            if (pending.checked && item.confirmed) return false;
            if (severity.value && !item.issues.some(issue => issue.severity === severity.value)) return false;
            return !query || [item.key,item.currentKey,item.source,...item.issues.flatMap(i=>[i.code,i.message,i.suggestion])]
                .some(value=>value?.toLowerCase().includes(query));
        });
        list.replaceChildren(...filtered.map((item,i) => {
            const name = item.currentKey ?? item.key;
            const btn = button("",()=>select(i));
            btn.setAttribute("aria-pressed","false");
            btn.title = name;
            const level = item.confirmed ? "seen" : item.issues[0].severity;
            const marker = el("span",null,"check-marker " + level);
            marker.setAttribute("aria-label",t(item.confirmed ? "checkSeen" : level));
            if (item.confirmed) marker.append(icon("check"));
            btn.append(marker,el("span",name,"mono truncate"),el("span",number(item.issues.length),"muted"));
            return btn;
        }));
        const found = prefer ? filtered.findIndex(item=>item.key === prefer) : 0;
        select(found >= 0 ? found : Math.max(0,Math.min(index,filtered.length-1)));
    }
    async function toggle() {
        const item = filtered[index];
        confirm.disabled = true;
        try {
            const confirmed = !item.confirmed;
            const response = await api(checks + "/" + run.id + "/confirm",{key:item.key,confirmed});
            item.confirmed = confirmed;
            run.remaining = response.remaining;
            counts();
            filter(filtered[index]?.key);
        } finally {
            confirm.disabled = false;
        }
    }
    async function load(prefer) {
        const data = await api(checks + "/" + run.id);
        if (!view.isConnected) return;
        run.remaining = data.remaining;
        counts();
        items = data.items;
        if (!items.length) {
            const clean = run.status === "completed" && run.checkedCount === run.total;
            view.replaceChildren(summary,el("p",t(clean ? "checkClean" : "checkNoResults"),"check-empty"));
            return;
        }
        const count = {error:0,warning:0,info:0};
        const rank = issue => severities.indexOf(issue.severity);
        for (const item of items) {
            for (const issue of item.issues) count[issue.severity]++;
            item.issues.sort((a,b)=>rank(a)-rank(b));
        }
        items.sort((a,b)=>rank(a.issues[0])-rank(b.issues[0]));
        const selected = severity.value;
        severity.replaceChildren(option(t("allSeverities"),""),
            ...severities.map(key=>option(t(key) + " · " + number(count[key]),key)));
        severity.value = selected;
        filter(prefer);
    }
    search.oninput = severity.onchange = pending.onchange = () => filter();
    return load();
}

export async function openStatistics(runId) {
    const body = dialog(t("statistics"),true);
    const shell = el("div",null,"statistics");
    const tabs = el("div",null,"row stats-tabs");
    const content = el("div",null,"stats-content");
    const source = button(t("lint"),()=>show(true),"quiet");
    source.id = "sourceStats";
    const translation = button(t("translationStats"),()=>show(false),"quiet");
    translation.id = "translationStats";
    const history = control("select","checkHistory","checkHistory");
    source.disabled = translation.disabled = true;
    history.hidden = true;
    content.append(el("p",t("logLoading"),"muted"));
    tabs.append(source,translation,history);
    shell.append(tabs,content);
    body.append(shell);
    const hint = el("span",t("seenHint"),"muted grow");
    hint.hidden = true;
    $("dialogActions").replaceChildren(hint,button(t("close"),close));
    const runs = await refreshSourceChecks();
    if (!shell.isConnected) return;
    source.disabled = translation.disabled = false;
    history.replaceChildren(...runs.map(run=>option(runLabel(run),run.id)));
    if (runId) history.value = runId;
    function show(showChecks) {
        source.setAttribute("aria-pressed",String(showChecks));
        translation.setAttribute("aria-pressed",String(!showChecks));
        history.hidden = !showChecks || !runs.length;
        const run = runs.find(item=>item.id === history.value);
        hint.hidden = !showChecks || !run?.issueCount;
        if (!showChecks) return translations(content);
        if (!run) return content.replaceChildren(el("p",t(runId ? "checkRemoved" : "checkEmpty"),"check-empty"));
        return sourceResults(content,run);
    }
    history.onchange = () => handle(()=>show(true));
    return show(!!runId || !!runs.length);
}
