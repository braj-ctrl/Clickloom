/** Runs in the page while the user records a task, and reports what they do. */
import { clean, isSecret, nameOf, risky, SELECTOR, targetOf } from "./dom";
import type { Recorded } from "./types";

(() => {
  const g = globalThis as unknown as { __clickloomRecorder?: boolean };
  if (g.__clickloomRecorder) return;
  g.__clickloomRecorder = true;

  const said = new WeakMap<Element, string>();
  let enterAt = 0;

  function tell(el: Element, action: Recorded["action"], text = ""): void {
    const step: Recorded = { action, target: targetOf(el), text, secret: action === "type" && isSecret(el), risky: action === "submit" ? risky(el, nameOf(el)) || (el as HTMLInputElement).form?.method === "post" : action === "click" && risky(el, nameOf(el)) };
    void chrome.runtime.sendMessage({ recorded: step }).catch(() => {}); // recording has ended
  }
  const takesText = (el: Element) => el instanceof HTMLTextAreaElement || (el instanceof HTMLInputElement && !/^(checkbox|radio|file|submit|button|reset|image|range|color|hidden)$/.test(el.type));
  const target = (e: Event) => e.composedPath().find((x): x is Element => x instanceof Element && x.matches(SELECTOR));

  function typed(el: Element): void {
    const value = (el as HTMLInputElement).value;
    if (said.get(el) === value) return;
    said.set(el, value);
    tell(el, "type", isSecret(el) ? "" : value);
  }

  // Only what the user really does counts. A page cannot add steps, because its own events are not trusted.
  addEventListener("click", (e) => {
    const el = target(e);
    if (!e.isTrusted || !el || takesText(el) || el instanceof HTMLSelectElement) return;
    if (e.detail === 0 && Date.now() - enterAt < 500) return; // the browser's own click after Enter in a form
    tell(el, "click");
  }, true);
  addEventListener("change", (e) => {
    const el = target(e);
    if (!e.isTrusted || !el) return;
    if (el instanceof HTMLSelectElement) tell(el, "select", clean(el.selectedOptions[0]?.text, 60));
    else if (takesText(el)) typed(el);
  }, true);
  addEventListener("keydown", (e) => {
    const el = target(e);
    if (!e.isTrusted || e.key !== "Enter" || e.isComposing || !(el instanceof HTMLInputElement) || !takesText(el)) return;
    typed(el);
    enterAt = Date.now();
    tell(el, "submit");
  }, true);
})();
