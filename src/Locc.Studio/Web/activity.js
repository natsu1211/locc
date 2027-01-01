import { language, number, providerName, t } from "./i18n.js";
import { openStatistics, refreshSourceChecks } from "./statistics.js";
import { $, api, button, close, dialog, el, field, handle, icon, option } from "./ui.js";

const tasks = {translate:"translate",review:"reviewExisting","lint-source":"lint",eval:"logEval"};
const roles = {translator:"translate",reviewer:"reviewExisting",linter:"lint"};
const states = {running:"running",cancelled:"cancelled",completed:"complete",failed:"failed"};
const events = {
    started:"logStart",login:"logLogin",request:"logRequest",response:"logResponse",validate:"logValidate",
    cache:"logCache",retry:"logRetry",transport:"logTransport",exit:"logExit",write:"logWrite",draft:"logDraft",checked:"logChecked",
    issues:"logIssues",clean:"logClean","human-context":"logHuman",approved:"logApproved",matched:"logMatch",
    different:"logDifferent",completed:"logComplete",failed:"logFailed",cancelled:"logCancelled"
};
const hints = {
    "E-AI-AUTH":"logAuthHint","E-AI-CLI":"logCliHint","E-AI-TIMEOUT":"logTimeoutHint",
    "E-AI-BUDGET":"logBudgetHint","E-INPUT-CHANGED":"logChangedHint","E-CONFLICT":"logChangedHint",
    "E-AI-PROVIDER":"logHttpHint","E-AI-RESULT":"logResultHint","E-AI-CONFIG":"logSettingsHint"
};
let current, panel, timer, refreshJob;
let revision = 0;

function nameOf(run) {
    const provider = providerName(run.provider);
    return [provider,t(tasks[run.operation]),run.locale && language(run.locale)].filter(Boolean).join(" · ");
}

function timestamp(value, date = false) {
    const options = {hour:"2-digit",minute:"2-digit",second:"2-digit",hourCycle:"h23"};
    if (date) Object.assign(options,{year:"numeric",month:"2-digit",day:"2-digit"});
    return new Date(value).toLocaleString(document.documentElement.lang,options);
}

function elapsed(run) {
    const end = run.endedAt ? Date.parse(run.endedAt) : Date.now();
    const seconds = Math.max(0,Math.floor((end-Date.parse(run.startedAt))/1000));
    return [Math.floor(seconds/3600),Math.floor(seconds/60)%60,seconds%60].map(n=>String(n).padStart(2,"0")).join(":");
}

function metrics(run) {
    const items = [t("requests",{calls:run.calls,hits:run.cacheHits}),
        t("tokens",{input:run.inputTokens,output:run.outputTokens})];
    if (run.costUsd != null) items.push(t("cost",{amount:String(run.costUsd)}));
    return items;
}

function eventDetails(event) {
    const fields = [];
    if (Object.hasOwn(roles,event.role)) fields.push(t(roles[event.role]));
    if (event.key) fields.push(event.key);
    if (event.slot === "candidate" || event.slot === "current") fields.push(t(event.slot));
    if (event.count > 1) fields.push(t("logBatch",{count:event.count}));
    if (event.attempt > 1) fields.push(t("logAttempt",{count:event.attempt}));
    if (event.code) fields.push(event.code);
    if (event.exitCode != null) fields.push(t("logExitCode",{code:String(event.exitCode)}));
    if (event.httpStatus != null) fields.push("HTTP " + event.httpStatus);
    return fields.join(" · ");
}

function eventTitle(event) {
    if (event.kind === "failed" && !event.key) return t("failed");
    return Object.hasOwn(events,event.kind) ? t(events[event.kind]) : event.kind;
}

function problem(event) {
    return event.code || ["retry","exit","failed","different","issues","transport","human-context"].includes(event.kind);
}

function copyText(run) {
    // Copy the structured log only. Diagnostics and review suggestions may quote project or model text.
    const lines = [nameOf(run),run.id,run.startedAt,t(states[run.status]),t("elapsed",{time:elapsed(run)}),
        t("jobProcessed",{done:run.completed,total:run.total}),t("failedCount",{count:run.failed}),...metrics(run)];
    if (run.omitted) lines.push(t("logOmitted",{count:run.omitted}));
    for (const event of run.events) lines.push([event.at,eventTitle(event),eventDetails(event)].join("  ").trimEnd());
    return lines.join("\n");
}

export function refreshActivityLabel() {
    const badge = $("aiLogButton");
    const counter = $("aiLogStatus");
    const run = current?.activity;
    const running = current?.running;
    badge.dataset.state = run?.status ?? "";
    counter.hidden = !running;
    counter.textContent = running ? number(run.completed) + "/" + number(run.total) : "";
    const label = [t("jobLog"),run && t(states[run.status]),counter.textContent].filter(Boolean).join(" · ");
    badge.title = label;
    badge.setAttribute("aria-label",label);
}

function renderLog(run, filter) {
    const log = $("runLog");
    const follow = log.scrollHeight - log.scrollTop - log.clientHeight < 8;
    const rows = [];
    if (run.omitted) rows.push(el("p",t("logOmitted",{count:run.omitted}),"muted"));
    for (const event of run.events) {
        if (filter && !problem(event)) continue;
        const row = el("div",null,"log-entry");
        const kind = el("b",eventTitle(event));
        if (problem(event)) kind.className = event.kind === "retry" || event.kind === "issues" ? "warning" : "error";
        row.append(el("time",timestamp(event.at)),kind,el("span",eventDetails(event)));
        rows.push(row);
    }
    if (filter && !run.events.some(problem)) rows.push(el("p",t("noProblems"),"muted"));
    log.replaceChildren(...rows);
    if (follow) log.scrollTop = log.scrollHeight;
}

function findings(run, result) {
    const area = $("runFindings");
    area.replaceChildren();
    const lastError = run.events.findLast(event=>event.code);
    if (run.status === "failed" && lastError) {
        const http = run.events.findLast(event=>event.kind === "transport")?.httpStatus;
        const hint = http === 429 ? "logRateHint" : hints[lastError.code];
        if (hint) area.append(el("p",t(hint),"failure-hint"));
        else if (!result) area.append(el("p",lastError.code,"error"));
    }
    if (result?.diagnostic) area.append(el("p",result.diagnostic.message,"error"));
    for (const d of result?.report?.diagnostics ?? []) {
        area.append(el("p",[d.key,d.code,d.message].filter(Boolean).join(" · "),"error"));
    }
    for (const row of result?.report?.results ?? []) {
        if (!row.issues?.length) continue;
        const group = el("div");
        group.append(el("h3",row.key));
        for (const issue of row.issues) {
            group.append(el("p",t(issue.severity) + " · " + issue.message));
            if (issue.suggestion) group.append(el("p",issue.suggestion,"muted"));
        }
        area.append(group);
    }
}

function renderSummary(run) {
    $("runSummary").dataset.state = run.status;
    $("runState").replaceChildren(el("span",t(states[run.status])),el("b",nameOf(run)));
    $("runTime").textContent = t("elapsed",{time:elapsed(run)});
    $("runProgress").max = run.total || 1;
    $("runProgress").value = run.completed;
    $("runCounts").textContent = [t("jobProcessed",{done:run.completed,total:run.total}),
        t("failedCount",{count:run.failed})].join(" · ");
    $("runUsage").textContent = metrics(run).join(" · ");
    const step = run.events.at(-1);
    $("runStage").textContent = run.status === "running" && step
        ? [eventTitle(step),eventDetails(step)].filter(Boolean).join(" · ") : "";
}

function createPanel() {
    const body = dialog(t("jobProgress"),true);
    const root = el("div",null,"activity-panel");
    body.append(root);
    const history = el("select");
    history.id = "jobHistory";
    const card = el("div");
    card.id = "runSummary";
    const top = el("div",null,"row between");
    for (const id of ["runState","runTime"]) {
        const item = el("div");
        item.id = id;
        top.append(item);
    }
    card.append(top);
    for (const id of ["runProgress","runCounts","runStage","runUsage"]) {
        const item = el(id === "runProgress" ? "progress" : "div");
        item.id = id;
        card.append(item);
    }
    $("dialogActions").replaceChildren(button(t("close"),close));
    const loading = el("p",t("logLoading"),"muted");
    root.append(loading);
    const toolbar = el("div",null,"row log-tools");
    const filter = el("input");
    filter.type = "checkbox";
    filter.id = "errorsOnly";
    const copy = button(t("copyLog"),async () => {
        await navigator.clipboard.writeText(copyText(selected()));
        copy.replaceChildren(icon("check"),t("copied"));
        setTimeout(()=>copy.replaceChildren(icon("copy"),t("copyLog")),1600);
    });
    copy.prepend(icon("copy"));
    copy.id = "copyRunLog";
    copy.title = t("copyLogHint");
    const checkbox = el("label");
    checkbox.append(filter,t("errorsOnly"));
    toolbar.append(el("h3",t("eventLog"),"grow"),checkbox,copy);
    const log = el("div");
    log.id = "runLog";
    log.tabIndex = 0;
    log.setAttribute("aria-label",t("eventLog"));
    const issues = el("div");
    issues.id = "runFindings";

    const runs = new Map();
    let lastId, lastEvent, lastRunning, latest;
    const selected = () => runs.get(history.value);
    function draw() {
        const run = selected();
        const running = run.status === "running";
        if (run.id !== lastId || running !== lastRunning) {
            if (run.id !== lastId) {
                filter.checked = false;
                log.replaceChildren();
            }
            findings(run,run.id === current.activity?.id ? latest : null);
            const footer = $("dialogActions");
            if (running) {
                const cancel = button(t("cancelJob"),async () => {
                    cancel.disabled = true;
                    await api("ai/cancel?run=" + encodeURIComponent(run.id),{});
                },"danger");
                footer.replaceChildren(button(t("background"),close),cancel);
            } else {
                if (run.operation === "lint-source") {
                    const inspect = button(t("viewSourceCheck"),()=>openStatistics(run.id),"primary");
                    inspect.id = "viewSourceCheck";
                    inspect.prepend(icon("chart"));
                    footer.replaceChildren(button(t("close"),close),inspect);
                } else {
                    footer.replaceChildren(button(t("close"),close,"primary"));
                }
            }
        }
        renderSummary(run);
        const sequence = run.events.length + run.omitted;
        if (run.id !== lastId || sequence !== lastEvent) renderLog(run,filter.checked);
        lastId = run.id;
        lastEvent = sequence;
        lastRunning = running;
    }
    history.onchange = draw;
    filter.onchange = () => renderLog(selected(),filter.checked);
    function update(run, previous, result) {
        latest = result;
        if (run) runs.set(run.id,run);
        if (previous) {
            for (const entry of previous) {
                if (!runs.has(entry.id)) runs.set(entry.id,entry);
            }
        }
        if (!runs.size) {
            root.replaceChildren(el("h3",t("noJobs")),el("p",t($("reviewEnabled").checked ? "noJobsHint" : "singleStageJobs"),"muted"));
            return;
        }
        if (loading.isConnected) {
            root.replaceChildren(field(t("history"),history),card,issues,toolbar,log);
            $("runProgress").setAttribute("aria-labelledby","runCounts");
            $("runState").setAttribute("role","status");
        }
        if (previous || run?.status !== "running") {
            const chosen = history.value;
            history.replaceChildren(...Array.from(runs.values(),entry=>option(
                [timestamp(entry.startedAt,true),nameOf(entry),t(states[entry.status])].join(" · "),entry.id)));
            if (chosen) history.value = chosen;
        }
        draw();
    }
    return {root,update};
}

async function poll(loadHistory = false) {
    clearTimeout(timer);
    const call = ++revision;
    const view = panel?.root.isConnected && $("modal").open ? panel : null;
    const [state,history] = await Promise.all([
        api(view ? "ai/activity?details=true" : "ai/activity"),
        loadHistory ? api("ai/history") : null
    ]);
    if (call !== revision) return;
    const finished = current?.running && !state.running;
    if (state.running) state.activity.status = "running";
    if (!state.running && state.activity?.operation === "lint-source" &&
        (finished || state.activity.id !== current?.activity?.id)) handle(refreshSourceChecks);
    current = state;
    refreshActivityLabel();
    if (view) {
        const result = !state.running && state.activity ? await api("ai") : null;
        if (call !== revision || !view.root.isConnected || !$("modal").open) return;
        view.update(state.activity,history?.runs,result);
    }
    if (state.running) timer = setTimeout(()=>handle(poll),view ? 500 : 1500);
    else if (finished && !view && !$("modal").open) await refreshJob();
}

export async function openActivity(started = false) {
    const view = createPanel();
    const follow = started || current?.running;
    panel = view;
    $("modal").addEventListener("close",() => {
        if (panel !== view) return;
        panel = null;
        if (follow && !current?.running) handle(refreshJob);
        handle(poll);
    },{once:true});
    await poll(true);
}

export function setupActivity(refresh) {
    refreshJob = refresh;
    $("aiLogButton").onclick = () => handle(openActivity);
    handle(poll);
    document.addEventListener("visibilitychange",() => {
        if (!document.hidden && !panel) handle(poll);
    });
}
