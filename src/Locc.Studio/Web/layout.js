import { $ } from "./ui.js";

// Keep the preferred split while a smaller window, comparison or warning constrains the actual size.
export function setupReviewSplit(updateRange) {
    const grip = $("reviewGrip");
    const review = $("review");
    const viewport = $("viewport");
    const storage = "locc.reviewHeight";
    let preferred = Number(sessionStorage.getItem(storage));
    let drag;
    function layout() {
        if (!grip.offsetWidth) return;
        const min = parseInt(getComputedStyle(review).minHeight,10);
        const max = Math.max(min,review.parentElement.clientHeight - $("messageBar").offsetHeight - 215);
        if (preferred) {
            review.style.setProperty("--review-height",Math.max(min,Math.min(max,preferred)) + "px");
        } else {
            review.style.removeProperty("--review-height");
        }
        grip.setAttribute("aria-valuemin",min);
        grip.setAttribute("aria-valuemax",max);
        grip.setAttribute("aria-valuenow",review.offsetHeight);
    }
    function resize(height) {
        preferred = Math.round(height);
        layout();
        if (preferred) sessionStorage.setItem(storage,review.offsetHeight);
        else sessionStorage.removeItem(storage);
    }
    grip.onpointerdown = event => {
        if (event.button !== 0) return;
        grip.setPointerCapture(event.pointerId);
        drag = {y:event.clientY,height:review.offsetHeight};
    };
    grip.onpointermove = event => {
        if (drag) resize(drag.height + drag.y - event.clientY);
    };
    grip.onlostpointercapture = () => drag = null;
    grip.ondblclick = () => resize(0);
    grip.onkeydown = event => {
        if (event.key === "Enter") resize(0);
        else if (event.key === "ArrowUp") resize(review.offsetHeight + 24);
        else if (event.key === "ArrowDown") resize(review.offsetHeight - 24);
        else return;
        event.preventDefault();
    };
    const observer = new ResizeObserver(() => requestAnimationFrame(() => {
        layout();
        if (viewport.clientHeight) updateRange();
    }));
    observer.observe(viewport);
    observer.observe(review.parentElement);
    layout();
}
