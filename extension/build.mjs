// Builds dist/chrome and dist/firefox from one codebase.
// --test also grants access to 127.0.0.1, so automated tests need no click on the browser's own prompt.
import { build } from "esbuild";
import { cp, mkdir, readFile, rm, writeFile } from "node:fs/promises";

const test = process.argv.includes("--test");
const { version } = JSON.parse(await readFile("package.json", "utf8"));
const { chromeKey } = JSON.parse(await readFile("ids.json", "utf8"));
const FIREFOX_ID = "clickloom@clickloom.invalid";

for (const browser of ["chrome", "firefox"]) {
  const out = `dist/${test ? "test-" : ""}${browser}`;
  await rm(out, { recursive: true, force: true });
  await mkdir(out, { recursive: true });
  await build({
    entryPoints: ["background", "page", "record", "allow", "chat"].map((n) => `src/${n}.ts`),
    outdir: out, bundle: true, format: "iife", target: ["chrome120", "firefox140"], define: { __BROWSER__: JSON.stringify(browser) },
  });
  await cp("static", out, { recursive: true });
  const manifest = {
    manifest_version: 3,
    name: "Clickloom",
    version,
    description: "Lets the Clickloom app on your PC click, type and read on the sites you allow.",
    permissions: ["nativeMessaging", "scripting", "storage", "tabs", "alarms", "webNavigation", "downloads", ...(browser === "chrome" ? ["sidePanel", "contentSettings"] : [])],
    optional_host_permissions: ["https://*/*", "http://*/*"],
    ...(test && { host_permissions: ["http://127.0.0.1/*"] }),
    action: { default_title: "Open the Clickloom chat" },
    ...(browser === "chrome"
      ? { key: chromeKey, minimum_chrome_version: "120", background: { service_worker: "background.js" }, side_panel: { default_path: "chat.html" } }
      : {
          background: { scripts: ["background.js"] },
          sidebar_action: { default_panel: "chat.html", default_title: "Clickloom", open_at_install: false },
          browser_specific_settings: { gecko: { id: FIREFOX_ID, strict_min_version: "140.0", data_collection_permissions: { required: ["websiteContent", "browsingActivity"] } } },
        }),
  };
  await writeFile(`${out}/manifest.json`, JSON.stringify(manifest, null, 2));
}
