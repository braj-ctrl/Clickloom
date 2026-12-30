/** Runs inside the web page, in the extension's own isolated world. */
import type { Command } from "./types";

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
  const SELECTOR = "a[href],button,input,select,textarea,summary,[contenteditable=''],[contenteditable=true],[onclick]," +
    ["button", "link", "checkbox", "radio", "tab", "menuitem", "combobox", "option", "switch", "textbox", "searchbox"].map((r) => `[role=${r}]`).join();
  const RISKY = /\b(pay|buy|purchase|order|checkout|check out|send|submit|post|publish|delete|remove|erase|transfer|confirm|subscribe|unsubscribe|book|reserve|donate|sign up|register|cancel|apply|accept|agree)\b/i;

  let refs = new Map<number, Element>();

  class PageError extends Error { constructor(public code: string, m: string) { super(m); } }

  const clean = (s: string | null | undefined, max = 100) => {
    const t = (s ?? "").replace(/\s+/g, " ").trim();
    return t.length > max ? t.slice(0, max - 1) + "…" : t;
  };

  function* all(root: Document | ShadowRoot): Generator<Element> {
    for (const el of root.querySelectorAll("*")) {
      if (el.matches(SELECTOR)) yield el;
      if (el.shadowRoot) yield* all(el.shadowRoot);
    }
  }

  function visible(el: Element): boolean {
    const r = el.getBoundingClientRect();
    if (r.width < 1 || r.height < 1) return false;
    return el.checkVisibility?.({ checkOpacity: true, checkVisibilityCSS: true } as CheckVisibilityOptions) ?? true;
  }

  function nameOf(el: Element): string {
    const labelledBy = el.getAttribute("aria-labelledby")?.split(/\s+/)
      .map((id) => (el.getRootNode() as Document).getElementById?.(id)?.textContent ?? "").join(" ");
    const labels = (el as HTMLInputElement).labels;
    const label = labels?.length ? [...labels].map((l) => l.innerText).join(" ") : "";
    const button = el instanceof HTMLInputElement && /^(submit|button|reset)$/.test(el.type) ? el.value || el.type : "";
    const inner = el instanceof HTMLSelectElement || el instanceof HTMLTextAreaElement ? "" : (el as HTMLElement).innerText;
    return clean(el.getAttribute("aria-label")) || clean(labelledBy) || clean(label) || clean(button) || clean(inner) ||
      clean(el.getAttribute("placeholder")) || clean(el.querySelector("img[alt]")?.getAttribute("alt")) ||
      clean(el.getAttribute("title")) || clean(el.getAttribute("name")) || "(no name)";
  }

  function roleOf(el: Element): string {
    const role = el.getAttribute("role");
    if (role) return role;
    if (el instanceof HTMLAnchorElement) return "link";
    if (el instanceof HTMLSelectElement) return "select";
    if (el instanceof HTMLTextAreaElement) return "textbox";
    if (el instanceof HTMLInputElement) {
      if (/^(submit|button|reset|image)$/.test(el.type)) return "button";
      return el.type === "text" ? "textbox" : el.type;
    }
    return (el as HTMLElement).isContentEditable ? "textbox" : "button";
  }

  function risky(el: Element, name: string): boolean {
    const form = (el as HTMLButtonElement).form;
    const submits = form && (el as HTMLButtonElement).type === "submit";
    return Boolean(submits && form.method === "post") || (!(el instanceof HTMLInputElement && !/^(submit|button|image)$/.test(el.type)) &&
      !(el instanceof HTMLSelectElement) && !(el instanceof HTMLTextAreaElement) && RISKY.test(name));
  }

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
    return { url: location.href, title: clean(document.title), text: clean(document.body?.innerText, MAX_TEXT), items, hiddenItems: total - items.length };
  }

  function find(ref: number): HTMLElement {
    const el = refs.get(ref);
    if (!el || !el.isConnected) throw new PageError("stale", `Element ${ref} is no longer on the page.`);
    if ((el as HTMLButtonElement).disabled) throw new PageError("disabled", `Element ${ref} is disabled.`);
    el.scrollIntoView({ block: "center", behavior: "instant" });
    return el as HTMLElement;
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

  function type(ref: number, text: string) {
    const el = find(ref);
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

  function run(c: Command): unknown {
    switch (c.name) {
      case "snapshot": return snapshot();
      case "click": return click(c.ref);
      case "type": return type(c.ref, c.text);
      case "submit": return submit(c.ref);
      case "select": return select(c.ref, c.option);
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
