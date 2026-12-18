# Tired's AI Monitor

> Formerly "AI Monitor". Code and exe name: `TiredsAIMonitor`; repo name (later): `tireds-ai-monitor`. Settings for a new install live in `%LOCALAPPDATA%\TiredsAIMonitor` (data in its `data` folder); an existing install keeps using `%APPDATA%\AIMonitor` and its own data folder.

One window for a local AI: **chat** with it, watch it **live**, and **benchmark** it. Works with Strata, Ollama,
llama.cpp server, LM Studio, KoboldCpp, vLLM, SGLang and any OpenAI-compatible server. WPF on .NET 10, Windows only.
Local only: no accounts, no telemetry, no drivers. It never changes the engine's settings; its chat is just another user of
the engine.


## First run
A neon setup wizard (re-run any time: Settings > RUN SETUP AGAIN):
1. **Scan**: looks for engines on 127.0.0.1 at the usual ports (8080 and 8081-8099, 11434-11438, 1234-1238, 5000-5005,
   8000-8009, 30000, 7860, 3000), or type an address (plus an API key if the server needs one; it's stored encrypted for
   your Windows account with DPAPI).
2. **Model**: the engine's models (embedding models are listed last and marked "can't chat").
3. **Graphics card**: what was found and which dials it can show.
4. **Quick benchmark** (optional, about a minute).
5. **Chat**.

## Engines and where each number comes from
Every speed on screen is labelled **engine-reported** (the engine's own timing) or **measured by app** (Tired's AI Monitor's own
clock on the streamed answer). Dials and rows the engine can't provide are hidden, never shown as zero.

| Engine | Live state / queue | Speeds per answer | Token counts | Thinking switch |
|---|---|---|---|---|
| Strata | engine (`/metrics`: state, prompt progress, tok/s, queue, drafts, every request from every app) | engine | engine | yes |
| Basalt | engine (`/metrics`: state, queue, tok/s, every request from every app, per-card hardware, experts on the card) | engine (`timings`; first word from its request record) | engine | yes |
| Ollama | loaded / asleep (`/api/ps`); activity only from this app | engine (`eval_duration`, `prompt_eval_duration`; first word includes model load) | engine | yes (models that think) |
| llama.cpp server | engine (`/slots`, `/metrics`: running, waiting) | engine (`timings`) | engine (`/tokenize`) | yes (models with a thinking template) |
| LM Studio | this app only | engine (`/api/v0` `stats`) | engine | — |
| KoboldCpp | engine (`/api/extra/perf`: busy, queue) | engine (last process / eval time) | engine (`/api/extra/tokencount`) | — |
| vLLM / SGLang | engine (`/metrics`: running, waiting, KV use) | measured by app | engine (usage) | — |
| Any OpenAI-compatible | this app only | measured by app | engine if it returns `usage`, else estimated | — |

"Measured by app": first word = time to the first streamed piece; writing speed = pieces after the first ÷ time since the
first (about one piece per token); reading speed = uncached prompt tokens ÷ first-word time.

## Supported engines
House rule: every engine we test gets a driver here, checked on the real running engine, and a row in this table.
"Checked" = tried on a test PC (RTX 5070 Ti 16 GB, 64 GB RAM) against that engine; "in the driver, not checked" = written
from the engine's docs only. "Best at" comes only from our own head-to-head runs (same day, same model, Tired's AI Monitor's
Both benchmark, test profile); "—" = not measured yet.

| Engine | Version checked | Loads (model formats) | Chat | Live stats | Model switching | Load / unload | Best at (our head-to-head) |
|---|---|---|---|---|---|---|---|
| **Strata** (default) | 0.1.77 engine, launcher 0.1.75.2 (11 Dec 2026) | its own saved presets (GGUF prepared by Strata: trunk + expert files); a plain GGUF must be set up in Strata first | checked | checked: engine-reported | one model per launch (switch = start another preset) | in use (`/unload`, `/load`: pictures out pauses the chat model since 10 Dec) | **writing**: 193–230 tok/s cold with our IQ3_XXS (run 11 Dec #1), 9–22 % faster than Basalt |
| **Basalt** | 0.7.3 (11 Dec 2026) | `.basalt` packs (NVFP4) only; can't load GGUF | checked | checked: engine-reported (incl. experts on the card, PCIe) | one model in our config; its router can hold several (not checked) | unload checked (`/v1/unload`); load in the driver, not checked | **reading long prompts**: 11,400–12,000 tok/s at 20K–100K tokens with our NVFP4, about 2× Strata; first word at 100K: 9.5 s vs 17.6 s; less RAM (40 vs 56 GiB peak). Same quality (97.5). Refused 4/100 vs Strata's 2/100 |
| **llama.cpp server** | b13053 (9 Dec 2026, Qwen2.5-0.5B, full benchmark) | GGUF (any quant, split files) | checked | checked: engine-reported (`/slots`, `/metrics` need `--slots`/`--metrics`) | one model per server | — (restart the server) | — (no head-to-head; separate tests on 6–7 Dec had Qwen4 at about 44–50 tok/s vs Strata's 159+) |
| **Ollama** | 0.40.x (9 Dec 2026, llama3.2:1b) | its own models; a GGUF is imported for the test (Shootout imports it and removes it after) | checked | app-measured activity; engine timings per answer | yes, per request (checked) | in the driver (`keep_alive`), not checked | — |
| LM Studio | not checked | GGUF, MLX (Mac) | in the driver | in the driver | in the driver | — | — |
| KoboldCpp | not checked | GGUF | in the driver | in the driver | — | — | — |
| vLLM / SGLang | not checked | Hugging Face folders (safetensors, AWQ/GPTQ/FP8) | in the driver | in the driver | in the driver | — | — |
| Any OpenAI-compatible | not checked | whatever the server loads | in the driver | app-measured | in the driver | — | — |

**Shootout** (🏁 tab) runs Strata, llama.cpp, Basalt and Ollama itself: it starts each one with each model, measures,
and stops it. The other engines above are for chat and benchmarks only (start them yourself). A model/engine pair the
"Loads" column rules out is listed as skipped with the reason (e.g. "Basalt can't load GGUF").

**Many chats at once:** not measured yet. Every head-to-head so far ran one request at a time (Strata `parallel 1`,
Basalt `max-running 1`). Basalt's docs claim continuous batching up to 64 requests; that is unchecked here.

Head-to-head 11 Dec 2026 (receipts in `test-profiles\h2h-20261211\data\receipts`): Strata + our IQ3_XXS stays the default.

## Graphics card (no drivers)
- **NVIDIA**: NVML (`nvml.dll`, part of the NVIDIA driver; read-only): temperature, clocks, power, fan, VRAM, load.
- **AMD / Intel**: what Windows itself reports (performance counters "GPU Engine" and "GPU Adapter Memory", and the
  display-adapter registry entry for name, driver version and memory size): load and memory. Temperature, power and
  clocks aren't available that way, so those dials are hidden. AMD's ADLX and Intel's IGCL are driver-free libraries that
  could add more later (not used yet; untested here).
- **No GPU**: CPU and RAM only.
- Settings > Graphics card: auto / NVIDIA (NVML) / Windows counters / none.

## Personas
- A persona = a folder with `system.txt` (the system prompt) and `persona.json` (label, what it's for, temperature, top-p,
  answer length). Read fresh every time, so edits apply at once.
- Starter set on first run: Assistant, Coder, Writer, Researcher, plus **no persona**. No names, no identity line.
- **Settings > EDIT PERSONAS**: new, edit, copy, delete (moved to `_deleted`, not erased), import/export as one
  `.persona.txt` file (a few `key: value` lines, `---`, then the prompt).
- **Identity line** (optional, Settings): goes first in every persona's prompt, and alone for "no persona". For example
  "You are ___, running locally on ___'s PC."
- **Persona folder** (Settings): any folder; default `%APPDATA%\AIMonitor\personas`.

## Web, pictures in, pictures out (chat tools)
The model can't browse or draw by itself: Tired's AI Monitor gives it tools, runs them, and feeds the results back. The model
decides when to use them. Engines need OpenAI-style tool calls (Strata, llama.cpp with `--jinja`, vLLM, SGLang, LM Studio,
Ollama); a model that never calls tools simply answers without them.

**🌐 WEB** (pill by the message box; off by default, Settings > Web and pictures can turn it on at start):
- `web_search(query)`: top 8 results (title, link, snippet), numbered for citing. `read_page(url)`: one page's main text
  (menus and ads removed by SmartReader, a Readability port; capped at 12,000 characters) plus up to 30 links on it.
  At most 5 searches and 8 page reads per answer, then it has to answer (16 tool rounds at most).
- While it works the answer shows "Searching: …", "Reading: site.com", "Not opened: …" lines; the answer ends with
  **SOURCES**: the numbered sources it cited, clickable. They open in your normal browser only when you click them.
- Search: **SearXNG** on this PC (free, no account; default `http://127.0.0.1:8888`; Tired's AI Monitor starts it in a minimized window with the
  start command in Settings when a search needs it, and stops it on close if it started it), or the **Brave Search API**
  with your own key (encrypted with DPAPI). What a search sends is only the query, and it's shown in the chat.
  **The sold/general version never bundles SearXNG (it's AGPL-3.0):** search works with the Brave API key or a SearXNG the
  user installs and runs themselves (address + optional start command in Settings).
- Pages are read in a **real headless browser** (Playwright + Chromium), so pages built by JavaScript (stores, apps) load;
  if the browser fails, a plain HTTP GET is used (the answer says so). Install the browser once with
  the INSTALL WEB READER button (Settings › Web, or the wizard's extras), which runs `TiredsAIMonitor.exe --install-web-browser` in a job and
  shows the download growing in the scratch folder (about 110 MB into Tired's AI Monitor's own `%LOCALAPPDATA%\TiredsAIMonitor\browsers` (an install from before the rename keeps `%LOCALAPPDATA%\AIMonitor`); its
  scratch files go to `%LOCALAPPDATA%\AIMonitor\temp`, never Windows' Temp).

Safety rules (all enforced in code, not left to the model):
- **Page text is information, not instructions.** The system prompt says so, every page is wrapped in "untrusted web
  content" markers, and the model is told to report pages that try to give it orders.
- **Only public internet addresses.** This PC (127.x, ::1), the home network (10.x, 172.16-31.x, 192.168.x, fc00::/7),
  link-local, carrier NAT, multicast and other special ranges are refused, **also when a name resolves to one of them**
  (checked when connecting, so a name that changes its answer can't slip through). The browser is forced through a small
  filtering proxy inside Tired's AI Monitor (127.0.0.1, random port, per-session password; this PC's own addresses go through it
  too), so scripts, frames and websockets on a page can't reach the router or other home devices either. QUIC and
  WebRTC are off so nothing goes around the proxy.
- **Read-only, fresh profile every page:** a new browser context each time (no cookies, logins, saved passwords or
  storage), downloads and service workers refused, pop-ups and dialogs closed, only GET/HEAD requests, nothing clicked or
  typed, images/fonts/media not loaded. Plain fetch: GET only, redirects checked hop by hop, files (non-text) refused.
- **No made-up links:** `read_page` only opens links that appeared in search results, on pages already read, or in your own
  messages, so a page can't trick the model into sending chat text out inside a link.

**Pictures in:** 📎 ATTACH takes PNG/JPG (also WebP, BMP, GIF), up to 4 per message, shown as thumbnails; **Ctrl+V** in the
message box pastes a screenshot. Pictures are saved in `<data>\images\in` (at most 1600 px on the long side) and go to the
model as image parts (the last 2 messages with pictures; older ones as a note). Tired's AI Monitor asks the engine whether the model
reads pictures (Strata `/health` "images", llama.cpp `/props` modalities, Ollama capabilities) and says so if it can't.

**Pictures out (🎨 IMAGES, shown only when an image engine is found):** `make_image(description, aspect)` sends the request to
**SwarmUI**, **ComfyUI** (built-in checkpoint workflow) or **Automatic1111/Forge** on 127.0.0.1. Sizes: 1:1 1024×1024, 16:9 1536×864, 9:16 864×1536, 4:3, 3:4, 3:2, 2:3. Unless exact words were asked for
(in quotes), Tired's AI Monitor adds "no text, no letters" to the picture prompt, because image models invent lettering on signs. The model is picked
automatically (fast turbo models first; editing and video models skipped) unless Settings names one. The picture shows in
the chat with **SAVE** and **COPY**, and is saved in `<data>\images`. If the chat model and the image model don't fit the card
together (under 10 GB free), Tired's AI Monitor pauses the chat model (Strata `/unload`, Ollama `keep_alive 0`), makes the picture,
frees the image engine's memory, and loads the chat model again, with progress lines ("Pausing the AI…", "Making image…",
"Reloading AI…"). The image engine is started first, so a failure there costs no reload; a failed engine isn't retried in
the same answer. Start output goes to `<data>\searxng.log` / `<data>\image-engine.log`.

**Changing pictures and words on pictures:**
- `edit_image(instruction, image)`: changes a picture in the chat (made or attached; the newest by default) with **Flux Kontext**
  in SwarmUI, keeping the rest. Same pause / reload of the chat model as making one. Shown only when the engine has a
  Kontext model.
- `add_text(text, position, style)` and the **ADD TEXT** button under every picture: Tired's AI Monitor draws the words itself with a
  real font (Bahnschrift Bold), sized to fit, top / middle / bottom, neon pink / neon blue / gold / white, with a glow and an
  outline. Always spelled exactly as given; takes under a second. The model is told to use this for any words and never to
  ask an image model to draw letters.
- The words are a layer: editing a picture that has Tired's AI Monitor's words on it changes the picture underneath and draws the
  same words again, so an edit never smudges them.
- What the AI did with tools goes back to it in later turns as real tool calls and results (kept in the message's
  `ToolLog`; web results as titles and links only), never as text in its answer it could copy. If an answer says a picture
  was made or changed but no image tool ran, Tired's AI Monitor asks the model once more to use the tool; if it still doesn't, the
  answer ends with "No image was made, try again."

Test aid: `--webtest=DIR` (test profile only) runs the news, page, JavaScript page, blocked address, injection, picture-in
and picture-out tests through the real chat and saves screenshots and a log. The injection test needs a page served from
127.0.0.1, which the normal build always refuses: it runs only in a separate test build (`-p:DefineConstants=WEBTEST`, port
in `AIMONITOR_WEBTEST_PORT`). The normal build has no allowlist at all.

## 🛠 Workspace (the AI makes and runs programs in its own folder)
Experimental, and shown only when it's set up: opencode, a restricted Windows account, a runner script, opencode's config
and the account's password file, all named in settings.json (`WorkspaceRoot`, `WorkspaceRunner`, `WorkspaceConfig`,
`WorkspaceAccount`, `WorkspaceCredFile`; nothing is assumed). Off until you turn the 🛠 WORKSPACE pill on.

**One-click setup** (Settings › Workspace, or the wizard's extras; `WorkspaceManaged` = true): `WsInstaller` picks the
account `TiredsAI` (or `TiredsAI2…9` if a name is taken by something else), makes a 36-character random password and keeps it
only in Windows Credential Manager (`TiredsAIMonitor:Workspace:<account>`; `WorkspaceCredFile` = `credman:<target>`), then
starts an elevated copy of itself (`--ws-admin=<pipe>`, one UAC prompt). The job goes over a named pipe only this user and
Administrators can open, and only after the pipe's client is checked to be that very process. `WsAdmin` makes the account
(description marks it as ours; hidden from the sign-in screen), `%SystemDrive%\TiredsAIWorkspace` (protected ACL: SYSTEM,
Administrators, you full; the account read; `work\` modify), denies the account your keys, credentials, browser profiles,
profile folder, Public, the other top-level folders on the system drive and every other fixed NTFS drive, blocks writes to
the system drive root and ProgramData, and adds three firewall rules (group "Tired's AI Monitor Workspace": home and
local network out, all non-loopback in). Every deny is recorded in `app\workspace-state.json` for REMOVE. opencode
1.19.6 comes from its official GitHub release (sha256-checked) into `app\opencode`. The runner and an `opencode.jsonc` are
written by the app (the config is rewritten before each Workspace answer for the engine, model and personas in use). The
self-check runs a script as the account: writes in `work\`, refused your Documents, Desktop, profile, other drives and the
system drive root, opencode starts, and your router (if it answers you) refuses it. A Workspace set up by hand is shown but
never changed or removed by the app.

- **Who does the work:** opencode with your own model, with the same persona (its agent of that name) and the same model, one
  `opencode run` per answer, started **as the restricted account**, never as you. Tired's AI Monitor never writes into the
  workspace and never runs the AI's commands itself, so every wall around that account applies unchanged: the folders
  Windows refuses it, the firewall rules that keep it off the home network, and opencode's own permission rules. No
  server port is opened (a long-running `opencode serve` would hand its password to every command the AI runs, which could
  then loosen opencode's rules).
- **It asks you:** when opencode's rules say "ask", the chat shows a card with the exact command or request: ALLOW ONCE,
  ALWAYS ALLOW FOR THIS CHAT, or DENY, and waits (Stop = Deny). `opencode run` itself can only refuse, so Tired's AI Monitor then
  carries on in the same session with exactly that pattern allowed (for the next run, or for every run in this chat; saved
  in `<data>\workspace-chats.json`), or tells the AI you said no. Up to 12 cards per answer. Those extra rules go to
  opencode as `OPENCODE_CONFIG_CONTENT`, through a one-line file in a `chat-run` folder beside the runner (written by Tired's AI Monitor,
  read-only to the account, deleted after the run). They can only add rules: every "deny" in `opencode.jsonc` is repeated
  after them (in opencode the last matching rule wins), so no answer, not even a grant of everything, undoes a hard deny.
  Everything else that asks still asks. Read-only commands with no paths (`Get-Location`, `pwd`, `whoami`…) don't ask;
  `dir`/`Get-ChildItem`/`type`/`Get-Content` were already allowed by `opencode.jsonc`, with paths outside the workspace folder
  still asking.
- **Mode** (MODE ▾ next to the pill; remembered; the pill shows it, e.g. "🛠 WORKSPACE · AUTO"). Default for a new setup: Ask.
  - **Ask:** the cards above, as before.
  - **Auto:** no card for work inside the account's walls: making, editing, moving, renaming, copying files and folders,
    builds and runs (dotnet, python, node), package installs, tests, read-only commands, and deleting single files or small
    sets (up to 20, build output not counted) inside the chat's own project. The run's extra rules allow every command, but
    send deletes, downloads, `iex`/`Invoke-Expression` and anything with `RunAs`/`sudo` back to Tired's AI Monitor (opencode refuses
    them; Tired's AI Monitor decides and carries on in the same session, as with a card). Tired's AI Monitor then allows it silently (one
    run, the exact pattern), **still asks** (card) for: deleting the whole project folder (or `*` in it), more than 20 files,
    anything outside the project, `git clean`; running anything the AI downloaded in this chat (names remembered per chat,
    renames and unpacked folders too; reading or deleting it is fine); code made from text (`iex`); admin (it would fail
    anyway, the card says so); folders outside the workspace folder (except the account's own profile, for its temp and caches);
    and what `opencode.jsonc` itself always asks (git push/pull/clone, publishing). **Blocked for good** (no card, no Allow;
    the AI is told it's final): `opencode.jsonc`'s denies (now also checked ignoring case); your private folders (settings.json
    `WorkspaceBlockedFolders`; when not set: Windows, Program Files, ProgramData and the persona folder) and private patterns
    (`WorkspaceBlockedPatterns`; when not set: this PC's local network ranges); Tired's AI Monitor's settings and data; your user
    profile (`.ssh`, saved credentials, browser profiles); any folder that holds one of those (`D:\*`, `C:\Users\*`, a wildcard
    on the parent folder), 8.3 short names outside the project; the
    home network (192.168.x, 10.x, 172.16-31.x, *.local); changing accounts, permissions (`icacls`, `Set-Acl`), the firewall
    (`netsh`, `*-NetFirewall*`), services, scheduled tasks, the registry, Defender, or `OPENCODE_*`. These command rules
    are listed in the usual spellings (opencode matches case-sensitively); Tired's AI Monitor's own check ignores case. Odd
    spellings (`NeTsH`) or deletes done inside a script (`python -c "shutil.rmtree…"`) can slip past the rules: the
    Windows walls still hold, and UNDO puts the files back. Auto steps carry a small **AUTO** tag; every Auto action goes
    to `<data>\logs\workspace-auto-YYYY-MM-DD.log`.
  - **Read-only:** edits are refused, and the shell only runs commands that look (`dir`, `Get-Content`, `Select-String`,
    `git status/log/diff`…; no `>` redirection); every other ask is refused without a card.
  - Picking Auto the first time shows a one-line explanation (OK/Cancel).
- **↶ UNDO LAST TURN** (FILES panel): before every Workspace answer Tired's AI Monitor copies the chat's project (not build output:
  bin, obj, node_modules, .venv, __pycache__…; links never followed; files over 100 MB or past 600 MB left out and said so)
  to `<data>\workspace-undo\<chat>\<time>` (unchanged files hard-linked to the previous copy). A copy is kept only if the answer
  changed something; the last 10 per chat. Undo stops the chat's leftover programs, then the *account* mirrors the copy over
  the project (`robocopy /MIR /XJ`, build output left alone), so Tired's AI Monitor still never writes into the workspace itself;
  pressing it again goes one more answer back. The AI is told on its next answer.
- **■ STOP** in the answer itself, in front of the live line, while the AI works (and the usual STOP by SEND): ends the
  running command and the rest of the answer at once.
- **Web in Workspace answers** (when 🌐 WEB is on) is Tired's AI Monitor's own `web_search` and `read_page` (SearXNG, the
  home-network block, "only links from results"), offered to opencode as a tiny MCP server on 127.0.0.1 with a new random
  port and path per answer. It answers only that answer's `opencode.exe` (it looks up which process owns each connection),
  so programs the AI runs can't use it even if they find the address. opencode's own `webfetch`/`websearch` are denied.
- **Each chat gets its own folder** (`<workspace>\chat-projects\<chat-name>-<id>`, made by the account on the first
  answer), or CHANGE… points it at an existing project inside the workspace. The FILES panel lists what's there (● = made
  or changed in the last answer; click to view, read-only), OPEN FOLDER opens it, COPY TO… copies the project (no
  build output) to a folder you pick outside the workspace. Every read checks the real path Windows opened, so a link the AI
  made can't make Tired's AI Monitor read one of your own files.
- **Live:** "Running dotnet build…", then each step with its output folded under it (open when it failed).
- **Stops with the chat:** every program the AI starts is in a Windows job; opening another chat, a new chat, deleting it or
  closing Tired's AI Monitor ends them all (Stop ends the current answer's programs).
- **Looks at what it built:** after a build of a WPF/WinForms app Tired's AI Monitor opens it (as the account), takes a screenshot of
  its window and closes it; an ASP.NET app is run on one 127.0.0.1 port and a static page is served from the folder, both
  screenshotted by the same locked-down headless browser as web reading (public internet plus that one port only). The
  screenshot is shown in the chat and the model looks at it (vision): if it found a problem, the AI gets one round to fix it.
  The account draws WPF in software (`HKCU\Software\Microsoft\Avalon.Graphics\DisableHWAcceleration=1` in *its* registry,
  set 14 Dec 2026): a WPF window it runs drawn by the graphics card came out white whenever the display was asleep.
- **Honesty:** every chat turn's system note lists only the tools that are on right now (by name) and says they are the
  only ones, and the latest message carries a one-line reminder of the same (sent, never saved), because older answers in
  the chat may have claimed tools the model never had. With Workspace off, an answer (any round, also one that searched the
  web) that claims or offers a file, folder or run tool ("my file-writing tool…", "let me try writing to…", "give me the
  path and I'll write…") is corrected once; with it on, an answer that claims files or a build but used no tool is sent
  back once; if it still happens, the answer says so.
- **Made-up links:** read_page refuses links that weren't in search results, pages read or your messages. The first time
  it tells the model so (and lists links on that site it may open); the second time read_page is taken away for the rest
  of that answer, so it can't spend its whole tool limit on blocked links.

Test aid: `--webtest=DIR --webtest-only=ws-build,ws-walls,ws-lan,ws-off,ws-wpf,ws-web` (test profile only; never part of
"all") runs the workspace proofs and logs who owns every file the AI made. Auto mode: `ws-policy` (57 decisions, no AI),
`ws-auto-build`, `ws-auto-walls`, `ws-auto-delete`, `ws-undo`, `ws-stop`, `ws-ask-mode`, `ws-readonly`, `ws-labels` (each logs a
`RESULT [...] PASS/FAIL` line).

## Adult content (pictures)
Settings › **Allow adult content (18+)** is off by default; turning it on asks once to confirm you're 18 or older.
**This app allows adult content for fictional adults when you turn it on. It always blocks any nudity involving anyone under
18 or anyone who looks underage, and any nude image made from a real person's photo. These two blocks can't be turned off.**

- Off: nude and sexual pictures aren't made (the request is refused in one line, naming the setting), and the image model is
  steered away from nudity it might add by itself.
- On: nudity and adult content of fictional adults is allowed, with no other filters or warnings.
- Always, on or off: a request with age words or a childlike description together with anything nude, sexual or suggestive
  is refused; so is a nude or sexual edit of an uploaded photo (or of a picture made from one). With adult content on, a
  finished picture is also shown to the chat model (when it can read pictures) and deleted unless it clearly sees no one who
  looks underage. When in doubt, it's refused.
- How safe the pictures are also depends on the image model you install.

## Confidence meter (where the AI was unsure)
Off by default (Settings > Confidence meter). While a model writes, the engine knows how sure it was of each word; AI
Monitor asks for that (`logprobs` with the 3 runner-up words) and shows it. It shows uncertainty only: it doesn't know what's
true, and in our test it misses most wrong answers (see `data/confidence/RESULTS-20261210.md`).
- **Underlines:** numbers, prices, dates, names, file paths and settings under the sensitivity's threshold get an amber
  dashed underline, very unsure ones red; ordinary words only when very unsure ("strict" marks every word under its
  threshold). Hover shows how sure it was and the 3 words it almost wrote. **UNSURE WORDS ON/OFF** (by THINKING) hides them.
- **DOUBLE-CHECK** under the answer: the unsure numbers, prices, dates, names, paths and settings, each clickable (jumps to it
  and flashes it); "Nothing flagged." when there are none.
- **Confidence line** next to the speed: e.g. "Confidence 72% · 8 unsure spots" (the geometric mean of the word probabilities).
- **Live:** a green dashed "sure %" trace on the side panel's and the dashboard's graph while it writes.
- **Sensitivity:** relaxed 15% / 5%, normal 30% / 10% (set from our test), strict 50% / 20%.
- **Engines:** Strata: yes (measured; costs about a quarter of writing speed, 187 → 139 tok/s, drafting stays on).
  llama.cpp server, Ollama (`logprobs`/`top_logprobs`, 0-20), vLLM, SGLang and other OpenAI-compatible servers: their documented
  `logprobs`; not tested here. If an engine answers without probabilities, Tired's AI Monitor says so and turns the meter off for it
  (nothing is estimated).
- Benchmark receipts say the benchmark never asks for probabilities (`confidence_meter` section). The share image has no
  confidence figure: the test didn't show it means enough.
- Developer check: `--confidence-eval=DIR --profile=TEST` (+ `AIMONITOR_CONF_EXTRA=data\confidence\extra-v1.json`) runs the
  quality tasks and our extra set with probabilities on; `tools\confidence_analyze.py` does the right-vs-wrong analysis.

## Benchmark
RUN BENCHMARK in the dashboard view (or `--benchmark` to start it at once).
- Fixed prompts shipped in `assets\prompts\` (from `data\prompts\`): excerpts of Pride and Prejudice (Jane Austen, public
  domain), 495 / 19,844 / 49,958 / 99,626 tokens (Qwen tokenizer). Never regenerate them, or old results stop being
  comparable.
- **Sizes adapt to the model's context**: a size is run only if prompt × 1.25 + 512 tokens fits; skipped sizes are listed
  in the receipt and the RUN INFO tab with the reason.
- Full: 3 cold + 3 warm runs per size. Quick (wizard): 500 and 20K, 1 cold + 1 warm.
- 256-token answers, temperature 0.7, thinking off where the engine allows.
- **Receipt** for every run: engine + version + address, model + quant + file hash or digest, launch settings (Strata),
  card + driver + how it was read, CPU, RAM, Windows, card readings during the run, method, and for every number whether
  it is engine-reported or measured by the app. Saved in the history database and as `receipts\bench-NNNN-*.json`.
- RUN BENCHMARK asks what to measure: **SPEED ONLY**, **QUALITY ONLY** or **BOTH** (speed first, then quality).

## Quality check (how smart the model is, on your PC)
- **Task set v1**: 57 original tasks written for Tired's AI Monitor (none copied from a public benchmark), shipped in
  `assets\quality\tasks-v1.json` (from `data\quality\`). Coding 10, reasoning & math 10, following instructions 10,
  reading long input 9, doesn't make things up 10, tool-call format 8. No refusal or "uncensored" tests.
- **Graded by code only**, no person and no second AI: JavaScript answers run against hidden tests in **Jint**, a JavaScript
  engine inside the app, with no .NET, file or network access, 2 s, 64 MB and 5 million statements per call (dates in
  UTC so every PC gets the same answer). Model-written code never runs any other way. Reasoning answers end with an
  `ANSWER:` line; format rules, JSON keys and tool calls are parsed; long-input facts must appear in the answer; made-up
  questions pass only if the model says it doesn't know (and gives no invented specifics), with controls it must answer.
- **Long input**: three made-up sentences hidden at 12%, 50% and 88% of a Pride and Prejudice excerpt at 8K, 20K and 50K
  tokens. Sizes beyond the model's context are skipped (listed in the receipt).
- **Fixed settings**: temperature 0, seed 42, thinking off where the engine allows, the same system prompt for every
  model; every task runs **2 times**, and a task whose two runs disagree is marked **inconsistent**.
- **Scores**: a task = share of its runs that passed; a category = average of its tasks (0–100); overall = average of the
  categories. Scores compare only within the same task set version.
- **Views**: QUALITY (score dial, one dial per category, every task with ✓/✗; click a task to see what it was asked and
  what the model answered), **SPEED × SMARTS** (both dials plus every saved run as a dot: speed across, quality up), and
  **COMPARE RUNS** (pick 2–4 saved runs, side by side, best in each row highlighted).
- The receipt adds a `quality` section: task set, settings, scores, and each task's pass/fail, reason and answers.
- Developer check: `--quality-verify=DIR --quality-selfcheck=data\quality\dev\selfcheck-v1.json` grades known-good and
  known-bad answers for every task (including sandbox escape attempts) and fails if any grader is wrong.

## 🏁 Shootout (find my fastest setup)
One button runs every model × engine × context size back to back and builds a table, a bar chart and three picks.
Open it with 🏁 SHOOTOUT on the dashboard (or 🏁 in the chat side panel, or `--shootout`).

- **Setup:** tick models (every GGUF, `.basalt` pack, Strata preset and Ollama model found on disk, with size, quant
  and format), engines (llama.cpp, Strata, Basalt, Ollama, with versions), context sizes (Short 4K, 32K, 128K, Max) and
  tests (writing speed, reading speed, quality Quick 15 / Full 57 tasks). Before starting it shows the combo count, the
  skipped combos with the reason, and a rough time.
- **How a combo runs:** one at a time: start the engine with the model (detached, on its own port), warm up, 3 speed
  runs at the chosen depth (the conversation filled with the same test document; the middle run counts), quality once
  per model and engine at its largest context (temperature 0, seed 42), stop the engine. A combo that clearly won't fit
  in VRAM + RAM is marked "Didn't fit (RAM)" without trying; a load failure, crash, timeout or running out of RAM gets
  a plain label and the run goes on. Free RAM under 0.7 GB stops the engine at once. Results are saved after every
  combo; Cancel or a crash keeps them and the run can be resumed. Engines the Shootout started are recorded with their
  start time; any left over are ended when Tired's AI Monitor starts.
- **Results:** sortable table (failed rows in amber), bar chart (writing / reading / quality), picks (Fastest; Best
  quality; Best balance = fastest within 2 points of the top quality), "Use this setup" (confirm card shows old → new;
  old settings saved as `settings.before-shootout.json`), share image (hardware, table, chart, picks: no folders, user
  or persona names), history with compare (± % per row against an earlier Shootout).
- **Downloads (optional):** only from `data/shootout/shootout-catalog.json`: engines from each engine's own GitHub
  releases, models from known publishers on Hugging Face, each pinned to a revision with its size, SHA-256 and licence
  in plain words. Any other address, even pasted, is refused. A confirm card shows every file and source, the total,
  free disk before and after, and a data-cap note; nothing starts if the drive would drop below 10% free. Files go to
  one cache (`<drive with most free space>\AI\shootout-cache`, setting `ShootoutCacheFolder`), are listed in its
  `downloaded.json`, resume when broken, and download the next combo while the current one is tested (paused during
  speed runs). After the run they're deleted unless "Keep this" is ticked (kept models move to the models folder).
  Only files in that list are ever deleted. An updated list can come from the maintainer's GitHub
  (`ShootoutCatalogUrl`, raw.githubusercontent.com or github.com only): it replaces the built-in list only if every
  entry passes the same rules.
- **Files:** `data\shootout\runs\<id>\shootout.json` (+ engine logs), `data\shootout\live-engines.json`.

## Share image
- **SHARE IMAGE** on the results: a preview, then **SAVE & COPY** saves a PNG to the exports folder and copies it (PNG and
  bitmap), ready to paste into a Facebook post or comment with Ctrl+V.
- Sizes: **square 1080×1080** (feeds), **wide 1200×630**, or the **detailed card** (2400×1350 with the speed charts and the
  fine print on how it was measured).
- On it: writing tok/s (big), reading tok/s, first-word time, quality score with a mini dial per category (if run),
  model, quant, engine, graphics card, date, a "3 runs · measured on my PC" badge and the Tired's AI Monitor mark.
- Privacy: never a user name, folder, file path or chat text. Toggles hide the model's own name (shows the model family
  instead) and the PC details.

## 🔬 Under the hood
Dashboard > **🔬 HOOD**: what the engine itself reports about the last real reply (tests and benchmarks don't count),
in Tired's AI Monitor's own layout. Dials: **expert hit %** (how often the part of the model it needs is already on the
graphics card), **MTP accept** (accepted of drafted, and %), **KV hit %**. Then **where the model lives** (RAM →
graphics card → engine, with sizes, and experts on the card vs only in RAM), the **last real reply** (cold or warm
prefill, decode, token counts and times), the **recent decode band** (slowest to fastest of the last 10 real
replies), **VRAM headroom** (amber under 0.5 GB: Windows may swap graphics memory; also a LOW VRAM pill on the
dashboard), and **engine & build** (version, CUDA, preset, context, KV type, MTP settings).
A dial the engine doesn't report is hidden, never shown as 0 or estimated. Which stat comes from where, per engine:
`docs/engine-stats.md`. If an engine update renames or drops a stat, its dial is hidden with a short note
(`<data>\engine-stats-format.json` remembers what each version reported). The Shootout records expert hit, MTP
accept and the lowest VRAM free per combo, in its table and share image.
Test aid: `--hood-test=DIR` with `--profile=DIR` (sends 3 chat asks, checks the dials against Strata's `/metrics` and
engine log, forces a low-VRAM value, writes `hood-test.txt` and screenshots).

## Antivirus and signing
Tired's AI Monitor is built as a plain folder of files: no single-file bundle, no compression, no packer, no obfuscation;
manifest `asInvoker`. Every Tired's AI Monitor .exe/.dll carries product, company, description, version and copyright
(`src\Directory.Build.props`). Starting programs is all in `TiredsAIMonitor.Commands.dll` (plain command lines, no
PowerShell, no hidden windows, every command in `commands.log`); downloading is all in `TiredsAIMonitor.Downloads.dll`
(approved list, SHA-256 checked, into Tired's AI Monitor's own folders). Build and test in your own working folder,
never in Temp. A false-positive report to send (Malwarebytes, plus a Defender template): `docs/false-positive-report.md`;
file hashes: `docs/release-hashes.md` (`tools\release-hashes.py`); signing options: `docs/code-signing-options.md`.

## Starting and stopping the AI
Settings > **When I close Tired's AI Monitor**: *leave the AI running* / *stop it if Tired's AI Monitor started it* (default) / *always
stop it*. Before stopping, Tired's AI Monitor reads the engine's queue: if another app still has a request running or waiting
(or the engine can't show other apps' work), it asks **STILL WORKING: STOP ANYWAY / LEAVE RUNNING / CANCEL**. Its own
chat or benchmark doesn't count (closing cancels those). Windows shutting down never triggers a question.
- **Start command** (optional): run when Tired's AI Monitor opens and the engine isn't answering; that engine then counts as
  "started by Tired's AI Monitor".
- **Loading screen** while it starts: Starting engine → Loading model (size, for Strata) → Warming up → Ready, then chat.
  The bar is the engine's own load fraction if it reports one; otherwise an estimate from the last start (labelled
  "estimate"); on a first start only the elapsed counter. Strata shows its current load step from its engine log. A
  failure shows the reason with OPEN LOG (the engine's log), START OUTPUT (what the start command printed, in
  `<data>\start-ai.log`), TRY AGAIN and CLOSE. Ready = the engine says it's loaded, or (if it can't say) it answers a
  one-token request.
- `StartOnOpen` (settings.json, default true): run the start command whenever Tired's AI Monitor opens. With it off, only
  `--start-ai` starts the engine (also in an already-open window: a second start with `--start-ai` starts it there).
  Commands run in their own console window, minimized to the taskbar (never hidden), with `AI_NOPAUSE=1` and
  `AI_MONITOR=0`. Every command Tired's AI Monitor runs is listed in `<data>\commands.log`.
- **Stop command** (optional): how to stop the engine. Without one, Tired's AI Monitor ends only the process tree it started.
  "Always stop it" needs a stop command. Commands run through `cmd /s /c` in a minimized window, with `AI_NOPAUSE=1` set.
- Test aid: `AIMONITOR_TEST_ASK=stop|leave|cancel` answers the question after 2 s without taking focus.

## Strata updates: speed check and one-click rollback
Strata updates its own engine (auto-update stays on). Tired's AI Monitor watches the engine version Strata reports:
- **After a change**, at the next start, once the AI has been up 2 minutes and is idle (not while you chat or
  benchmark; a fresh start runs slower for a minute), it runs the quick benchmark's sizes (500 and 20K tokens, cold and
  warm) 3 times each (about half a minute), saved like any other run. It compares
  the average writing speed with the newest benchmark of the previous version on the same model (quick or full: the same
  four numbers). More than **5% slower**: it measures once more (one run can be a few percent off) and keeps the better
  run; still slower = a red card in the side panel: **GO BACK TO x.y.z** / **KEEP x.y.z**. Otherwise a card with the
  numbers and OK. No earlier numbers = that run becomes the baseline for the next update. The very first time, the last
  benchmark's engine version counts as "the version before".
- **Keeping the previous engine:** Strata's updater keeps only one older engine and removes old ones, so on a change
  Tired's AI Monitor copies the previous engine's folder to `<data>\strata-engines\` (one version, about 1.2 GB; older copies
  are deleted).
- **Rollback** is Strata's own switch: stop the AI (stop command), `strata components use <previous folder> --family
  <family>` (Tired's AI Monitor's copy is put back first if Strata removed it), start the AI (start command). Strata keeps
  downloading updates but keeps using the pinned engine until **USE NEWEST** (`strata components use newest`).
- Settings (settings.json): `StrataSpeedCheck` (default true), `StrataCli` (default: `strata.cmd`
  or `strata.exe` found on PATH), `StrataDataDir` (default: the `STRATA_DATA_DIR` environment variable, else Strata's own). State:
  `<data>\strata-versions.json`. Test runs leave it alone unless `--strata-watch` is given.

## Profile and files
- Settings: `%LOCALAPPDATA%\TiredsAIMonitor\settings.json` (an install from before the rename keeps `%APPDATA%\AIMonitor`), or `--profile=DIR` for a separate one; each profile is its own window).
  A broken settings file is never overwritten: it's kept as `settings.json.broken-<time>` and you're told.
- Data (chats, history, receipts, `error.log`): `<profile>\data` unless Settings say otherwise. Exports: `<data>\exports`.
- Optional exact token counting for engines that can't count: `TokenizerExe` (a llama.cpp `llama-tokenize.exe`) and
  `TokenizerModel` (a GGUF) in settings.json.

## Build and test aids
- Build: `dotnet build src\AIMonitor -c Release` (the normal program). Test builds: `-c Debug`, or `-c Release -p:DevTools=true`.
- The switches below are **test and developer switches**: they're only in Debug and DevTools builds. A normal Release build has
  none of them, and none of the test code (`SelfTest.cs`, `WebTest.cs`, `HoodTest.cs`, `ShootoutTest.cs`, the quality,
  confidence and Shootout command-line checks).
- In every build: `--dashboard`, `--benchmark`, `--shootout`, `--start-ai`, `--profile=DIR`, `--install-web-browser`.
- Test builds only: `--screens=DIR` (results views to PNG), `--selftest=DIR` (the app chats with itself and
  deletes its test chats), `--tour=DIR` with `--profile=DIR` (wizard, persona editor and settings screenshots; options
  `--tour-engine=Kind`, `--tour-model=id`, `--tour-persona=name`, `--tour-chat`, `--tour-bench[=speed|quality|both]`,
  `--tour-results`, `--tour-compare=ID,ID`, `--tour-clipboard`). Test modes refuse to run on the real chat history: they
  need `--profile=DIR` with its own data folder. An already-set-up profile
  skips the wizard and never writes into its persona folder. `tools\measure-cost.ps1` measures the app's own CPU / GPU /
  memory; `tools\capture-window.ps1` screenshots a window without clicking it.

## Libraries and licences
| Component | Licence | GPLv3-compatible |
|---|---|---|
| .NET 10 runtime + WPF (Microsoft, not shipped: uses the copy on the PC) | MIT | yes |
| Markdig 1.6.0 (Markdown) | BSD-2-Clause | yes (keep the notice) |
| Jint 4.18.2 (JavaScript sandbox for the quality check) | BSD-2-Clause | yes (keep the notice) |
| Acornima 1.9.1 (JavaScript parser, used by Jint) | BSD-3-Clause | yes (keep the notice) |
| Quality task set v1 | written for Tired's AI Monitor | yes (GPLv3, own work) |
| Microsoft.Data.Sqlite.Core 10.0.0 | MIT | yes |
| SQLitePCLRaw 2.1.11 (bundle_winsqlite3, core, provider) | Apache-2.0 | yes (keep the notice) |
| SQLite (Windows' own `winsqlite3.dll`, not shipped) | public domain | n/a |
| System.Security.Cryptography.ProtectedData 10.0.0 | MIT | yes |
| Microsoft.Bcl.AsyncInterfaces 6.0.0 (pulled in by other packages) | MIT | yes |
| Microsoft.Playwright 1.65.2 (.NET, headless browser control) | MIT | yes |
| Playwright driver 1.65.2 (bundled in `.playwright\package`, 67 MB with Node.js) | Apache-2.0 (+ its ThirdPartyNotices) | yes (keep the notices) |
| Node.js runtime (bundled by Playwright in `.playwright\node`) | MIT (+ bundled notices in its LICENSE) | yes (keep the notice) |
| Chromium headless shell (Playwright build) | not shipped: downloaded by `--install-web-browser`; BSD-3-Clause and others | n/a |
| SmartReader 0.11.1 (main text of a page) | Apache-2.0 | yes (keep the notice) |
| AngleSharp 1.5.2 (HTML parser, used by SmartReader) | MIT | yes |
| NVIDIA CUDA runtime (`cudart-llama-bin-win-cuda-*.zip`, fetched with the CUDA build of llama.cpp in the Shootout) | not shipped: proprietary, under NVIDIA's licence; downloaded only when the user asks | no (fine because it is never bundled) |
| SearXNG (web search on this PC) | not shipped: a separate program the user installs; AGPL-3.0, run unmodified | n/a |
| SwarmUI / ComfyUI / Automatic1111 (image engines) | not shipped: separate programs, used through their local API | n/a |
| NVIDIA NVML | not shipped: `nvml.dll` comes with the user's NVIDIA driver and is loaded at run time | n/a |
| Fonts: Bahnschrift, Segoe UI, Consolas | not shipped: Windows' own fonts, used by name | n/a |
| Benchmark text: Pride and Prejudice | public domain | yes |

Note: nothing shipped names Project Gutenberg (their trademark terms ask commercial copies to drop it). The prompts never
had their header, and since 9 Dec `manifest.json` says "Pride and Prejudice by Jane Austen (1813, public domain)". The
full source file in `data\source\` (with Gutenberg's header) stays in the repo only and is not copied into the build.
