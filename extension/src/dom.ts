/** How the extension names and finds things on a page. Shared by the page script and the recorder. */
import type { Target } from "./types";

export const SELECTOR = "a[href],button,input,select,textarea,summary,[contenteditable=''],[contenteditable=true],[onclick]," +
  ["button", "link", "checkbox", "radio", "tab", "menuitem", "combobox", "option", "switch", "textbox", "searchbox"].map((r) => `[role=${r}]`).join();
const RISKY = /\b(pay|buy|purchase|order|checkout|check out|send|submit|post|publish|delete|remove|erase|transfer|confirm|subscribe|unsubscribe|book|reserve|donate|sign up|register|cancel|apply|accept|agree)\b/i;

export const clean = (s: string | null | undefined, max = 100) => {
  const t = (s ?? "").replace(/\s+/g, " ").trim();
  return t.length > max ? t.slice(0, max - 1) + "…" : t;
};

export function* all(root: Document | ShadowRoot): Generator<Element> {
  for (const el of root.querySelectorAll("*")) {
    if (el.matches(SELECTOR)) yield el;
    if (el.shadowRoot) yield* all(el.shadowRoot);
  }
}

export function visible(el: Element): boolean {
  const r = el.getBoundingClientRect();
  if (r.width < 1 || r.height < 1) return false;
  return el.checkVisibility?.({ checkOpacity: true, checkVisibilityCSS: true } as CheckVisibilityOptions) ?? true;
}

/** A label can hold its own dropdown, whose options are not part of the name. */
function labelText(label: HTMLElement): string {
  if (!label.querySelector("select, textarea")) return label.innerText;
  const copy = label.cloneNode(true) as HTMLElement;
  copy.querySelectorAll("select, textarea, script, style").forEach((e) => e.remove());
  return copy.textContent ?? "";
}

export function nameOf(el: Element): string {
  const labelledBy = el.getAttribute("aria-labelledby")?.split(/\s+/)
    .map((id) => (el.getRootNode() as Document).getElementById?.(id)?.textContent ?? "").join(" ");
  const labels = (el as HTMLInputElement).labels;
  const label = labels?.length ? [...labels].map(labelText).join(" ") : "";
  const button = el instanceof HTMLInputElement && /^(submit|button|reset)$/.test(el.type) ? el.value || el.type : "";
  const inner = el instanceof HTMLSelectElement || el instanceof HTMLTextAreaElement ? "" : (el as HTMLElement).innerText;
  return clean(el.getAttribute("aria-label")) || clean(labelledBy) || clean(label) || clean(button) || clean(inner) ||
    clean(el.getAttribute("placeholder")) || clean(el.querySelector("img[alt]")?.getAttribute("alt")) ||
    clean(el.getAttribute("title")) || clean(el.getAttribute("name")) || "(no name)";
}

export function roleOf(el: Element): string {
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

export function risky(el: Element, name: string): boolean {
  const form = (el as HTMLButtonElement).form;
  const submits = form && (el as HTMLButtonElement).type === "submit";
  return Boolean(submits && form.method === "post") || (!(el instanceof HTMLInputElement && !/^(submit|button|image)$/.test(el.type)) &&
    !(el instanceof HTMLSelectElement) && !(el instanceof HTMLTextAreaElement) && RISKY.test(name));
}


/** The path from the page's root, such as "main > form:nth-of-type(2) > button". Empty inside a closed-off component. */
function pathOf(el: Element): string {
  const parts: string[] = [];
  for (let e: Element | null = el; e && e !== document.documentElement; e = e.parentElement) {
    const same = e.parentElement ? [...e.parentElement.children].filter((x) => x.tagName === e!.tagName) : [];
    parts.unshift(CSS.escape(e.tagName.toLowerCase()) + (same.length > 1 ? `:nth-of-type(${same.indexOf(e) + 1})` : ""));
    if (!e.parentElement && e.getRootNode() !== document) return "";
  }
  return parts.join(" > ");
}

export const isSecret = (el: Element) => el instanceof HTMLInputElement && el.type === "password";

/** Several ways to find the same element again later. */
export function targetOf(el: Element): Target {
  return { role: roleOf(el), name: nameOf(el), id: el.id, field: el.getAttribute("name") ?? "", path: pathOf(el), frame: frameName() };
}

function frameName(): string {
  return self === top ? "" : location.pathname;
}

/** Looks for the element in each way in turn. Says which way worked, or gives nothing when the page has no clear match. */
export function locate(t: Target): { el: Element; by: "name" | "id" | "field" | "position" } | undefined {
  if ((t.frame ?? "") !== frameName()) return undefined;
  const seen = [...all(document)].filter((el) => visible(el) && roleOf(el) === t.role);
  const atPath = (el: Element) => t.path !== "" && pathOf(el) === t.path;
  const only = (list: Element[]) => list.length === 1 ? list[0] : list.find((el) => t.id !== "" && el.id === t.id) ?? list.find(atPath);
  if (t.name !== "(no name)") {
    const named = seen.filter((el) => nameOf(el) === t.name);
    const el = only(named) ?? only(named.length ? [] : seen.filter((x) => nameOf(x).toLowerCase() === t.name.toLowerCase()));
    if (el) return { el, by: "name" };
    if (named.length) return undefined; // several look the same: guessing could click the wrong one
  }
  const id = t.id ? seen.find((el) => el.id === t.id) : undefined;
  if (id) return { el: id, by: "id" };
  const field = t.field ? seen.filter((el) => el.getAttribute("name") === t.field) : [];
  if (field.length === 1) return { el: field[0]!, by: "field" };
  const place = seen.find(atPath);
  return place && { el: place, by: "position" };
}
