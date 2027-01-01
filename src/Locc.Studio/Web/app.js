import { language, number, setupLanguage, t } from "./i18n.js";
import { $, api, badge, button, editor, el, filterIcons, flagIcons, handle, highlight, icon, isFinal, linkedMessage, markMatch, needsReviewEditor, notice, option, toast } from "./ui.js";
import { tools, conflict } from "./actions.js";
import { setupExchange } from "./exchange.js";
import { setupActivity, refreshActivityLabel } from "./activity.js";
import { setupStatistics, refreshSourceChecks, refreshStatisticsLabel } from "./statistics.js";
import { editDefinition } from "./definition.js";
import { setupShortcuts } from "./shortcuts.js";
import { setupReviewSplit } from "./layout.js";
import { setupAutosave } from "./autosave.js";
import { setupSuggestions } from "./suggestions.js";

const state = {
    locale: "", group: "", status: "all", query: "", field: "all", page: null, item: null,
    index: -1, checked: new Set(), expanded: false, version: -1,
    operation: "", values: {}, reason: "", severity: "", dirty: false, conflict: false, autosave: "", useCandidate: false,
    get busy() { return !!this.operation; }
};
const pageSize = 100;
const rowHeight = parseInt(getComputedStyle(document.documentElement).getPropertyValue("--row"), 10);
let pageRequest = 0;
let detailRequest = 0;
let previewRequest = 0;
let previewTimer, searchTimer;
const phone = matchMedia("(max-width: 680px)");
const comment = $("comment");
const reviewSwitch = $("reviewEnabled");
const scheduleAutosave = setupAutosave(state,() => write("save",{},{automatic:true}));
const suggestions = setupSuggestions(state,replaceDraft,write);

function discard() {
    if (state.busy) return false;
    if (!state.dirty) return true;
    if (!confirm(t("discard"))) return false;
    // The old editor stays visible until the requested message arrives.
    state.autosave = "paused";
    return true;
}

function setFilters(change) {
    clearTimeout(searchTimer);
    if (!discard()) {
        $("query").value = state.query;
        $("locale").value = state.locale;
        showFilters();
        return;
    }
    Object.assign(state,{query:$("query").value},change);
    if (focused()) setFocus(false);
    $("query").value = state.query;
    showFilters();
    state.checked.clear();
    state.dirty = false;
    state.conflict = false;
    state.item = null;
    state.index = -1;
    // Reset the old scroll window before its scroll callback can supersede the filtered request.
    state.page = null;
    reviewSwitch.disabled = true;
    $("head").replaceChildren();
    $("rows").replaceChildren();
    $("rows").style.height = "0px";
    $("selectedCount").replaceChildren();
    $("range").textContent = "";
    $("total").textContent = "…";
    $("empty").hidden = true;
    $("sheet").setAttribute("aria-busy","true");
    updateProjectActions();
    $("ai").disabled = true;
    $("editor").hidden = true;
    $("nothing").hidden = false;
    $("side").classList.remove("open");
    $("viewport").scrollTop = 0;
    return refresh(0);
}

const searchHints = {
    all:"searchHint", key:"searchKeyHint", source:"searchSourceHint",
    translation:"searchTranslationHint", description:"searchDescriptionHint"
};

function showFilters() {
    const field = $("searchField");
    field.value = state.field;
    field.classList.toggle("active",state.field !== "all");
    $("query").placeholder = t(phone.matches ? "shortSearch" : searchHints[state.field]);
    $("clearQuery").hidden = !$("query").value;
    $("searchShortcut").hidden = !!$("query").value;
    const tags = $("filterTags");
    tags.replaceChildren();
    function tag(text, change) {
        const chip = button("",() => setFilters(change));
        chip.title = text;
        chip.append(el("span",text,"truncate"),icon("close"));
        tags.append(chip);
    }
    if (state.group) tag(state.group,{group:""});
    $("clearStatus").hidden = state.status === "all";
    if (state.field !== "all") tag(field.selectedOptions[0].textContent,{field:"all"});
    $("filterBar").hidden = !tags.childElementCount;
}

function drawFilters() {
    const nav = $("filters");
    nav.replaceChildren();
    for (const [status,glyph] of Object.entries(filterIcons)) {
        if (status === "approved" && !state.page.reviewEnabled) continue;
        const active = status === state.status;
        const b = button("", () => setFilters({status}), active ? "active" : "");
        b.dataset.status = status;
        b.setAttribute("aria-pressed",String(active));
        b.title = t(status === "all" ? "allFilter" : status);
        b.append(icon(glyph),el("span",b.title,"truncate"),el("span",number(state.page.counts[status] || 0),"number"));
        nav.append(b);
    }
}

function drawSidebar() {
    const page = state.page;
    $("shell").classList.toggle("single-stage",!page.reviewEnabled);
    reviewSwitch.checked = page.reviewEnabled;
    reviewSwitch.disabled = state.busy;
    $("workflowHint").textContent = t(page.reviewEnabled ? "reviewStageHint" : "singleStageHint");
    $("projectName").textContent = page.project;
    document.title = page.project + " · locc Studio";
    const options = page.locales.map(code => option(phone.matches ? language(code) : language(code) + " · " + code, code));
    $("locale").replaceChildren(...options);
    $("locale").value = page.locale;
    const count = (page.counts.all || 0) - (page.counts.source || 0);
    const translated = (page.counts.translated || 0) + (page.counts.approved || 0);
    const progress = (count ? Math.floor(100 * translated / count) : 0) + "%";
    $("percent").textContent = progress;
    $("progress").style.width = progress;
    $("translatedCount").textContent = t("translatedCount", {translated,total:count});
    drawFilters();
    $("groups").replaceChildren();
    $("groupTotal").textContent = number(Object.keys(page.groups).length);
    for (const [group,n] of Object.entries(page.groups)) {
        const b = button("", () => setFilters({group: group === state.group ? "" : group}), group === state.group ? "active" : "");
        b.title = group;
        b.append(icon("folder"), el("span", group, "truncate"), el("span", number(n), "number"));
        $("groups").append(b);
    }
    $("sectionTitle").textContent = t(phone.matches && state.status === "all" ? "shortAll" : state.status);
    $("total").textContent = number(page.total);
}

function checkBox(checked, label, change) {
    const input = el("input");
    input.type = "checkbox";
    input.checked = checked;
    input.setAttribute("aria-label", label);
    input.onchange = () => change(input.checked);
    input.onclick = e => e.stopPropagation();
    const cell = el("div");
    cell.append(input);
    return cell;
}

function drawSelection() {
    const n = state.checked.size;
    $("selectedCount").replaceChildren();
    if (n) $("selectedCount").append(button(t("selectedCount", {count:n}), () => {
        state.checked.clear();
        drawRows();
    }, "quiet"));
    const all = $("head").querySelector("input");
    const selected = state.page.rows.filter(row => state.checked.has(row.id)).length;
    all.checked = selected > 0 && selected === state.page.rows.length;
    all.indeterminate = selected > 0 && selected < state.page.rows.length;
}

function replaceAround(node,siblings,index) {
    // Keep the focused element in the document so the browser retains its caret and IME session.
    while (node.previousSibling) node.previousSibling.remove();
    while (node.nextSibling) node.nextSibling.remove();
    node.before(...siblings.slice(0,index));
    node.after(...siblings.slice(index + 1));
}

function renderWindow(rows,inlineField) {
    const body = $("rows");
    if (!inlineField) {
        body.replaceChildren(...rows);
        return;
    }
    const cell = inlineField.parentElement;
    const row = cell.parentElement;
    const index = rows.findIndex(next => next.dataset.id === row.dataset.id);
    if (index < 0) {
        // An external edit removed the active row. Keep the local input available until blur.
        inlineField.onblur = () => drawRows();
        return;
    }
    const next = rows[index];
    const column = Array.from(row.children).indexOf(cell);
    const cells = Array.from(next.children);
    replaceAround(row,rows,index);
    row.style.top = next.style.top;
    row.setAttribute("aria-rowindex",next.getAttribute("aria-rowindex"));
    row.onclick = next.onclick;
    replaceAround(cell,cells,column);
    inlineField.onblur = () => cell.replaceWith(cells[column]);
}

function drawRows(inlineField) {
    const page = state.page;
    const extra = state.expanded && !phone.matches ? page.locales.filter(l => l !== page.sourceLocale && l !== state.locale) : [];
    const visible = phone.matches ? [state.locale] : ["source", state.locale, ...extra];
    const cols = phone.matches ? "32px minmax(80px,1fr) minmax(86px,1.4fr) 122px" :
        "48px minmax(140px, .82fr) repeat(" + visible.length + ", minmax(160px, 1fr)) 164px";
    $("sheet").style.setProperty("--cols", cols);
    $("sheet").style.setProperty("--min-width", phone.matches ? "320px" : (352 + visible.length * 160) + "px");
    const head = $("head");
    head.replaceChildren(checkBox(false, t("selectWindow"), on => {
        for (const row of page.rows) on ? state.checked.add(row.id) : state.checked.delete(row.id);
        drawRows();
    }), el("div",t("key")));
    for (const column of visible) {
        const source = column === "source";
        const code = source ? page.sourceLocale : column;
        const cell = el("div",source ? t("source") : language(column));
        cell.append(el("span",code,"lang"));
        head.append(cell);
    }
    head.append(el("div",t("status")));
    drawSelection();
    const body = $("rows");
    const pattern = state.query && new RegExp(state.query.replace(/[.*+?^(){}$|[\]\\]/g, "\\$&"), "iu");
    body.style.height = (page.total * rowHeight) + "px";
    const empty = Object.keys(page.groups).length === 0;
    $("startProject").hidden = !empty;
    $("noResults").hidden = empty;
    updateProjectActions();
    $("ai").disabled = empty;
    $("empty").hidden = page.total !== 0;
    $("sheet").setAttribute("aria-rowcount", page.total + 1);
    const rows = page.rows.map((record, i) => {
        const index = page.offset + i;
        const row = el("div", null, "table-row data-row" + (record.id === state.item?.id ? " active" : ""));
        row.dataset.id = record.id;
        row.setAttribute("role","row");
        row.setAttribute("aria-rowindex",index + 2);
        row.style.top = (index * rowHeight) + "px";
        row.append(checkBox(state.checked.has(record.id), t("selectRow", {key:record.key}), on => {
            on ? state.checked.add(record.id) : state.checked.delete(record.id);
            drawSelection();
        }));
        const key = el("div",record.key,"key");
        key.title = record.key;
        if (pattern && (state.field === "all" || state.field === "key")) markMatch(key,pattern);
        row.append(key);
        for (const column of visible) {
            const value = column === "source" ? record.source : record.values[column];
            const cell = el("div", value ?? t("untranslated"), "cell" + (value == null ? " muted" : ""));
            cell.title = value ?? "";
            cell.dir = "auto";
            if (value != null) cell.lang = column === "source" ? record.sourceLocale : column;
            if (value && pattern && (column === "source" || column === state.locale) &&
                (state.field === "all" || state.field === (column === "source" ? "source" : "translation"))) {
                markMatch(cell,pattern);
            }
            if (column === state.locale && column !== record.sourceLocale) {
                if (record.flags.includes("issues")) cell.classList.add("bad");
                if (record.state === "pending") cell.ondblclick = () => handle(() => inline(cell, record, index));
            }
            row.append(cell);
        }
        const status = el("div",null,"row-status");
        status.append(badge(record.state));
        function addMarker(name,label,style) {
            const marker = el("span",null,"extra-flag " + style);
            marker.title = t(label);
            marker.setAttribute("role","img");
            marker.setAttribute("aria-label",marker.title);
            marker.append(icon(name));
            status.append(marker);
        }
        if (record.hasComment) addMarker("comment","hasComment","comment-marker");
        if (record.hasAiSuggestion) addMarker("spark","aiProposal","ai-marker");
        for (const flag of record.flags) {
            addMarker(flagIcons[flag],flag,flag);
        }
        row.append(status);
        row.onclick = () => handle(() => select(record.id, index));
        return row;
    });
    renderWindow(rows,inlineField);
    range();
}

function range() {
    const view = $("viewport");
    const start = Math.floor(view.scrollTop / rowHeight);
    const end = Math.min(state.page.total, Math.ceil((view.scrollTop + view.clientHeight) / rowHeight));
    $("range").textContent = t("rowRange", {first:end ? start + 1 : 0, last:end, total:state.page.total});
}

async function fetchPage(offset, {focus, review, scrolling, preserveInline, watching} = {}) {
    const request = ++pageRequest;
    const params = new URLSearchParams({
        locale: state.locale, status: state.status, group: state.group, query: state.query, field: state.field, offset, limit: pageSize
    });
    if (focus != null) params.set("focus",focus);
    const page = await api("page?" + params);
    if (request !== pageRequest || (review != null && review !== detailRequest)) return false;
    if (watching && (state.busy || state.conflict || !state.item)) return false;
    if ((watching || scrolling) && state.item && page.reviewEnabled !== state.item.reviewEnabled) {
        // A focused cell can receive its first keystroke while a detail refresh is in flight.
        if (state.dirty || state.reason || state.severity || $("rows").querySelector(".cell input:focus")) {
            state.version = page.version;
            notice("workflowChanged",() => discard() && reloadSelection(),"reload");
        } else {
            await refreshJob();
        }
        return false;
    }
    if (!page.reviewEnabled && state.status === "approved") {
        state.status = "translated";
        showFilters();
        return fetchPage(0,{focus,review,preserveInline});
    }
    if (watching && page.inputVersion === state.page.inputVersion && page.inputVersion === state.item.inputVersion) {
        state.version = page.version;
        return false;
    }
    if (scrolling) {
        // Returning to an already rendered window does not itself issue another request.
        const first = Math.floor($("viewport").scrollTop / rowHeight);
        if (focused() || first < page.offset || first >= page.offset + page.rows.length) return false;
    }
    state.page = page;
    state.locale = page.locale;
    $("sheet").setAttribute("aria-busy","false");
    drawRows(preserveInline && $("rows").querySelector(".cell input:focus"));
    return true;
}

async function refresh(index = Math.max(0,state.index), preferId = null, {locate} = {}) {
    const review = ++detailRequest;
    notice("");
    const offset = Math.max(0, index - 15);
    if (!await fetchPage(offset,{focus:locate ? preferId : null,review})) return;
    if (state.page.total && index >= state.page.total) {
        index = state.page.total - 1;
        if (!await fetchPage(Math.max(0,index - 15),{review})) return;
    }
    drawSidebar();
    state.version = state.page.version;
    if (!state.page.total) {
        if (focused()) setFocus(false);
        state.item = null;
        state.dirty = false;
        state.conflict = false;
        state.index = -1;
        $("editor").hidden = true;
        $("nothing").hidden = false;
        return;
    }
    const previous = state.page.rows.findIndex(row => row.id === preferId);
    if (previous >= 0) index = state.page.offset + previous;
    if (await select(state.page.rows[index - state.page.offset].id, index, true)) reveal(index);
}

function reveal(index) {
    if (focused()) return;
    const view = $("viewport");
    const top = index * rowHeight;
    if (top < view.scrollTop) view.scrollTop = top;
    else if (top + rowHeight > view.scrollTop + view.clientHeight) view.scrollTop = top + rowHeight - view.clientHeight;
}

function focused() {
    return $("shell").classList.contains("reviewing");
}

function setFocus(active) {
    $("shell").classList.toggle("reviewing",active);
    const button = $("focusReview");
    button.dataset.label = active ? "exitFocus" : "focusReview";
    button.setAttribute("aria-pressed",String(active));
    button.title = t(button.dataset.label);
    button.setAttribute("aria-label",button.title);
    if (active) {
        editor().focus();
    } else if (state.page) {
        reveal(state.index);
        updateViewport();
    }
}

async function select(id, index, force = false) {
    if (!force && (state.item?.id === id || !discard())) return;
    const request = ++detailRequest;
    const item = await api("message/" + id + "?locale=" + encodeURIComponent(state.locale));
    if (request !== detailRequest) return;
    // A fresh edit token must never be offered under the previous workflow's controls.
    if (item.reviewEnabled !== state.page.reviewEnabled || item.reviewEnabled !== reviewSwitch.checked) {
        await reloadSelection(item);
        return;
    }
    showItem(item, index);
    if (!force) reveal(index);
    return true;
}

async function move(amount) {
    const editing = document.activeElement === editor();
    const index = state.index + amount;
    if (index < 0 || index >= state.page.total || !discard()) return;
    if (index < state.page.offset || index >= state.page.offset + state.page.rows.length) {
        if (!await fetchPage(Math.max(index - 15,0),{review:++detailRequest})) return;
    }
    if (!await select(state.page.rows[index - state.page.offset].id, index, true)) return;
    reveal(index);
    if (editing) editor()?.focus();
}

function showItem(item,index,{keepPreview = false} = {}) {
    $("rows").querySelector(".cell input")?.blur();
    ++previewRequest;
    if (!item.reviewEnabled || item.state !== "pending" || item.id !== state.item?.id || item.locale !== state.item.locale) {
        $("alsoReview").checked = false;
    }
    Object.assign(state, {item, index, dirty:false, conflict:false, reason:"", severity:"", autosave:"", useCandidate:false});
    scheduleAutosave();
    notice("");
    $("editor").hidden = false;
    $("nothing").hidden = true;
    $("detailKey").textContent = item.key;
    $("detailKey").title = item.id;
    $("sourceLang").textContent = item.sourceLocale;
    $("targetLang").textContent = item.locale;
    $("commentPanel").hidden = !item.edit;
    $("commentLang").textContent = item.locale;
    comment.value = item.comment;
    comment.dataset.saved = comment.value;
    $("sourceText").lang = item.sourceLocale;
    $("sourceDescription").textContent = item.desc;
    $("tier").textContent = item.tier;
    $("prev").disabled = index === 0;
    $("next").disabled = index >= state.page.total - 1;
    $("proposalHint").hidden = !item.candidate;
    $("patternError").hidden = true;
    $("previewText").textContent = "";
    if (!keepPreview) {
        $("previewPane").scrollTop = 0;
        $("runtimePreview").scrollTop = 0;
        $("suggestionBody").scrollTop = 0;
        state.values = {};
        $("parameters").replaceChildren();
    }
    buildFields(item);
    const insert = $("insert");
    insert.replaceChildren(option(t("insertHint"), ""));
    for (const arg of item.args) insert.add(option("$" + arg.name + " · " + arg.type, "{$" + arg.name + "}"));
    for (const [name, rule] of Object.entries(item.markup || {})) {
        for (const value of rule.values || [""]) {
            const attr = value ? " " + (name === "game:icon" ? "name=" : "value=") + value : "";
            const content = "{#" + name + attr + (rule.kind === "standalone" ? "/}" : "}{/" + name + "}");
            insert.add(option(name + (value ? " · " + value : ""), content));
        }
    }
    for (const row of $("rows").children) row.classList.toggle("active", row.dataset.id === item.id);
    drawReviewLabels();
    handle(preview);
}

function drawReviewLabels() {
    const {item} = state;
    $("detailState").replaceChildren(badge(item.state));
    $("reviewPosition").textContent = t("counter",{index:state.index+1,total:state.page.total});
    const hasIssues = status => status?.valid === false || status?.issueCount > 0;
    $("issueCount").textContent = !item.status || hasIssues(item.status.current) ? t("hasIssues") : "";
    const proposal = $("proposalHint");
    const flagged = hasIssues(item.status?.candidate);
    proposal.classList.toggle("has-issues",flagged);
    proposal.title = flagged ? t("candidate") + " " + t("hasIssues") : t("candidate");
    proposal.setAttribute("aria-label",proposal.title);
    $("insert").options[0].textContent = t("insertHint");
    const reviewing = needsReviewEditor(item);
    $("translationTitle").textContent = t(reviewing ? "reviewDraft" : "current");
    $("text-current").setAttribute("aria-label",t("current"));
    if (reviewing) {
        $("referenceLength").textContent = characterCount($("text-current"));
        editor().setAttribute("aria-label",t("reviewDraft"));
    }
    editor().placeholder = t("enterTranslation");
    comment.placeholder = t(item.reviewEnabled ? "commentHint" : "translationNote");
    displaySource();
    suggestions.show();
    update();
}

function displaySource() {
    const {item} = state;
    const old = item.current?.source;
    const changed = old != null && old !== item.source;
    $("previousSource").hidden = !changed;
    if (!changed) {
        highlight($("sourceText"),item.source);
        return;
    }
    const a = Array.from(old), b = Array.from(item.source);
    let start = 0, end = 0;
    while (start < Math.min(a.length,b.length) && a[start] === b[start]) start++;
    while (end < Math.min(a.length,b.length)-start && a[a.length-1-end] === b[b.length-1-end]) end++;
    const prefix = a.slice(0,start).join(""), suffix = a.slice(a.length-end).join("");
    $("previousSource").replaceChildren(el("div",t("previousSource"),"muted"),prefix,el("del",a.slice(start,a.length-end).join("")),suffix);
    $("sourceText").replaceChildren(prefix,el("ins",b.slice(start,b.length-end).join("")),suffix);
}

function buildFields(item) {
    const reviewing = needsReviewEditor(item);
    const text = item.edit ? item.current?.text ?? "" : item.source;
    $("reference").hidden = !reviewing;
    $("referenceFields").replaceChildren();
    buildField("workFields",reviewing ? "text-review" : "text-current",text);
    if (reviewing) {
        $("referenceLang").textContent = item.locale;
        buildField("referenceFields","text-current",text);
        $("text-current").readOnly = true;
    }
}

function buildField(container,id,text) {
    const code = el("div",null,"code");
    const overlay = el("pre");
    overlay.setAttribute("aria-hidden","true");
    const field = el("textarea");
    field.lang = overlay.lang = state.item.locale;
    field.id = id;
    field.spellcheck = false;
    field.value = text;
    field.dataset.saved = field.value;
    function paint() {
        highlight(overlay, field.value + "\n");
        overlay.scrollTop = field.scrollTop;
    }
    field.onscroll = () => overlay.scrollTop = field.scrollTop;
    field.oninput = () => {
        paint();
        inputChanged();
        ++previewRequest;
        clearTimeout(previewTimer);
        previewTimer = setTimeout(() => handle(preview), 190);
    };
    code.append(overlay,field);
    $(container).replaceChildren(code);
    paint();
}

function inputChanged() {
    ++detailRequest;
    if (state.autosave !== "saving") state.autosave = "";
    update();
}
comment.oninput = inputChanged;

function changed(field) {
    return field.value !== field.dataset.saved;
}

function characterCount(field) {
    return t("characterCount",{count:Array.from(field.value).length});
}

function editStatus() {
    if (!state.item.edit) return "readOnly";
    if (state.operation === "write") return "saving";
    if (state.dirty) return "unsaved";
    if (state.item.confidential) return "confidential";
    if (state.autosave === "saved") return "autosaved";
    return state.item.state === "pending" && state.item.current ? "savedDraft" : "synced";
}

function updateProjectActions() {
    const locked = state.busy || !state.page;
    $("newMessage").disabled = $("firstMessage").disabled = locked;
    $("importFile").disabled = $("exportFile").disabled = locked;
}

function update() {
    reviewSwitch.disabled = state.busy || !state.page;
    updateProjectActions();
    const field = editor();
    const item = state.item;
    if (!field || !item) return;
    state.dirty = changed(field) || changed(comment);
    if (!changed(field)) state.useCandidate = false;
    const reviewing = needsReviewEditor(item);
    const approved = isFinal(item);
    const correction = reviewing && changed(field);
    const locked = state.busy || !item.edit || item.reviewEnabled !== state.page.reviewEnabled;
    const current = item.status?.current;
    comment.readOnly = !item.edit || state.busy && state.autosave !== "saving";
    field.readOnly = comment.readOnly || approved;
    $("editSource").disabled = $("remarks").disabled = state.busy;
    $("insert").hidden = !item.edit || approved || $("insert").options.length === 1;
    $("insert").disabled = locked || approved;
    $("reviewedHint").hidden = !approved;
    $("syncReview").hidden = !reviewing;
    $("syncReview").disabled = locked || !correction;
    $("save").hidden = !item.edit || correction;
    $("save").disabled = locked || !state.dirty && !current?.isStale;
    $("complete").hidden = item.state !== "pending";
    $("reviewOption").hidden = !item.reviewEnabled || $("complete").hidden;
    $("alsoReview").disabled = state.busy || !item.reviewEnabled;
    $("completeLabel").textContent = t($("alsoReview").checked ? "completeReviewed" : "finishTranslation");
    $("complete").disabled = locked || current?.blocked || (!item.current || current?.isStale) && !changed(field);
    $("approveLabel").textContent = t(correction ? "syncAndApprove" : "approve");
    $("approve").hidden = !reviewing;
    $("approve").disabled = locked || $("approve").hidden;
    $("clearTranslation").hidden = !item.edit || !item.current;
    $("reopen").hidden = !approved;
    $("clearTranslation").disabled = locked || state.dirty;
    $("reopen").disabled = locked;
    $("remarks").hidden = !item.edit || item.state !== "pending" && !correction && !item.candidate;
    $("revert").hidden = !state.dirty;
    $("revert").disabled = locked;
    $("useSource").hidden = !item.edit || !!field.value || !!item.current;
    $("useSource").disabled = locked;
    $("ack").disabled = locked || state.dirty;
    $("ack").hidden = !current?.needsReview;
    $("length").textContent = characterCount(field);
    $("editState").textContent = t(editStatus());
    $("editState").classList.toggle("dirty", state.dirty);
    $("remarks").classList.toggle("active", !!state.severity || !!state.reason);
    suggestions.update();
}

function buildParameters(choices) {
    if ($("parameters").children.length) return;
    for (const [index,arg] of state.item.args.entries()) {
        const values = choices[arg.name] || [];
        const input = el(arg.type === "enum" ? "select" : "input");
        input.setAttribute("aria-label",arg.name);
        if (arg.type === "enum") {
            for (const value of values) input.add(option(value,value));
        } else {
            const list = el("datalist");
            list.id = "values-" + index;
            for (const value of values) list.append(option(value,value));
            input.setAttribute("list",list.id);
            $("parameters").append(list);
        }
        input.value = state.values[arg.name] ?? values[0] ?? "";
        input.oninput = () => {
            state.values[arg.name] = input.value;
            clearTimeout(previewTimer);
            previewTimer = setTimeout(() => handle(preview), 100);
        };
        const label = el("label","$" + arg.name);
        label.append(input);
        $("parameters").append(label);
    }
}

async function preview() {
    const request = ++previewRequest;
    const {item,locale,values} = state;
    const field = editor();
    if (!field || !item) return;
    const text = field.value;
    const error = $("patternError");
    delete $("previewText").dataset.i18n;
    $("previewText").textContent = "…";
    error.hidden = true;
    if (!item.current && !text && item.edit) {
        $("previewText").removeAttribute("lang");
        $("previewText").dataset.i18n = "previewHint";
        $("previewText").textContent = t("previewHint");
        return;
    }
    $("previewText").lang = locale;
    try {
        const result = await api("preview",{id:item.id, locale, text, values});
        if (request !== previewRequest) return;
        $("previewText").textContent = result.text;
        buildParameters(result.choices);
    } catch (failure) {
        if (request !== previewRequest) return;
        $("previewText").textContent = "";
        const d = failure.diagnostic;
        error.textContent = d ? d.code + " · " + d.line + ":" + d.column + "  " + d.message : failure.message;
        error.hidden = false;
        error.onclick = () => {
            field.focus();
            if (!d) return;
            const start = text.split("\n").slice(0,d.line-1).reduce((n,line) => n + line.length + 1,0) + d.column - 1;
            field.setSelectionRange(start,start + 1);
        };
    }
}

async function inline(cell,record,index) {
    await select(record.id,index);
    if (state.item?.id !== record.id || state.busy || !cell.isConnected) return;
    ++detailRequest;
    const text = $("text-current");
    if (text.readOnly) return;
    if (text.value.includes("\n")) return text.focus();
    const input = el("input");
    input.setAttribute("aria-label",t("cellTranslation"));
    input.lang = state.locale;
    input.value = text.value;
    const old = text.value;
    const original = text.dataset.saved;
    input.oninput = () => {
        text.value = input.value;
        text.dispatchEvent(new Event("input"));
    };
    input.onkeydown = e => {
        if (e.isComposing || e.repeat) return;
        if (e.key === "Escape") {
            input.value = text.dataset.saved === original ? old : text.dataset.saved;
            input.oninput();
            input.blur();
        } else if (e.key === "Enter") {
            e.preventDefault();
            input.blur();
            if (changed(text)) handle(() => write("save"));
        }
    };
    input.onblur = () => { cell.textContent = state.item.current?.text ?? t("untranslated"); };
    cell.replaceChildren(input);
    input.select();
}

async function refreshWritten(message,automatic) {
    const {id} = message;
    const status = state.status === "all" ? "all" : message.state;
    if (status !== state.status) {
        state.status = status;
        state.checked.clear();
        showFilters();
    }
    await fetchPage(Math.max(0,state.index - 15),{focus:id,preserveInline:automatic});
    let row = state.page.rows.findIndex(r => r.id === id);
    // A translation search may no longer match the text we just wrote.
    if (row < 0 && state.query) {
        state.query = $("query").value = "";
        state.checked.clear();
        showFilters();
        await fetchPage(0,{focus:id,preserveInline:automatic});
        row = state.page.rows.findIndex(r => r.id === id);
    }
    drawSidebar();
    state.version = state.page.inputVersion === message.inputVersion ? state.page.version : message.version;
    const index = row < 0 ? -1 : state.page.offset + row;
    const moved = index !== state.index;
    if (automatic) {
        state.index = index;
        $("prev").disabled = index <= 0;
        $("next").disabled = index >= state.page.total - 1;
        drawReviewLabels();
    } else {
        const keepPreview = state.item?.id === id &&
            (needsReviewEditor(state.item) || state.item.reviewEnabled !== message.reviewEnabled);
        showItem(message,index,{keepPreview});
    }
    if (index >= 0 && (!automatic || moved)) reveal(index);
}

async function refreshSelection() {
    if (!state.item) return refresh();
    const latest = await api("message/" + state.item.id + "?locale=" + encodeURIComponent(state.locale));
    await refreshWritten(latest,false);
}

function refreshJob() {
    if (!state.busy && !state.dirty && !state.conflict) return reloadSelection();
}

async function reloadSelection(selected) {
    ++detailRequest;
    state.operation = "refresh";
    update();
    try {
        if (selected) await refreshWritten(selected,false);
        else await refreshSelection();
    } finally {
        state.operation = "";
        update();
    }
}

reviewSwitch.onchange = () => handle(async () => {
    const enabled = reviewSwitch.checked;
    if (state.dirty || state.conflict || state.reason || state.severity) {
        reviewSwitch.checked = state.page.reviewEnabled;
        return toast("workflowDirty");
    }
    clearTimeout(searchTimer);
    $("query").value = state.query;
    ++detailRequest;
    ++pageRequest;
    state.operation = "workflow";
    update();
    try {
        await api("workflow",{reviewEnabled:enabled,expectedVersion:state.page.inputVersion});
        await refreshSelection();
        toast(enabled ? "reviewOn" : "reviewOff");
    } catch (error) {
        if (error.status !== 409) throw error;
        notice("workflowChanged",refreshJob,"reload");
    } finally {
        state.operation = "";
        reviewSwitch.checked = state.page.reviewEnabled;
        update();
    }
});

async function write(action, more = {}, {automatic = false} = {}) {
    if (state.busy) return;
    const {item,index} = state;
    // A pending navigation cannot change which message a reviewer is about to approve.
    ++detailRequest;
    const editing = document.activeElement === editor();
    // A textarea normalizes CRLF. Only send its value when the user has actually edited the translation.
    const sentText = editor().value;
    const sentComment = comment.value;
    const request = {
        action, slot:"current", edit:item.edit, reason:state.reason || null,
        severity:state.severity || null, ...more
    };
    if (changed(editor())) request.text = sentText;
    if (state.useCandidate) {
        request.useCandidate = true;
        // Let the store use the original proposal when only browser line endings differ.
        if (sentText === item.candidate.text.replace(/\r\n?/g,"\n")) delete request.text;
    }
    if (changed(comment)) request.comment = sentComment;
    // An explicit save can rebase unchanged stale text. A comment-only save must leave it stale.
    if (action === "save" && !state.dirty) request.text = item.current?.text;
    state.operation = "write";
    if (automatic) state.autosave = "saving";
    update();
    try {
        const {message} = await api("write",request);
        if (automatic) {
            // A newer value and the caret belong to the user. Advance only the saved baseline.
            Object.assign(state,{item:message,reason:"",severity:"",version:message.version,useCandidate:false});
            editor().dataset.saved = sentText;
            comment.dataset.saved = sentComment;
            notice("");
            await refreshWritten(message,true);
            state.autosave = "saved";
            return;
        }
        await refreshWritten(message,false);
        if (editing) editor()?.focus();
        const finished = !item.reviewEnabled ? "translationFinal" : needsReviewEditor(item) ? "reviewSynced" : "translationDone";
        toast({save:"saved", "complete-translation":finished,
            "complete-and-approve":"approvalSaved",
            approve:"approvalSaved", reopen:"reopened", "clear-translation":"cleared", accept:"accepted", reject:"rejected",
            ack:"acknowledged", resolve:"resolved"}[action]);
    } catch (error) {
        if (automatic) state.autosave = editor().value === sentText && comment.value === sentComment ? "paused" : "";
        if (error.status !== 409) throw error;
        // A workflow change can move the same UUID out of the previous status filter.
        const reload = error.latest && item.reviewEnabled !== error.latest.reviewEnabled
            ? reloadSelection : () => refresh(index,item.id);
        conflict(state,request.slot,error.latest,reload);
    } finally {
        state.operation = "";
        update();
        updateViewport();
    }
}

async function afterDefinition(saved) {
    const {item,reason,severity,dirty,useCandidate} = state;
    if (dirty && item.id !== saved.id) {
        // Creating another message must not navigate away from a translation in progress.
        if (await fetchPage(state.page.offset)) drawSidebar();
        return;
    }
    const latest = await api("message/" + saved.id + "?locale=" + encodeURIComponent(state.locale));
    const draft = dirty ? editor().value : null;
    const note = comment.value;
    const proposal = latest.status?.candidate;
    // A source edit can invalidate the selected proposal without changing either translation slot.
    const invalidated = useCandidate && (!proposal?.valid || proposal.isStale || proposal.needsReview);
    if (dirty && (invalidated || JSON.stringify(item.current) !== JSON.stringify(latest.current) ||
        JSON.stringify(item.candidate) !== JSON.stringify(latest.candidate) || item.comment !== latest.comment || !latest.edit)) {
        conflict(state,"current",latest,() => refresh(state.index,item.id));
        return;
    }
    Object.assign(state,{query:"",status:"all",field:"all",group:""});
    $("query").value = "";
    showFilters();
    state.checked.clear();
    if (!await fetchPage(0,{focus:saved.id})) return;
    drawSidebar();
    state.version = state.page.version;
    const index = state.page.offset + state.page.rows.findIndex(row => row.id === saved.id);
    showItem(latest,index);
    reveal(index);
    if (dirty) {
        Object.assign(state,{reason,severity,useCandidate});
        comment.value = note;
        replaceDraft(draft);
    }
}

async function definition(id) {
    if (state.busy || !state.page) return;
    clearTimeout(searchTimer);
    $("query").value = state.query;
    showFilters();
    ++detailRequest;
    ++pageRequest;
    state.operation = "definition";
    update();
    try {
        const saved = await editDefinition(id,state.page.sourceLocale);
        if (!saved) return;
        toast("definitionSaved");
        await afterDefinition(saved);
        return saved;
    } finally {
        state.operation = "";
        update();
        updateViewport();
    }
}

$("firstMessage").onclick = $("newMessage").onclick = () => handle(() => definition());
$("editSource").onclick = () => handle(() => definition(state.item.id));

function replaceDraft(value) {
    const field = editor();
    field.focus();
    field.setRangeText(value,0,field.value.length,"end");
    field.dispatchEvent(new Event("input"));
}

$("useSource").onclick = () => replaceDraft(state.item.source);
$("revert").onclick = () => {
    if (confirm(t("confirmRevert"))) {
        comment.value = comment.dataset.saved;
        if (changed(editor())) replaceDraft(editor().dataset.saved);
        else inputChanged();
        toast("reverted");
    }
};
$("focusReview").onclick = () => setFocus(!focused());
$("insert").onchange = () => {
    const token = $("insert").value;
    if (!token) return;
    const field = editor();
    const selected = field.value.slice(field.selectionStart,field.selectionEnd);
    const tag = token.indexOf("{/");
    const start = field.selectionStart;
    field.setRangeText(tag > 0 ? token.slice(0,tag) + selected + token.slice(tag) : token,
        field.selectionStart,field.selectionEnd,"end");
    if (tag > 0) field.setSelectionRange(start + tag,start + tag + selected.length);
    $("insert").selectedIndex = 0;
    field.focus();
    field.dispatchEvent(new Event("input"));
};
$("query").oninput = event => {
    clearTimeout(searchTimer);
    $("clearQuery").hidden = !$("query").value;
    $("searchShortcut").hidden = !!$("query").value;
    if (event.isComposing) return;
    searchTimer = setTimeout(() => handle(() => setFilters({query:$("query").value})), 170);
};
$("searchField").onchange = () => handle(() => setFilters({field:$("searchField").value,query:$("query").value}));
$("clearQuery").onclick = () => handle(() => setFilters({query:""}));
$("clearStatus").onclick = () => handle(() => setFilters({status:"all"}));
$("resetFilters").onclick = () => handle(() => setFilters({field:"all",group:"",query:"",status:"all"}));
$("locale").onchange = () => handle(() => setFilters({locale:$("locale").value}));
function updateViewport() {
    if (!state.page || focused()) return;
    range();
    // A write consumes the edit token. Its replacement must load before another window can take over.
    if (state.busy) return;
    const first = Math.floor($("viewport").scrollTop / rowHeight);
    const end = state.page.offset + state.page.rows.length;
    if (first < state.page.offset || first + 28 >= end && end < state.page.total) {
        handle(() => fetchPage(Math.max(0,first - 15),{scrolling:true}));
    }
}
$("viewport").onscroll = updateViewport;
$("viewport").onkeydown = e => {
    if (e.target !== $("viewport") || e.isComposing || !state.item) return;
    if (e.key === "ArrowUp" || e.key === "ArrowDown") {
        e.preventDefault();
        handle(() => move(e.key === "ArrowDown" ? 1 : -1));
    }
    if (e.key === "Enter") editor()?.focus();
};
$("prev").onclick = () => handle(() => move(-1));
$("next").onclick = () => handle(() => move(1));
$("refresh").onclick = () => handle(async () => {
    if (!discard()) return;
    await refresh(Math.max(0,state.index),state.item?.id);
    await refreshSourceChecks();
});
$("toggleMenu").onclick = () => $("side").classList.toggle("open");
$("columns").onclick = () => {
    state.expanded = !state.expanded;
    $("columns").setAttribute("aria-pressed", state.expanded);
    if (state.page) drawRows();
};
$("copy").onclick = () => handle(async () => { await navigator.clipboard.writeText(state.item.id); toast("copiedId"); });
$("copyKey").onclick = () => handle(async () => { await navigator.clipboard.writeText(state.item.key); toast("copiedKey"); });
$("render").onclick = () => handle(preview);
$("alsoReview").onchange = update;
$("complete").onclick = () => handle(() => write($("alsoReview").checked ? "complete-and-approve" : "complete-translation"));
$("syncReview").onclick = () => handle(() => write("complete-translation"));
$("approve").onclick = () => handle(() => write(changed(editor()) ? "complete-and-approve" : "approve"));
for (const action of ["save","reopen","ack"]) $(action).onclick = () => handle(() => write(action));
function drawList() {
    showFilters();
    if (state.page) {
        drawSidebar();
        drawRows();
    }
}
phone.onchange = drawList;
window.addEventListener("beforeunload",event => {
    if (state.dirty || state.autosave === "saving") {
        event.preventDefault();
        event.returnValue = "";
    }
});

let checking = false;
async function checkChanges() {
    if (checking || state.busy || state.conflict || !state.page || state.version < 0 || document.hidden) return;
    checking = true;
    try {
        const result = await api("version");
        if (result.version === state.version || state.busy || state.conflict || !state.page) return;
        if (!state.item) return await refresh(0);
        // Reindex the table only. The visible editor and its CAS token must describe the same version.
        if (await fetchPage(state.page.offset,{watching:true,preserveInline:true})) {
            state.version = state.page.version;
            drawSidebar();
            if (state.page.inputVersion !== state.item.inputVersion) {
                notice("diskChanged", () => discard() && refresh(state.index,state.item?.id), "reload");
            } else if ($("messageBar").querySelector('[data-i18n="diskChanged"]')) {
                notice("");
            }
        }
    } finally {
        checking = false;
    }
}

setupLanguage(() => {
    // Keep the edit token, textareas and preview arguments tied to the selected version.
    drawList();
    if (state.item) drawReviewLabels();
    refreshActivityLabel();
    refreshStatisticsLabel();
});
setupStatistics(definition);
setupActivity(refreshJob);
tools({state, refresh, write, discard, move});
setupExchange(state,refresh);
setupShortcuts();
setupReviewSplit(() => { if (state.page) range(); });
await handle(async () => {
    try {
        await refresh(0,linkedMessage,{locate:true});
    } catch (error) {
        if (linkedMessage == null || !["E-REF-MISSING","E-SCHEMA"].includes(error.diagnostic?.code)) throw error;
        notice("missingLink",() => refresh(0),"showAll");
    }
});
setInterval(() => handle(checkChanges),1500);
