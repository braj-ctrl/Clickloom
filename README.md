# Clickloom

Tell Clickloom what to do on the web, and it does it in your own Chrome or Firefox: it opens pages, clicks, types, reads and searches. It is a free, open source Windows app with a browser extension.

**Early test version.** Not ready for everyday use.

- **Four agents work together.** A planner splits your goal into steps, a browser agent does them, a checker confirms each one, and a judge decides whether the whole goal is met. They share one AI model. Progress is saved, so a stopped task can continue later.
- **Chat where you like.** The Windows app and the extension's side panel show the same chat. You can follow a task, change it while it runs and answer its questions in either place.
- **History.** The app keeps your past tasks, encrypted on your PC. You can read them, run them again or delete them.
- **The AI runs on your PC.** The built-in Bonsai model (4B or 9B) is downloaded once. You can also connect Claude, DeepSeek or Gemini with your own key; then the text of the pages it works on goes to that company.
- **Private search.** SearXNG is packed in the app and runs on your PC.
- **You stay in charge.** The extension only works on websites you allow. Clickloom asks before steps that look risky, such as sending a form, buying or deleting, and it does not read password fields.

## Parts

| Folder | What it is |
| --- | --- |
| `extension/` | One extension for Chrome and Firefox (TypeScript, Manifest V3). It can only do a fixed list of actions. |
| `src/Clickloom.Core/` | The AI agent, the models, search and settings (C#, .NET 10) |
| `src/Clickloom.App/` | The Windows app (WPF) |
| `src/Clickloom.Bridge/` | The small program browsers start to talk to the app (native messaging) |
| `src/Clickloom.Cli/` | Runs one task from the command line, for testing |
| `search/` | Packs SearXNG with its own Python for Windows |
| `installer/` | The installer (NSIS). It needs no administrator rights. |

## Build

You need the .NET 10 SDK, Node 22, Python 3 with pip, and NSIS. On Windows use Git Bash.

```
./build.sh
```

This makes `out/Clickloom-Setup.exe`. The extensions are not in the browser stores yet, so the installer shows how to add them by hand.

## Test

```
(cd extension && npm ci && node build.mjs --test)
dotnet build src/Clickloom.Bridge && dotnet build src/Clickloom.Cli
node tests/e2e.mjs
```

`CHROME` sets the path of Chrome for Testing or Chromium; the normal Chrome no longer loads extensions from the command line. `tests/bench.mjs` gives a real AI model 20 short and 5 long tasks.

## Licence

Clickloom is under the MIT licence. SearXNG is under the AGPL-3.0 and stays a separate program, with its source code included. The files in `search/` are under the AGPL-3.0-or-later. See [THIRD-PARTY.txt](THIRD-PARTY.txt).
