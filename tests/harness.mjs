// Starts a Chrome with the test extension, connected to the bridge under a private pipe name.
import { execFileSync, spawn } from "node:child_process";
import { mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { homedir, tmpdir } from "node:os";
import path from "node:path";

const root = path.resolve(import.meta.dirname, "..");
const windows = process.platform === "win32";
// BROWSER=firefox tests Firefox. It is started through web-ext, which loads the extension for the session only.
export const firefox = process.env.BROWSER === "firefox";
const chrome = process.env.CHROME ?? "/usr/bin/google-chrome";
const dll = (p, n) => path.join(root, "src", p, "bin/Debug/net10.0", n);
// Chrome for Testing and Chromium look in different places.
const REG = ["Google\\Chrome", "Google\\Chrome for Testing", "Chromium", "Mozilla"].map((n) => `HKCU\\Software\\${n}\\NativeMessagingHosts\\org.clickloom.bridge`);

export const listen = (srv) => new Promise((r) => srv.listen(0, "127.0.0.1", () => r(`http://127.0.0.1:${srv.address().port}`)));

export async function startBrowser() {
  const { chromeId } = JSON.parse(await readFile(path.join(root, "extension/ids.json"), "utf8"));
  const firefoxId = "clickloom@clickloom.invalid";
  const profile = await mkdtemp(path.join(tmpdir(), "clickloom-"));
  const env = { ...process.env, CLICKLOOM_PIPE: "clickloom-test-" + process.pid };
  let program = dll("Clickloom.Bridge", "clickloom-bridge.exe");
  if (!windows) {
    program = path.join(profile, "bridge.sh");
    await writeFile(program, `#!/bin/sh\nexec dotnet "${dll("Clickloom.Bridge", "clickloom-bridge.dll")}"\n`, { mode: 0o755 });
  }
  // On Linux, Chrome reads the profile's folder and Firefox reads one in the home folder.
  const hosts = firefox && !windows ? path.join(homedir(), ".mozilla/native-messaging-hosts") : path.join(profile, "NativeMessagingHosts");
  await mkdir(hosts, { recursive: true });
  const manifest = path.join(hosts, "org.clickloom.bridge.json");
  await writeFile(manifest, JSON.stringify({ name: "org.clickloom.bridge", description: "test", path: program, type: "stdio", ...(firefox ? { allowed_extensions: [firefoxId] } : { allowed_origins: [`chrome-extension://${chromeId}/`] }) }));
  if (windows) for (const k of REG) execFileSync("reg", ["add", k, "/ve", "/t", "REG_SZ", "/d", manifest, "/f"]);
  const ext = path.join(root, "extension", "dist", firefox ? "test-firefox" : "test-chrome");
  const browser = firefox
    ? spawn(process.execPath, [process.env.WEB_EXT, "run", "--source-dir", ext, "--firefox", process.env.FIREFOX, "--no-input", "--no-reload", "--arg=-headless"], { env, stdio: "inherit" })
    : spawn(chrome, [`--user-data-dir=${profile}`, `--load-extension=${ext}`, `--disable-extensions-except=${ext}`, "--no-first-run", "--no-default-browser-check",
    "--no-proxy-server", ...(process.env.CI_NO_SANDBOX ? ["--no-sandbox"] : []), "--headless=new", "--remote-debugging-port=0", "about:blank"], { env, stdio: "ignore" });
  return {
    /** Runs one task with the command line version of the app. */
    run: (args) => new Promise((resolve) => {
      const p = spawn("dotnet", [dll("Clickloom.Cli", "clickloom-cli.dll"), ...args, ...(firefox ? ["--browser", "firefox"] : [])], { env });
      let out = ""; p.stdout.on("data", (d) => (out += d)); p.stderr.on("data", (d) => (out += d));
      p.on("close", (code) => resolve({ code, out }));
    }),
    /** Keeps the app's shared chat running, without its window. */
    async serveChat(args) {
      const p = spawn("dotnet", [dll("Clickloom.Cli", "clickloom-cli.dll"), "--chat", ...args], { env });
      await new Promise((resolve, reject) => { let out = ""; const see = (d) => { out += d; if (out.includes("READY")) resolve(); if (process.env.VERBOSE) console.log("APP " + d); }; p.stdout.on("data", see); p.stderr.on("data", see); p.on("close", () => reject(new Error(out))); });
      return () => new Promise((r) => { p.on("close", r); p.kill(); });
    },
    /** Opens one of the extension's own pages in Chrome. Returns a function that runs code in it. */
    async openPage(name) {
      const debug = `http://127.0.0.1:${(await readFile(path.join(profile, "DevToolsActivePort"), "utf8")).split("\n")[0]}`;
      const target = await (await fetch(`${debug}/json/new?chrome-extension://${chromeId}/${name}`, { method: "PUT" })).json();
      const ws = new WebSocket(target.webSocketDebuggerUrl);
      await new Promise((r) => (ws.onopen = r));
      let id = 0; const waiting = new Map();
      ws.onmessage = (e) => { const m = JSON.parse(e.data); waiting.get(m.id)?.(m.result); };
      const send = (method, params) => new Promise((r) => { waiting.set(++id, r); ws.send(JSON.stringify({ id, method, params })); });
      const run = async (expression) => { const r = await send("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true }); if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails)); return r.result.value; };
      run.picture = async (file) => {
        await send("Emulation.setDeviceMetricsOverride", { width: 380, height: 760, deviceScaleFactor: 2, mobile: false });
        await writeFile(file, Buffer.from((await send("Page.captureScreenshot", {})).data, "base64"));
      };
      return run;
    },
    async stop() {
      if (windows) try { execFileSync("taskkill", ["/pid", String(browser.pid), "/t", "/f"], { stdio: "ignore" }); } catch { /* already closed */ }
      else browser.kill();
      if (windows) for (const k of REG) execFileSync("reg", ["delete", k, "/f"]);
      await new Promise((r) => setTimeout(r, 1000));
      await rm(profile, { recursive: true, force: true, maxRetries: 5 }).catch(() => {});
    },
  };
}
