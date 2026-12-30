/** Runs inside the web page, in the extension's own isolated world. */
import type { Command } from "./types";
import { all, clean, isSecret, locate, nameOf, risky, roleOf, targetOf, visible } from "./dom";

interface Item {
  ref: number; role: string; name: string;
  value?: string; checked?: boolean; disabled?: boolean; options?: string[];
  /** True when using this element may send, pay, delete or otherwise commit something. */
  risky?: boolean;
}

(() => {
  const g = globalThis as unknown as { __clickloom?: (c: Command) => unknown };
  if (g.__clickloom) return;

  const MAX_ITEMS = 120, MAX_TEXT = 3000, MAX_READ = 20_000;
  let refs = new Map<number, Element>();

  class PageError extends Error { constructor(public code: string, m: string) { super(m); } }

  function snapshot() {
    refs = new Map();
    const items: Item[] = [];
    let total = 0;
    for (const el of all(document)) {
      if (el instanceof HTMLInputElement && el.type === "hidden") continue;
      if (!visible(el)) continue;
      total++;
      if (items.length >= MAX_ITEMS) continue;
      const ref = items.length + 1;
      const name = nameOf(el);
      const item: Item = { ref, role: roleOf(el), name };
      if (el instanceof HTMLInputElement) {
        if (el.type === "checkbox" || el.type === "radio") item.checked = el.checked;
        else if (el.type === "password") item.value = el.value ? "(hidden)" : "";
        else if (item.role !== "button") item.value = clean(el.value);
      } else if (el instanceof HTMLTextAreaElement) item.value = clean(el.value);
      else if (el instanceof HTMLSelectElement) {
        item.value = clean(el.selectedOptions[0]?.text);
        item.options = [...el.options].slice(0, 30).map((o) => clean(o.text, 60));
      }
      if ((el as HTMLButtonElement).disabled) item.disabled = true;
      if (risky(el, name)) item.risky = true;
      refs.set(ref, el);
      items.push(item);
    }
    const open = [...document.querySelectorAll("dialog[open],[role=dialog],[role=alertdialog],[aria-modal=true]")].filter(visible).at(-1);
    const dialog = open && (clean(open.getAttribute("aria-label")) || clean((open as HTMLElement).innerText, 300) || "(no text)");
    return { url: location.href, title: clean(document.title), text: clean(document.body?.innerText, MAX_TEXT), dialog, items, hiddenItems: total - items.length };
  }

  function find(ref: number): HTMLElement {
    const el = refs.get(ref);
    if (!el || !el.isConnected) throw new PageError("stale", `Element ${ref} is no longer on the page.`);
    if ((el as HTMLButtonElement).disabled) throw new PageError("disabled", `Element ${ref} is disabled.`);
    el.scrollIntoView({ block: "center", behavior: "instant" });
    return el as HTMLElement;
  }

  /** Finds a saved element again, and gives it a number that the other commands take. */
  function locateRef(c: Command & { name: "locate" }) {
    const found = locate(c.target);
    if (!found) throw new PageError("not_found", `"${c.target.name}" is not on the page.`);
    const ref = Math.max(1000, ...refs.keys()) + 1;
    refs.set(ref, found.el);
    const name = nameOf(found.el);
    return { ref, by: found.by, name, risky: risky(found.el, name) };
  }

  function click(ref: number) {
    const el = find(ref);
    const r = el.getBoundingClientRect();
    const at = { clientX: r.left + r.width / 2, clientY: r.top + r.height / 2, bubbles: true, composed: true, cancelable: true, view: window };
    let hit: Element | null = document.elementFromPoint(at.clientX, at.clientY);
    while (hit?.shadowRoot) { const inner = hit.shadowRoot.elementFromPoint(at.clientX, at.clientY); if (!inner || inner === hit) break; hit = inner; }
    const labels = [...((el as HTMLInputElement).labels ?? [])];
    if (hit && !el.contains(hit) && !hit.contains(el) && !labels.some((l) => l.contains(hit)))
      throw new PageError("covered", `Element ${ref} is covered by something else, such as a pop-up.`);
    el.dispatchEvent(new PointerEvent("pointerdown", at)); el.dispatchEvent(new MouseEvent("mousedown", at));
    el.focus();
    el.dispatchEvent(new PointerEvent("pointerup", at)); el.dispatchEvent(new MouseEvent("mouseup", at));
    el.click();
    return {};
  }

  function type(ref: number, text: string, secret?: boolean) {
    const el = find(ref);
    // The AI never fills in a password. The app asks the user for it and then says so here.
    if (isSecret(el) && !secret) throw new PageError("secret", "Only the user can fill in a password.");
    if (secret && !isSecret(el)) throw new PageError("not_secret", "This is not a password field, so the password was not typed.");
    el.focus();
    if (el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement) {
      if (el instanceof HTMLInputElement && /^(checkbox|radio|file|submit|button|reset|image)$/.test(el.type))
        throw new PageError("not_text", `Element ${ref} does not take text.`);
      // Sites built with React and similar only notice a change made through the native setter.
      const proto = el instanceof HTMLInputElement ? HTMLInputElement.prototype : HTMLTextAreaElement.prototype;
      Object.getOwnPropertyDescriptor(proto, "value")!.set!.call(el, text);
    } else if (el.isContentEditable) el.textContent = text;
    else throw new PageError("not_text", `Element ${ref} does not take text.`);
    el.dispatchEvent(new InputEvent("input", { bubbles: true, composed: true, data: text, inputType: "insertText" }));
    el.dispatchEvent(new Event("change", { bubbles: true }));
    return {};
  }

  function submit(ref: number) {
    const el = find(ref);
    el.focus();
    const key = { key: "Enter", code: "Enter", keyCode: 13, bubbles: true, composed: true, cancelable: true } as KeyboardEventInit;
    const goOn = el.dispatchEvent(new KeyboardEvent("keydown", key));
    el.dispatchEvent(new KeyboardEvent("keyup", key));
    const form = (el as HTMLInputElement).form;
    if (goOn && form) form.requestSubmit();
    return {};
  }

  function select(ref: number, option: string) {
    const el = find(ref);
    if (!(el instanceof HTMLSelectElement)) throw new PageError("not_select", `Element ${ref} is not a dropdown.`);
    const want = option.trim().toLowerCase();
    const o = [...el.options].find((x) => clean(x.text, 60).toLowerCase() === want || x.value.toLowerCase() === want);
    if (!o) throw new PageError("no_option", `There is no option "${option}".`);
    el.value = o.value;
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));
    return {};
  }

  function readTable() {
    const tables = [...document.querySelectorAll("table")].filter(visible).slice(0, 5);
    return { tables: tables.map((t) => [...t.rows].slice(0, 500).map((r) => [...r.cells].map((c) => clean(c.innerText, 200)))) };
  }

  /** Describes the element before the step, because the step may change or remove it. */
  function act(ref: number, step: () => unknown) {
    const target = targetOf(find(ref));
    step();
    return { target };
  }

  function run(c: Command): unknown {
    switch (c.name) {
      case "snapshot": return snapshot();
      case "target": return { target: targetOf(find(c.ref)) };
      case "click": return click(c.ref);
      case "type": return act(c.ref, () => type(c.ref, c.text, c.secret));
      case "locate": return locateRef(c);
      case "submit": return submit(c.ref);
      case "select": return act(c.ref, () => select(c.ref, c.option));
      case "scroll": scrollBy({ top: (c.direction === "up" ? -0.8 : 0.8) * innerHeight, behavior: "instant" }); return {};
      case "read": return { url: location.href, title: document.title, text: (document.body?.innerText ?? "").slice(0, MAX_READ) };
      case "read_table": return readTable();
      default: throw new PageError("unknown", "Unknown page command.");
    }
  }

  g.__clickloom = (c) => {
    try { return { ok: true, result: run(c) }; }
    catch (e) { return { ok: false, code: e instanceof PageError ? e.code : "failed", error: e instanceof Error ? e.message : String(e) }; }
  };
})();
