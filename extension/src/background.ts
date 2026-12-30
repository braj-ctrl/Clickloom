import { BrowserEvent, CHAT_KEY, ChatAction, ChatState, Command, CommandError, HOST_NAME, PENDING_KEY, Recorded, RECORD_KEY, Reply, Request } from "./types";

declare const __BROWSER__: "chrome" | "firefox";

const LOAD_TIMEOUT = 30_000;
const PERMISSION_TIMEOUT = 120_000;
const TABS_KEY = "workTabs";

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
    lastCommand = Date.now();
    const result = await run(request.command) as object;
    const news = events;
    events = [];
    reply = { type: "result", id: request.id, ok: true, result: { ...result, events: news } };
  } catch (e) {
    const code = e instanceof CommandError ? e.code : "failed";
    reply = { type: "result", id: request.id, ok: false, code, error: e instanceof Error ? e.message : String(e) };
  }
  try { p.postMessage(reply); } catch { /* the app went away while the command ran */ }
}

chrome.runtime.onInstalled.addListener(connect);
chrome.runtime.onStartup.addListener(connect);
chrome.alarms.create("reconnect", { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener(() => { connect(); endPopups(); });
chrome.runtime.onMessage.addListener((m: "connect" | { chat: ChatAction } | { recorded: Recorded }, sender) => {
  if (typeof m === "object" && "recorded" in m) { void recorded(m.recorded, sender.tab?.id); return; }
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

/** The tabs of this task: the one the app opened, and those that opened from it. The last one is where the work is. */
async function tabs(): Promise<number[]> {
  return ((await chrome.storage.session.get(TABS_KEY))[TABS_KEY] as number[] | undefined) ?? [];
}
const setTabs = (list: number[]) => chrome.storage.session.set({ [TABS_KEY]: list });

/** Only this tab is ever touched. The user's other tabs are left alone. */
async function workTab(): Promise<chrome.tabs.Tab | undefined> {
  for (const id of (await tabs()).reverse()) {
    const tab = await chrome.tabs.get(id).catch(() => undefined);
    if (tab) return tab;
  }
  return undefined;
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
  const start = Date.now();
  while (Date.now() - start < LOAD_TIMEOUT) {
    const tab = await chrome.tabs.get(tabId);
    // A new window is empty, and counts as complete, for a moment before its page starts to load.
    const empty = (!tab.url || tab.url === "about:blank") && Date.now() - start < 3000;
    if (tab.status === "complete" && !empty) return;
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

// ---------- recording what the user does ----------

let lastStep = 0, lastCommand = 0;

async function recordTab(): Promise<number | undefined> {
  return (await chrome.storage.session.get(RECORD_KEY))[RECORD_KEY] as number | undefined;
}

/** Only steps from the tab that is being recorded are passed on. */
async function recorded(step: Recorded, tabId: number | undefined): Promise<void> {
  if (tabId === undefined || tabId !== (await recordTab())) return;
  lastStep = Date.now();
  port?.postMessage({ type: "recorded", step });
}

async function startRecording(): Promise<unknown> {
  const [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
  if (tab?.id === undefined || !/^https?:/.test(tab.url ?? "")) throw new CommandError("no_page", "Open the website where the task starts, then start recording again.");
  await requireSite(tab.url!);
  await chrome.tabs.update(tab.id, { active: true });
  await chrome.storage.session.set({ [RECORD_KEY]: tab.id });
  await setTabs([tab.id]);
  await chrome.action.setBadgeText({ text: "rec" });
  await chrome.scripting.executeScript({ target: { tabId: tab.id, allFrames: true }, files: ["record.js"] });
  await recorded({ action: "open", text: tab.url!, secret: false, risky: false }, tab.id);
  return {};
}

async function stopRecording(): Promise<unknown> {
  await chrome.storage.session.remove(RECORD_KEY);
  await chrome.action.setBadgeText({ text: "on" });
  return {};
}

chrome.tabs.onUpdated.addListener(async (id, change) => {
  if (!change.url && change.status !== "complete") return;
  if (id !== (await recordTab())) return;
  // A new address without a click just before it was typed or picked by the user.
  if (change.url && change.status === "loading" && Date.now() - lastStep > 3000 && /^https?:/.test(change.url)) await recorded({ action: "open", text: change.url, secret: false, risky: false }, id);
  await recordHere(id);
});

async function recordHere(id: number): Promise<void> {
  try {
    const { url } = await chrome.tabs.get(id);
    if (id !== (await recordTab()) || !/^https?:/.test(url ?? "")) return;
    await requireSite(url!);
    await chrome.scripting.executeScript({ target: { tabId: id, allFrames: true }, files: ["record.js"] });
  } catch { /* the user did not allow this site, or left the page */ }
}

// ---------- commands ----------

type Answer = { ok: true; result: unknown } | { ok: false; code: string; error: string };
interface Look { url: string; text: string; whole?: boolean; items: { ref: number }[]; hiddenItems: number; dialog?: string; size: number; tables?: unknown[] }

// A page can hold frames, which are pages of their own. An element's number says which frame it is in: 20003 is the
// third element of frame 2 in this list, and numbers below 10000 are the page itself.
const FRAME = 10_000, FRAMES_KEY = "frames";

async function inPage(command: Command): Promise<unknown> {
  const tab = await requireTab();
  await waitForLoad(tab.id);
  await requireSite((await chrome.tabs.get(tab.id)).url ?? "");
  // Frames from sites the user has not allowed are left out by the browser.
  await chrome.scripting.executeScript({ target: { tabId: tab.id, allFrames: true }, files: ["page.js"] });

  if ("ref" in command) {
    const frames = ((await chrome.storage.session.get(FRAMES_KEY))[FRAMES_KEY] as number[] | undefined) ?? [];
    const frameId = command.ref < FRAME ? 0 : frames[Math.floor(command.ref / FRAME) - 1];
    if (frameId === undefined) throw new CommandError("stale", `Element ${command.ref} is no longer on the page.`);
    const [one] = await ask(tab.id, { ...command, ref: command.ref % FRAME }, [frameId]);
    return unpack(one?.answer);
  }
  const everywhere = command.name === "snapshot" || command.name === "read" || command.name === "read_table" || command.name === "locate";
  const answers = await ask(tab.id, command, everywhere ? undefined : [0]);
  const main = answers.find((a) => a.frameId === 0)?.answer;
  if (!everywhere) return unpack(main);

  const inner = answers.filter((a) => a.frameId !== 0 && a.answer?.ok);
  if (command.name === "locate") {
    if (main?.ok) return main.result;
    if (!inner.length) return unpack(main);
    await chrome.storage.session.set({ [FRAMES_KEY]: [inner[0]!.frameId] });
    const found = (inner[0]!.answer as { result: { ref: number } }).result;
    return { ...found, ref: found.ref + FRAME };
  }
  const page = unpack(main) as Look;
  if (command.name === "read_table") return { tables: [page, ...inner.map((a) => (a.answer as { result: Look }).result)].flatMap((l) => l.tables ?? []) };
  const parts = inner.map((a) => ({ frameId: a.frameId, look: (a.answer as { result: Look }).result }));
  if (command.name === "read") return { ...page, text: [page.text, ...parts.map((p) => p.look.text).filter((t) => t.trim().length > 20)].join("\n\n") };
  // Tiny frames only count visitors.
  const useful = parts.filter((p) => p.look.size > 2500 && (p.look.items.length > 0 || p.look.text)).slice(0, 5);
  await chrome.storage.session.set({ [FRAMES_KEY]: useful.map((p) => p.frameId) });
  useful.forEach(({ look }, i) => {
    page.items.push(...look.items.slice(0, 40).map((item) => ({ ...item, ref: item.ref + (i + 1) * FRAME })));
    if (look.text) page.text += ` [In a frame:] ${look.text.slice(0, 1000)}`;
    if (look.text.length > 1000) page.whole = false;
    page.dialog ??= look.dialog;
  });
  return page;
}

async function ask(tabId: number, command: Command, frameIds?: number[]): Promise<{ frameId: number; answer?: Answer }[]> {
  // A message box from the page stops everything in it until somebody answers. The answer is the user's to give.
  const box = setTimeout(() => port?.postMessage({ type: "notice", text: "The page is waiting. If it shows a message box, please answer it in the browser." }), 7000);
  try {
    const frames = await chrome.scripting.executeScript({
      target: frameIds ? { tabId, frameIds } : { tabId, allFrames: true },
      args: [command],
      func: (c: unknown) => (globalThis as unknown as { __clickloom?: (c: unknown) => unknown }).__clickloom?.(c),
    });
    return frames.map((f) => ({ frameId: f.frameId, answer: (f.result ?? undefined) as Answer | undefined }));
  } finally { clearTimeout(box); }
}

function unpack(out: Answer | undefined): unknown {
  if (!out) throw new CommandError("failed", "The page gave no answer.");
  if (!out.ok) throw new CommandError(out.code, out.error);
  return out.result;
}

/**
 * Chrome blocks popup windows after a click by an extension. So the site that is being worked on may open them, for as
 * long as the work goes on. Firefox has no such setting, so there the browser itself may still block some.
 */
async function allowPopups(address: string): Promise<void> {
  if (__BROWSER__ !== "chrome" || !/^https?:/.test(address)) return;
  const { protocol, hostname } = new URL(address);
  const allow = { primaryPattern: `${protocol}//${hostname}:*/*`, setting: "allow" as const };
  await chrome.contentSettings.popups.set(allow);
  await chrome.contentSettings.automaticDownloads.set(allow); // the same for a second download from one site
}
function endPopups(): void {
  if (__BROWSER__ !== "chrome" || Date.now() - lastCommand < 60_000) return;
  void chrome.contentSettings.popups.clear({});
  void chrome.contentSettings.automaticDownloads.clear({});
}

async function settle(tabId: number, ref: number, patience: number): Promise<void> {
  const frames = ((await chrome.storage.session.get(FRAMES_KEY))[FRAMES_KEY] as number[] | undefined) ?? [];
  const frameId = ref < FRAME ? 0 : frames[Math.floor(ref / FRAME) - 1] ?? 0;
  await ask(tabId, { name: "settle", patience }, [frameId]).catch(() => {});
}

/** Runs something that may load a new page, and waits for that page. */
async function thenSettle(command: Command & { ref: number }): Promise<unknown> {
  const { id, url } = await requireTab();
  await allowPopups(url ?? "");
  // Described first, because the step may close the window or load another page.
  const result = await inPage({ name: "target", ref: command.ref });
  try { await inPage(command); }
  catch (e) { if (e instanceof CommandError || await chrome.tabs.get(id).then(() => true, () => false)) throw e; }
  await sleep(200);
  const now = await workTab();
  if (now?.id === undefined) return result;
  await waitForLoad(now.id);
  // The page may still be fetching what the click asked for. If it was replaced, there is nothing to wait for.
  if (now.id === id) await settle(id, command.ref, 2500);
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
      if ((await tabs()).at(-1) !== tab!.id) await setTabs([tab!.id!]);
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
    case "close_tab": {
      // Only a tab that the work itself opened is closed, never one the user had.
      if ((await tabs()).length < 2) throw new CommandError("last_tab", "This is the only tab of this task, so it stays open.");
      await chrome.tabs.remove((await requireTab()).id);
      await sleep(300);
      return {};
    }
    case "wait_event": return waitFor(c.kind);
    case "record_start": return startRecording();
    case "record_stop": return stopRecording();
    case "type":
    case "select": {
      const result = await inPage(c);
      const tab = await workTab();
      if (tab?.id !== undefined) await settle(tab.id, c.ref, 300); // suggestions may appear while typing
      return result;
    }
    case "locate":
    case "snapshot":
    case "find":
    case "scroll":
    case "read":
    case "read_table":
      return inPage(c);
    default:
      throw new CommandError("unknown", `Unknown command: ${(c as { name: string }).name}`);
  }
}

// ---------- what happens in the browser ----------

// Listed here until the next answer to the app, which passes them on.
let events: BrowserEvent[] = [];
const waiting = new Set<() => void>();

function happened(e: BrowserEvent): void {
  events.push(e);
  if (events.length > 20) events.shift();
  for (const w of waiting) w();
}

/** While recording, the step before gets a note of what it caused, so that a replay can wait for the same thing. */
async function causedByUser(kind: BrowserEvent["kind"], tabId: number): Promise<void> {
  if (tabId === (await recordTab())) port?.postMessage({ type: "recorded", caused: kind });
}

// A link or script in the work tab opened a new tab or a popup window. The work moves there.
chrome.webNavigation.onCreatedNavigationTarget.addListener(async ({ sourceTabId, tabId }) => {
  const list = await tabs();
  if (list.at(-1) !== sourceTabId) return;
  const tab = await chrome.tabs.get(tabId).catch(() => undefined);
  if (!tab) return;
  const kind = (await chrome.windows.get(tab.windowId)).type === "popup" ? "popup" : "tab";
  await causedByUser(kind, sourceTabId);
  await setTabs([...list, tabId]);
  if ((await recordTab()) === sourceTabId) await chrome.storage.session.set({ [RECORD_KEY]: tabId });
  await waitForLoad(tabId).catch(() => {});
  await recordHere(tabId); // it may have loaded before it became the recorded tab
  const now = await chrome.tabs.get(tabId).catch(() => tab);
  happened({ kind, url: now.url || now.pendingUrl || "", title: now.title ?? "" });
});

// The tab was closed, by the page, the app or the user. The work goes back to the one that opened it.
chrome.tabs.onRemoved.addListener(async (id) => {
  const list = await tabs();
  if (!list.includes(id)) return;
  const left = list.filter((x) => x !== id);
  if (list.at(-1) === id) {
    await causedByUser("closed", id);
    if ((await recordTab()) === id && left.length) await chrome.storage.session.set({ [RECORD_KEY]: left.at(-1) });
  }
  await setTabs(left);
  const back = left.length ? await chrome.tabs.update(left.at(-1)!, { active: true }).catch(() => undefined) : undefined;
  if (list.at(-1) === id) happened({ kind: "closed", url: back?.url ?? "", title: back?.title ?? "" });
});

chrome.downloads.onCreated.addListener(async (d) => {
  // The browser does not say which tab started a download, so only one that comes right after a step here counts.
  if (Date.now() - Math.max(lastStep, lastCommand) > 5000) return;
  const work = await workTab();
  if (!work?.id) return;
  await causedByUser("download", work.id);
  happened({ kind: "download", url: d.url.slice(0, 500), title: "" });
});
chrome.downloads.onChanged.addListener(async ({ id, state }) => {
  if (!state || state.current === "in_progress") return;
  const [d] = await chrome.downloads.search({ id });
  if (d && Date.now() - lastCommand < 120_000) happened({ kind: state.current === "complete" ? "downloaded" : "download_failed", url: "", title: d.filename.split(/[\\/]/).at(-1) ?? "" });
});

/** Waits until something of this kind has happened. */
async function waitFor(kind: BrowserEvent["kind"]): Promise<unknown> {
  const end = Date.now() + 10_000;
  while (!events.some((e) => e.kind === kind)) {
    const left = end - Date.now();
    if (left <= 0) throw new CommandError("no_event", NOTHING[kind]);
    await new Promise<void>((r) => { waiting.add(r); setTimeout(r, left); }).finally(() => waiting.clear());
  }
  return {};
}
const NOTHING: Record<BrowserEvent["kind"], string> = {
  tab: "No new tab opened.", popup: "No popup window opened.", closed: "The window did not close.",
  download: "No download started.", downloaded: "The download did not finish.", download_failed: "",
};
