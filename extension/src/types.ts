/** Commands the desktop app may send. This list is the whole of what the extension can do. */
export type Command =
  | { name: "open"; url: string }
  | { name: "snapshot" }
  | { name: "click"; ref: number }
  | { name: "type"; ref: number; text: string; secret?: boolean }
  | { name: "submit"; ref: number }
  | { name: "select"; ref: number; option: string }
  | { name: "scroll"; direction: "up" | "down" }
  | { name: "find"; text: string }
  | { name: "back" }
  | { name: "read" }
  | { name: "read_table" }
  | { name: "locate"; target: Target }
  | { name: "target"; ref: number }
  | { name: "settle"; patience: number }
  | { name: "close_tab" }
  | { name: "wait_event"; kind: BrowserEvent["kind"] }
  | { name: "record_start" }
  | { name: "record_stop" };

/** Something that happened in the browser, often because of the last step. */
export interface BrowserEvent { kind: "tab" | "popup" | "closed" | "download" | "downloaded" | "download_failed"; url: string; title: string }

/** Several ways to find one element again. */
export interface Target { role: string; name: string; id: string; field: string; path: string;
  /** The address path of the frame it is in. Empty for the page itself. */
  frame?: string }
/** One thing the user did while recording. A password is never included. */
export interface Recorded { action: "open" | "click" | "type" | "select" | "submit"; target?: Target; text: string; secret: boolean; risky: boolean }

export interface Request { type: "command"; id: number; command: Command }
export type Reply =
  | { type: "result"; id: number; ok: true; result: unknown }
  | { type: "result"; id: number; ok: false; code: string; error: string };

export class CommandError extends Error {
  constructor(public code: string, message: string) { super(message); }
}

export const HOST_NAME = "org.clickloom.bridge";
export const RECORD_KEY = "recordTab";
export const PENDING_KEY = "pendingSite";

/** What the user can do in the chat. For "yes" and "no", text is the id of the question. */
export interface ChatAction { do: "send" | "continue" | "stop" | "new" | "yes" | "no"; text?: string; secret?: string }
/** The chat as the app sees it. The app sends all of it on every change. */
export interface ChatState {
  goal: string; running: boolean; canContinue: boolean; more: boolean;
  lines: { who: string; text: string }[];
  ask: { id: string; text: string; secret: boolean } | null;
}
export const CHAT_KEY = "chat";
