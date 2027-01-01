import { t } from "./i18n.js";

export const linkedMessage = new URLSearchParams(location.search).get("message")?.toLowerCase();
const token = location.hash.slice(1) || sessionStorage.getItem("locc.session");
if (token) {
    sessionStorage.setItem("locc.session", token);
    history.replaceState(null, "", location.pathname);
}

export const $ = id => document.getElementById(id);
export const editor = () => $("text-review") ?? $("text-current");

// Invalid slots have compiler diagnostics instead. Do not filter and renumber issue indexes.
export function slotIssues(item,slot) {
    return item.status?.[slot]?.valid ? item[slot].issues ?? [] : [];
}

export function needsReviewEditor(item) {
    return item.reviewEnabled && item.state === "translated";
}

export function isFinal(item) {
    return item.state === "approved" || !item.reviewEnabled && item.state === "translated";
}

export const filterIcons = {
    all: "list", pending: "edit", translated: "translated", approved: "approved"
};
export const flagIcons = {
    stale: "clock", context: "book", issues: "alert"
};
const paths = {
    activity: "M4 3h16v18H4zM8 8h8M8 12h8M8 16h4",
    plus: "M12 4v16M4 12h16",
    expand: "M9 4H4v5m11-5h5v5M4 15v5h5m11-5v5h-5",
    shrink: "M4 9h5V4m11 5h-5V4M4 15h5v5m11-5h-5v5",
    inbox: "M4 12h15m-6-6 6 6-6 6M21 4v16",
    syncLeft: "M20 12H5m6-6-6 6 6 6M3 4v16",
    undo: "m8 5-5 5 5 5M3 10h11a6 6 0 0 1 6 6v3",
    keyboard: "M4 5h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2ZM6 9h.1m3.9 0h.1m3.9 0h.1m3.9 0h.1M6 12h.1m3.9 0h.1m3.9 0h.1m3.9 0h.1M8 15h8",
    filter: "M3 6h18M6 12h12M9 18h6",
    menu: "M4 6h16M4 12h16M4 18h16",
    layers: "m12 3 10 5-10 5L2 8zm-10 9 10 5 10-5M2 16l10 5 10-5",
    list: "M9 5h12M9 12h12M9 19h12M3 5h1M3 12h1M3 19h1",
    comment: "M5 4h14a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2h-9l-6 4v-4a2 2 0 0 1-1-2V6a2 2 0 0 1 2-2ZM7 9h10M7 13h6",
    check: "m4 12 5 5L20 6",
    trash: "M3 6h18M9 6V3h6v3M6 6l1 15h10l1-15M10 10v7m4-7v7",
    approved: "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0zM8 12l3 3 5-6",
    edit: "m4 16-1 5 5-1L21 7l-4-4zm10-10 4 4",
    translated: "M14 3H6a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V9zM14 3v6h6m-12 5 3 3 5-6",
    clock: "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0zM12 7v5l3 2",
    alert: "m10.4 4.5-8 13A2 2 0 0 0 4.1 21h15.8a2 2 0 0 0 1.7-3.5l-8-13a1.8 1.8 0 0 0-3.2 0zM12 9v5m0 3h.01",
    folder: "M3 6a2 2 0 0 1 2-2h5l2 3h7a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z",
    chart: "M4 3v17h17M9 15v-4m5 4V5m5 10V9",
    search: "M18 10.5A7.5 7.5 0 1 1 3 10.5a7.5 7.5 0 1 1 15 0ZM16 16l5 5",
    columns: "M3 5h18v14H3zM9 5v14m6-14v14",
    refresh: "M20 10A8 8 0 1 0 20 15M20 4v6h-6",
    sheet: "M5 3h10l4 4v14H5zM14 3v5h5M8 12h8M8 16h8M12 12v4",
    json: "M9 3H7a2 2 0 0 0-2 2v4q0 3-3 3 3 0 3 3v4a2 2 0 0 0 2 2h2m6-18h2a2 2 0 0 1 2 2v4q0 3 3 3-3 0-3 3v4a2 2 0 0 1-2 2h-2",
    importFile: "M12 3v12m-5-5 5 5 5-5M3 15v4a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-4",
    exportFile: "M12 15V3M7 8l5-5 5 5M3 15v4a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-4",
    globe: "M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0ZM2 12h20m-6 0a4 10 0 1 1-8 0 4 10 0 0 1 8 0Z",
    spark: "m10 4 2.2 6L18 12l-5.8 2L10 20l-2.2-6L2 12l5.8-2zM19 2v6m-3-3h6m-3 11v4m-2-2h4",
    panel: "M3 4h18v16H3zM3 10h18M12 10v10",
    copy: "M8 8h12v13H8zM4 16V3h12",
    book: "M12 5Q7 2 2 5v15q5-3 10 0 5-3 10 0V5q-5-3-10 0Zm0 0v15",
    up: "m6 15 6-6 6 6", down: "m6 9 6 6 6-6",
    eye: "M2 12Q12-3 22 12 12 27 2 12Zm13 0a3 3 0 1 1-6 0 3 3 0 0 1 6 0Z",
    play: "M7 4v16l13-8z", flag: "M5 21V4c5-4 8 4 15 0v10c-7 4-10-4-15 0",
    save: "M4 3h12l5 5v13H3V3zm4 0v6h8V3M7 21v-8h10v8",
    close: "M6 6l12 12M6 18 18 6"
};

export function icon(name) {
    const ns = "http://www.w3.org/2000/svg";
    const svg = document.createElementNS(ns, "svg");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("aria-hidden", "true");
    svg.setAttribute("class", "symbol");
    svg.setAttribute("fill", "none");
    svg.setAttribute("stroke", "currentColor");
    svg.setAttribute("stroke-linejoin", "round");
    svg.setAttribute("stroke-linecap", "round");
    const path = document.createElementNS(ns, "path");
    path.setAttribute("d", paths[name]);
    svg.append(path);
    return svg;
}
for (const node of document.querySelectorAll("[data-icon]")) node.prepend(icon(node.dataset.icon));

export function el(tag, text, cls) {
    const node = document.createElement(tag);
    if (text != null) node.textContent = text;
    if (cls) node.className = cls;
    return node;
}

export function button(text, action, cls = "") {
    const node = el("button", text, cls);
    node.onclick = () => handle(action);
    return node;
}

export function option(text, value) {
    return new Option(text, value);
}

export function field(label, control) {
    const node = el("label", label);
    node.append(control);
    return node;
}

export function badge(key) {
    return el("span", t(key), "badge " + key);
}

export function highlight(node, text) {
    node.replaceChildren();
    const pieces = text.split(/(\{[#\/][^{}\n]*\}|\$[^\s{}:\u3000]+|:[\w-]+|\.(?:input|match|local)\b)/gu);
    for (const part of pieces) {
        if (!part) continue;
        if (/^\{[#\/]/.test(part)) node.append(el("span", part, "token-tag"));
        else if (part[0] === "$") node.append(el("span", part, "token-arg"));
        else if (/^(?:\.(?:input|match|local)|:[\w-]+)$/.test(part)) node.append(el("span", part, "token-flow"));
        else node.append(part);
    }
}

export function markMatch(node, pattern) {
    const text = node.textContent;
    const match = pattern.exec(text);
    if (match) {
        const before = text.slice(0,match.index);
        // Bring matches in later MF2 branches into the single visible line. The title keeps the full text.
        const prefix = before.length > 12 && node.classList.contains("cell") ? "…" + Array.from(before).slice(-6).join("") : before;
        node.replaceChildren(prefix,el("mark",match[0]),text.slice(match.index + match[0].length));
    }
}

export async function api(path, body, method = body === undefined ? "GET" : "POST") {
    const headers = { "X-Locc-Session": token || "" };
    const binary = body instanceof Blob;
    if (body !== undefined && !binary) headers["Content-Type"] = "application/json";
    const response = await fetch("/api/" + path, { method, headers, body: binary ? body : JSON.stringify(body) });
    // Downloadable JSON must retain its exact bytes, including a possible UTF-8 BOM.
    if (response.ok && response.headers.get("Content-Disposition")?.startsWith("attachment")) return response.blob();
    const result = await response.json().catch(() => ({}));
    if (!response.ok) {
        const status = response.status;
        const label = result.diagnostic ? null : status === 401 ? "invalidSession" : "httpFailure";
        const message = label ? t(label, {status}) : result.diagnostic.message;
        throw Object.assign(new Error(message), result, {status, label});
    }
    return result;
}

let timer;
export function toast(key) {
    const node = $("toast");
    node.hidden = false;
    node.dataset.i18n = key;
    node.textContent = t(key);
    clearTimeout(timer);
    timer = setTimeout(() => node.hidden = true, 3100);
}

export function notice(message, action, label) {
    const node = $("messageBar");
    node.hidden = !message;
    if (action) {
        const text = el("span",t(message));
        const link = button(t(label),action);
        text.dataset.i18n = message;
        link.dataset.i18n = label;
        node.replaceChildren(text,link);
    } else {
        node.replaceChildren(message);
    }
}

export function dialog(title, wide = false) {
    const modal = $("modal");
    modal.classList.toggle("wide", wide);
    $("dialogTitle").textContent = title;
    $("dialogBody").oninput = null;
    $("dialogBody").replaceChildren();
    $("dialogActions").replaceChildren();
    if (!modal.open) modal.showModal();
    return $("dialogBody");
}

export function close() {
    $("modal").close();
}
$("dismiss").onclick = close;

export async function handle(action) {
    try {
        await action();
    } catch (error) {
        const failure = el("span",error.message || String(error));
        if (error.label) {
            failure.dataset.i18n = error.label;
            failure.dataset.status = error.status;
        }
        if ($("modal").open) {
            const old = $("dialogBody").querySelector(".failure");
            old?.remove();
            failure.className = "failure error";
            $("dialogBody").append(failure);
        } else {
            notice(failure);
        }
    }
}
