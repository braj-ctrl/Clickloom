import { CHAT_KEY, ChatAction, ChatState, Command, CommandError, HOST_NAME, PENDING_KEY, Reply, Request } from "./types";

declare const __BROWSER__: "chrome" | "firefox";

const LOAD_TIMEOUT = 30_000;
const PERMISSION_TIMEOUT = 120_000;
const TAB_KEY = "workTab";

let port: chrome.runtime.Port | undefined;
let queue: Promise<unknown> = Promise.resolve();

// ---------- connection to the desktop app ----------

function connect(): void {
  if (port) return;
  const p = chrome.runtime.connectNative(HOST_NAME);
  port = p;
  p.onMessage.addListener((m: Request | { type: "status"; connected: boolean } | { type: "chat"; state: ChatState }) => {
    if (m.type === "status") {
      void setStatus(m.connected);
      if (m.connected) p.postMessage({ type: "hello", browser: __BROWSER__, version: chrome.runtime.getManifest().version });
    } else if (m.type === "chat") {
      void chrome.storage.session.set({ [CHAT_KEY]: m.state });
    } else if (m.type === "command") {
      // One command at a time, in the order they arrive.
      queue = queue.then(() => answer(p, m));
    }
  });
  p.onDisconnect.addListener(() => {
    void chrome.runtime.lastError; // read it, so the browser does not log it as unhandled
    port = undefined;
    void setStatus(false);
  });
}

async function setStatus(connected: boolean): Promise<void> {
  await chrome.storage.session.set({ connected });
  await chrome.action.setBadgeText({ text: connected ? "on" : "" });
}

async function answer(p: chrome.runtime.Port, request: Request): Promise<void> {
  let reply: Reply;
  try {
    reply = { type: "result", id: request.id, ok: true, result: await run(request.command) };
  } catch (e) {
    const code = e instanceof CommandError ? e.code : "failed";
    reply = { type: "result", id: request.id, ok: false, code, error: e instanceof Error ? e.message : String(e) };
  }
  try { p.postMessage(reply); } catch { /* the app went away while the command ran */ }
}

chrome.runtime.onInstalled.addListener(connect);
chrome.runtime.onStartup.addListener(connect);
chrome.alarms.create("reconnect", { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener(connect);
chrome.runtime.onMessage.addListener((m: "connect" | { chat: ChatAction }, sender) => {
  // Only the extension's own pages may speak for the user, never a script inside a website.
  if (!sender.url?.startsWith(chrome.runtime.getURL(""))) return;
  if (m === "connect") connect();
  else if (m.chat) port?.postMessage({ type: "chat", ...m.chat });
});
connect();

// The toolbar button opens the chat beside the page.
if (__BROWSER__ === "chrome") void chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: true });
else chrome.action.onClicked.addListener(() => void (chrome as unknown as { sidebarAction: { toggle(): Promise<void> } }).sidebarAction.toggle());

// ---------- the tab the app works in ----------

/** Only this tab is ever touched. The user's other tabs are left alone. */
async function workTab(): Promise<chrome.tabs.Tab | undefined> {
  const id = (await chrome.storage.session.get(TAB_KEY))[TAB_KEY] as number | undefined;
  if (id === undefined) return undefined;
  try { return await chrome.tabs.get(id); } catch { return undefined; }
}

async function requireTab(): Promise<chrome.tabs.Tab & { id: number }> {
  const tab = await workTab();
  if (tab?.id === undefined) throw new CommandError("no_page", "No page is open. Open a page first.");
  return tab as chrome.tabs.Tab & { id: number };
}

function webUrl(text: string): URL {
  let url: URL;
  try { url = new URL(text); } catch { throw new CommandError("bad_url", `Not a web address: ${text}`); }
  if (url.protocol !== "https:" && url.protocol !== "http:") throw new CommandError("bad_url", "Only http and https pages can be opened.");
  return url;
}

async function waitForLoad(tabId: number): Promise<void> {
  const end = Date.now() + LOAD_TIMEOUT;
  while (Date.now() < end) {
    const tab = await chrome.tabs.get(tabId);
    if (tab.status === "complete") return;
    await sleep(100);
  }
  // A page that never finishes loading is often usable already, so carry on.
}

const sleep = (ms: number) => new Promise<void>((r) => setTimeout(r, ms));

// ---------- permission, one site at a time ----------

async function requireSite(address: string): Promise<void> {
  const url = webUrl(address);
  const origins = [`${url.protocol}//${url.hostname}/*`];
  if (await chrome.permissions.contains({ origins })) return;
  await chrome.storage.session.set({ [PENDING_KEY]: { origins, host: url.hostname } });
  const asking = await chrome.tabs.create({ url: chrome.runtime.getURL("allow.html") });
  const end = Date.now() + PERMISSION_TIMEOUT;
  try {
    while (Date.now() < end) {
      if (await chrome.permissions.contains({ origins })) return;
      const open = await chrome.tabs.get(asking.id!).then(() => true, () => false);
      if (!open) break;
      await sleep(300);
    }
  } finally {
    await chrome.storage.session.remove(PENDING_KEY);
    await chrome.tabs.remove(asking.id!).catch(() => {});
  }
  throw new CommandError("not_allowed", `The user did not allow access to ${url.hostname}.`);
}

// ---------- commands ----------

async function inPage(command: Command): Promise<unknown> {
  const tab = await requireTab();
  await waitForLoad(tab.id);
  await requireSite((await chrome.tabs.get(tab.id)).url ?? "");
  const target = { tabId: tab.id };
  await chrome.scripting.executeScript({ target, files: ["page.js"] });
  const [frame] = await chrome.scripting.executeScript({
    target,
    args: [command],
    func: (c: unknown) => (globalThis as unknown as { __clickloom: (c: unknown) => unknown }).__clickloom(c),
  });
  const out = frame?.result as { ok: true; result: unknown } | { ok: false; code: string; error: string } | undefined;
  if (!out) throw new CommandError("failed", "The page gave no answer.");
  if (!out.ok) throw new CommandError(out.code, out.error);
  return out.result;
}

/** Runs something that may load a new page, and waits for that page. */
async function thenSettle(command: Command): Promise<unknown> {
  const result = await inPage(command);
  const { id } = await requireTab();
  await sleep(400);
  await waitForLoad(id);
  return result;
}

async function run(c: Command): Promise<unknown> {
  switch (c.name) {
    case "open": {
      const url = webUrl(c.url);
      await requireSite(url.href);
      let tab = await workTab();
      if (tab?.id === undefined) tab = await chrome.tabs.create({ url: url.href });
      else await chrome.tabs.update(tab.id, { url: url.href, active: true });
      await chrome.storage.session.set({ [TAB_KEY]: tab!.id });
      await sleep(200);
      await waitForLoad(tab!.id!);
      return { url: (await chrome.tabs.get(tab!.id!)).url };
    }
    case "back": {
      const { id } = await requireTab();
      await chrome.tabs.goBack(id);
      await sleep(400);
      await waitForLoad(id);
      return {};
    }
    case "click":
    case "submit":
      return thenSettle(c);
    case "snapshot":
    case "type":
    case "select":
    case "scroll":
    case "read":
    case "read_table":
      return inPage(c);
    default:
      throw new CommandError("unknown", `Unknown command: ${(c as { name: string }).name}`);
  }
}

// A link that opens a new tab moves the work there.
chrome.tabs.onCreated.addListener(async (tab) => {
  const work = await workTab();
  if (work?.id !== undefined && tab.openerTabId === work.id && tab.id !== undefined && !tab.pendingUrl?.startsWith(chrome.runtime.getURL("")))
    await chrome.storage.session.set({ [TAB_KEY]: tab.id });
});
