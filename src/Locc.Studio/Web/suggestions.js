import { t } from "./i18n.js";
import { $, button, editor, el, handle, highlight, isFinal, needsReviewEditor, slotIssues } from "./ui.js";

function passed(slot,status) {
    return slot?.aiReviewed && status?.valid && status.sealValid && !status.isStale && !status.needsReview &&
        !status.issueCount && !slot.issues?.some(issue => issue.ai);
}

function findings(item,write) {
    const list = $("aiFindings");
    list.replaceChildren();
    for (const slot of ["current","candidate"]) {
        for (const [index,issue] of slotIssues(item,slot).entries()) {
            if (!issue.ai || issue.resolved) continue;
            const row = el("div",null,"ai-finding");
            const text = el("div",null,"grow");
            const subject = el("span",t(slot) + " · " + t(issue.severity),"finding-label " + issue.severity);
            text.append(subject,el("span",issue.message));
            if (issue.suggestion) text.append(el("p",issue.suggestion,"muted"));
            const resolve = button(t("resolve"),() => write("resolve",{slot,issue:index}),"quiet");
            row.append(text,resolve);
            list.append(row);
        }
    }
    return list.childElementCount;
}

export function setupSuggestions(state,replaceDraft,write) {
    const panel = $("aiResults");
    const toggle = $("suggestionToggle");
    const apply = $("applySuggestion");
    const reject = $("rejectSuggestion");
    let item, proposal, checked, hasDetails, expanded;

    function show() {
        const next = state.item;
        if (item !== next) expanded = true;
        item = next;
        const status = item.status?.candidate;
        proposal = status?.aiOrigin && status.sealValid ? item.candidate : null;
        checked = item.reviewEnabled && passed(item.current,item.status?.current);
        const count = findings(item,write);
        hasDetails = !!proposal || count > 0;
        const draft = item.status?.current;
        panel.hidden = !item.edit || !hasDetails && !checked && !(draft?.aiOrigin && draft.valid &&
            draft.sealValid && !draft.isStale && !draft.needsReview && draft.state === "draft");
        if (panel.hidden) return;
        panel.classList.remove("passed");
        toggle.disabled = !hasDetails;
        if (hasDetails) $("suggestionTitle").textContent = t(proposal ? "aiProposal" : "aiFeedback");
        $("suggestionText").hidden = !proposal;
        if (proposal) {
            $("suggestionText").lang = item.locale;
            highlight($("suggestionText"),proposal.text);
        }
        $("aiFindings").hidden = !count;
    }

    function update() {
        if (panel.hidden || item !== state.item) return;
        const open = expanded && hasDetails;
        toggle.setAttribute("aria-expanded",String(open));
        $("suggestionBody").hidden = !open;
        $("suggestionActions").hidden = !open || !proposal;
        const field = editor();
        const dirty = field.value !== field.dataset.saved;
        if (!hasDetails) {
            $("suggestionTitle").textContent = t(!checked ? "aiDraft" : dirty ? "aiReview" : "aiPassed");
            $("suggestionStatus").textContent = t(!checked ? "aiDraftReady" : dirty ? "aiSavedVersion" : "manualReview");
            panel.classList.toggle("passed",!!checked && !dirty);
            return;
        }
        for (const control of $("aiFindings").querySelectorAll("button")) control.disabled = state.busy || state.dirty;
        let hint = "";
        if (proposal) {
            const status = item.status.candidate;
            const text = proposal.text.replace(/\r\n?/g,"\n");
            if (isFinal(item)) hint = "reviewedHint";
            else if (status.isStale || status.needsReview) hint = "outdatedSuggestion";
            else if (!status.valid || status.blocked) hint = "blockedSuggestion";
            else if (text === field.dataset.saved) hint = "matchingSuggestion";
            const applied = state.useCandidate && text === field.value;
            apply.disabled = state.busy || !!hint || applied;
            reject.disabled = state.busy || state.dirty;
            const label = t(applied ? "appliedSuggestion" : needsReviewEditor(item) ? "applyReview" : "applyTranslation");
            $("applyLabel").textContent = label;
            apply.title = label;
            apply.setAttribute("aria-label",label);
            $("applyShort").textContent = t(applied ? "appliedSuggestion" : "applyShort");
            if (!hint) hint = state.useCandidate ? "appliedHint" : item.reviewEnabled && passed(proposal,status) ? "aiCandidateChecked" : "aiNewDraft";
        }
        $("suggestionStatus").textContent = hint ? t(hint) : "";
    }

    toggle.onclick = () => {
        expanded = !expanded;
        update();
    };
    apply.onclick = () => {
        const field = editor();
        if (field.value !== field.dataset.saved && !confirm(t("replaceInput"))) return;
        state.useCandidate = true;
        replaceDraft(proposal.text);
    };
    reject.onclick = () => {
        if (confirm(t("declinePrompt"))) handle(() => write("reject",{slot:"candidate"}));
    };
    return {show,update};
}
