import { CHAT_KEY, ChatAction, ChatState } from "./types";

const el = <T extends HTMLElement>(id: string) => document.getElementById(id) as T;
const [lines, status, ask, askText, input] = [el("lines"), el("status"), el("ask"), el("ask-text"), el<HTMLTextAreaElement>("input")];
const secret = el<HTMLInputElement>("secret");
const button = { send: el<HTMLButtonElement>("send"), stop: el<HTMLButtonElement>("stop"), cont: el<HTMLButtonElement>("continue"), fresh: el<HTMLButtonElement>("new"), yes: el<HTMLButtonElement>("yes"), no: el<HTMLButtonElement>("no") };

let chat: ChatState | undefined;
let connected = false;
let drawn: string[] = [];

const tell = (action: ChatAction) => void chrome.runtime.sendMessage({ chat: action });

function draw(): void {
  status.textContent = !connected ? "Not connected. Start the Clickloom app on this PC." : chat?.running ? "Working…" : "";
  status.hidden = !status.textContent;
  // All text is set as plain text, because some of it comes from websites.
  const now = (chat?.lines ?? []).map((l) => JSON.stringify(l));
  if (now.join() !== drawn.join()) {
    const grew = drawn.length > 0 && drawn.every((d, i) => d === now[i]);
    const add = (chat?.lines ?? []).slice(grew ? drawn.length : 0).map(({ who, text }) => {
      const box = document.createElement("div");
      box.className = who === "You" ? "line you" : who === "Answer" ? "line answer" : who ? "line" : "line info";
      if (who && who !== "You") { const name = document.createElement("strong"); name.textContent = who; box.append(name); }
      const body = document.createElement("div"); body.textContent = text; box.append(body);
      return box;
    });
    if (grew) lines.append(...add); else lines.replaceChildren(...add);
    drawn = now;
    lines.scrollTop = lines.scrollHeight;
  }
  el("more").hidden = !chat?.more;
  el("empty").hidden = now.length > 0;
  if (chat?.ask && ask.hidden) {
    ask.hidden = false;
    secret.value = "";
    secret.hidden = !chat.ask.secret;
    el("ask-title").textContent = chat.ask.secret ? "Password needed" : "Allow this?";
    button.yes.textContent = chat.ask.secret ? "Fill in" : "Allow";
    (chat.ask.secret ? secret : button.no).focus();
  }
  if (!chat?.ask || !connected) ask.hidden = true;
  askText.textContent = chat?.ask?.text ?? "";
  input.disabled = button.send.disabled = !connected;
  button.stop.hidden = !connected || !chat?.running;
  button.cont.hidden = !connected || !chat?.canContinue;
  button.fresh.disabled = !connected || Boolean(chat?.running) || now.length === 0;
}

function send(): void {
  const text = input.value.trim();
  if (!text || !connected) return;
  tell({ do: "send", text });
  input.value = "";
}
el<HTMLFormElement>("form").onsubmit = (e) => { e.preventDefault(); send(); };
input.onkeydown = (e) => { if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); send(); } };
button.stop.onclick = () => tell({ do: "stop" });
button.cont.onclick = () => tell({ do: "continue" });
button.fresh.onclick = () => tell({ do: "new" });
const answer = (yes: boolean) => { if (chat?.ask) tell({ do: yes ? "yes" : "no", text: chat.ask.id, ...(yes && chat.ask.secret && { secret: secret.value }) }); secret.value = ""; };
button.yes.onclick = () => answer(true);
button.no.onclick = () => answer(false);

async function load(): Promise<void> {
  const s = await chrome.storage.session.get(["connected", CHAT_KEY]);
  connected = Boolean(s.connected);
  chat = s[CHAT_KEY] as ChatState | undefined;
  draw();
}
chrome.storage.session.onChanged.addListener(() => void load());
void chrome.runtime.sendMessage("connect");
void load();
