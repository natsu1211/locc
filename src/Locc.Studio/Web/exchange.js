import { language, number, t } from "./i18n.js";
import { $, api, button, close, dialog, el, field, handle, icon, option } from "./ui.js";

export function setupExchange(state,refresh) {
    $("importFile").onclick = () => importFile(state,refresh);
    $("exportFile").onclick = () => handle(() => exportFiles(state));
}

function examples() {
    const box = el("details",null,"json-examples");
    const id = "2db828e4-4f83-4222-b69f-bd36b57831ef";
    const source = {schemaVersion:1,namespace:"inventory",messages:{open:{id,text:"持ち物を開く"}}};
    const translation = {schemaVersion:1,namespace:"inventory",locale:"en",
        entries:{[id]:{key:"inventory.open",current:{text:"Open inventory"}}}};
    box.append(el("summary",t("jsonExamples")),el("p",t("sourceExample")),
        el("pre",JSON.stringify(source,null,2)),el("p",t("translationExample")),
        el("pre",JSON.stringify(translation,null,2)));
    return box;
}

function summary(result,preview) {
    let label = t("xlsxBook");
    if (result.namespace) {
        const heading = result.locale ? t("importTranslations",{language:language(result.locale)}) : t("importSources");
        label = heading + " · " + result.namespace;
    } else if (result.locale) {
        label += " · " + language(result.locale);
    }
    const card = el("div",null,"import-summary");
    card.append(el("strong",label),
        el("p",t(preview ? "previewSummary" : "importSummary",result)));
    if (result.candidates) card.append(el("p",t("importCandidates",{count:result.candidates}),"import-candidates"));
    if (result.keys.length) {
        const keys = result.keys.join("\n") + (result.changed > result.keys.length ? "\n…" : "");
        card.append(el("pre",keys,"mono"));
    }
    if (result.diagnostics?.length) {
        const issues = el("details",null,"import-issues");
        issues.open = true;
        const lines = result.diagnostics.map(diagnosticText);
        issues.append(el("summary",t("importIssues",{count:lines.length})),el("pre",lines.join("\n")));
        card.append(issues);
    }
    return card;
}

function diagnosticText(issue) {
    return [issue.code,issue.key,issue.message].filter(Boolean).join(" · ");
}

function importFile(state,refresh) {
    const body = dialog(t("importFile"));
    const file = el("input");
    file.type = "file";
    file.id = "upload";
    file.accept = ".json,.xlsx";
    file.setAttribute("aria-label",t("chooseFile"));
    const picker = el("label",null,"file-picker");
    const filename = el("strong",t("chooseFile"),"truncate");
    picker.append(icon("importFile"),filename,el("span",t("importLimit"),"muted"),file);
    const help = el("p",t("importHelp"),"exchange-note");
    const sample = examples();
    const report = el("div");
    report.id = "importReport";
    report.setAttribute("role","status");
    const retry = button(t("retryImport"),() => upload(true));
    retry.id = "retryImport";
    retry.hidden = true;
    const commit = button(t("confirmImport"),() => upload(false),"primary");
    commit.id = "commitImport";
    commit.disabled = true;
    body.append(picker,help,report);
    const pendingNote = state.reason || state.severity;
    if (pendingNote || state.dirty) body.append(el("p",t(pendingNote ? "notesBeforeImport" : "saveBeforeImport"),"error"));
    body.append(sample);
    $("dialogActions").replaceChildren(button(t("close"),close),retry,commit);

    let revision = 0;
    let confirmation;
    async function upload(preview) {
        const request = ++revision;
        const current = () => request === revision && report.isConnected && $("modal").open;
        const selected = file.files[0];
        const query = new URLSearchParams({dryRun:preview});
        if (!preview) query.set("confirmation",confirmation);
        confirmation = null;
        commit.disabled = true;
        commit.textContent = t("confirmImport");
        retry.hidden = true;
        report.replaceChildren();
        filename.textContent = selected?.name || t("chooseFile");
        const name = selected?.name.toLowerCase() ?? "";
        const workbook = name.endsWith(".xlsx");
        const json = name.endsWith(".json");
        picker.firstChild.replaceWith(icon(workbook ? "sheet" : json ? "json" : "importFile"));
        sample.hidden = workbook;
        help.textContent = t(workbook ? "workbookImportHelp" : json ? "jsonHelp" : "importHelp");
        if (!selected) return;
        if ((!json && !workbook) || selected.size > (workbook ? 16 : 4) * 1024 * 1024) {
            report.append(el("p",t("importRequired"),"error"));
            return;
        }
        query.set("format",workbook ? "xlsx" : "json");
        file.disabled = !preview;
        report.textContent = t(preview ? "checkingFile" : "importing");
        let result;
        try {
            result = await api("import?" + query,selected);
        } catch (error) {
            if (!current()) return;
            const d = error.diagnostic;
            const detail = d ? diagnosticText(d) : error.message;
            const hint = d?.code === "E-XLSX" ? t("workbookRequired") + "\n" : "";
            report.replaceChildren(el("p",hint + detail,"error"));
            retry.hidden = preview && error.status === 422;
            return;
        } finally {
            if (!preview) file.disabled = false;
        }
        if (!current()) return;
        report.replaceChildren(summary(result,preview));
        if (preview) {
            confirmation = result.confirmation;
            if (confirmation && result.diagnostics?.length) commit.textContent = t("importValid");
            commit.disabled = !confirmation || !!pendingNote || state.dirty || state.busy;
            retry.hidden = !confirmation || !state.busy;
        } else if (!state.dirty) {
            await refresh(Math.max(state.index,0),state.item?.id);
        }
    }
    file.onchange = () => handle(() => upload(true));
}

async function downloadFile(endpoint,name,ids) {
    const blob = await api(endpoint,ids);
    const link = el("a");
    link.href = URL.createObjectURL(blob);
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href),1000);
}

function downloadJson(path) {
    if (path === "@all") return downloadFile("export/zip","locc-project.zip");
    return downloadFile("export/json?" + new URLSearchParams({file:path}),path.split("/").pop());
}

function downloadWorkbook(locale,group,ids) {
    const selected = group === "@selected";
    const query = new URLSearchParams(selected ? {locale} : {locale,group});
    const name = ["locc",selected ? "selected" : group,locale].filter(Boolean).join("-") + ".xlsx";
    return downloadFile("export?" + query,name,selected ? ids : undefined);
}

async function exportFiles(state) {
    const body = dialog(t("exportFile"));
    const ids = [...state.checked];
    const locale = state.locale;
    const groups = Object.entries(state.page.groups);
    const filtered = ids.length || state.group || state.query || state.status !== "all";
    const formats = el("div",null,"export-formats");
    formats.setAttribute("role","group");
    formats.setAttribute("aria-label",t("exportFormat"));
    const json = button(t("rawJson"),() => choose(true));
    json.id = "exportJson";
    json.prepend(icon("json"));
    const xlsx = button(t("xlsxBook"),() => choose(false));
    xlsx.id = "exportXlsx";
    xlsx.prepend(icon("sheet"));
    xlsx.disabled = !groups.length;
    formats.append(json,xlsx);

    const files = el("select");
    files.id = "jsonFile";
    const scope = el("select");
    scope.id = "workbookScope";
    scope.add(option(t("allProjectMessages"),""));
    if (ids.length) scope.add(option(t("selectedMessages",{count:ids.length}),"@selected"));
    for (const [key,count] of groups) scope.add(option(key + " (" + number(count) + ")",key));
    scope.value = ids.length ? "@selected" : state.group;
    const fileField = field(t("jsonFiles"),files);
    const scopeField = field(t("workbookScope",{language:language(locale)}),scope);
    const note = el("p",null,"exchange-note");
    body.append(formats,fileField,scopeField,note);
    if (state.dirty) body.append(el("p",t("savedOnly"),"exchange-warning"));
    const download = button("",save,"primary");
    download.id = "downloadExport";
    $("dialogActions").replaceChildren(button(t("close"),close),download);

    function update() {
        const raw = !fileField.hidden;
        const archive = files.value === "@all";
        const type = raw ? (archive ? "ZIP" : "JSON") : "XLSX";
        note.textContent = t(raw ? (archive ? "archiveHelp" : "rawHelp") : "workbookHelp");
        download.textContent = t("downloadFile",{type});
        download.disabled = raw && !files.value;
    }

    async function choose(raw) {
        json.setAttribute("aria-pressed",String(raw));
        xlsx.setAttribute("aria-pressed",String(!raw));
        fileField.hidden = !raw;
        scopeField.hidden = raw;
        body.querySelector(".failure")?.remove();
        update();
        if (!raw || files.options.length || files.disabled) return;
        files.disabled = true;
        try {
            const list = await api("export/files");
            // Message filters cannot safely restrict whole files. Require a deliberate selection.
            if (filtered) files.add(option(t("pickJson"),""));
            files.add(option(t("allJson",{count:list.files.length}),"@all"));
            for (const path of list.files) files.add(option(path,path));
            if (!fileField.hidden) update();
        } finally {
            files.disabled = false;
        }
    }

    async function save() {
        body.querySelector(".failure")?.remove();
        download.disabled = json.disabled = xlsx.disabled = scope.disabled = true;
        if (!fileField.hidden) files.disabled = true;
        download.textContent = t("exporting");
        try {
            if (fileField.hidden) await downloadWorkbook(locale,scope.value,ids);
            else await downloadJson(files.value);
        } finally {
            json.disabled = scope.disabled = false;
            if (!fileField.hidden) files.disabled = false;
            xlsx.disabled = !groups.length;
            update();
        }
    }

    files.onchange = update;
    await choose(xlsx.disabled || !ids.length && !state.group);
}
