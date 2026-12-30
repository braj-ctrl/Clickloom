import { PENDING_KEY } from "./types";

const site = document.getElementById("site")!;
const allow = document.getElementById("allow") as HTMLButtonElement;
const deny = document.getElementById("deny") as HTMLButtonElement;

// Loaded before the click: the browser only accepts the request directly inside a click.
let pending: { origins: string[]; host: string } | undefined;
void chrome.storage.session.get(PENDING_KEY).then((s) => {
  pending = s[PENDING_KEY] as typeof pending;
  site.textContent = pending?.host ?? "nothing (this request has ended)";
  allow.disabled = !pending;
});
allow.onclick = () => { if (pending) void chrome.permissions.request({ origins: pending.origins }); };
deny.onclick = () => window.close();
