/** Commands the desktop app may send. This list is the whole of what the extension can do. */
export type Command =
  | { name: "open"; url: string }
  | { name: "snapshot" }
  | { name: "click"; ref: number }
  | { name: "type"; ref: number; text: string }
  | { name: "submit"; ref: number }
  | { name: "select"; ref: number; option: string }
  | { name: "scroll"; direction: "up" | "down" }
  | { name: "back" }
  | { name: "read" }
  | { name: "read_table" };

export interface Request { type: "command"; id: number; command: Command }
export type Reply =
  | { type: "result"; id: number; ok: true; result: unknown }
  | { type: "result"; id: number; ok: false; code: string; error: string };

export class CommandError extends Error {
  constructor(public code: string, message: string) { super(message); }
}

export const HOST_NAME = "org.clickloom.bridge";
export const PENDING_KEY = "pendingSite";

/** What the user can do in the chat. For "yes" and "no", text is the id of the question. */
export interface ChatAction { do: "send" | "continue" | "stop" | "new" | "yes" | "no"; text?: string }
/** The chat as the app sees it. The app sends all of it on every change. */
export interface ChatState {
  goal: string; running: boolean; canContinue: boolean; more: boolean;
  lines: { who: string; text: string }[];
  ask: { id: string; text: string } | null;
}
export const CHAT_KEY = "chat";
