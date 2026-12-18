# Tired's AI Monitor

**A free, open-source Windows app to run, watch, test and chat with your own local AI.**

## What it is

Point it at an AI engine
on your PC (Ollama, llama.cpp, Strata, Basalt and others) and you get live speed dials, a look under the hood, a
benchmark and quality check, a head-to-head "Shootout" to find your fastest setup, and a chat window with personas.
Everything runs on your PC: no accounts, no cloud, no telemetry.

> **Beta.** Version 1.5.0 Beta is the first public release. It works well on the setups it was tested on, but expect
> rough edges. See [Known issues](#known-issues), and please [report what goes wrong](CONTRIBUTING.md).

---

## Screenshots

| Dashboard | Under the hood (HOOD) |
|---|---|
| ![Dashboard: live tokens per second, graphics card dials and today's totals](docs/images/dashboard.png) | ![HOOD view: what the engine reports about itself](docs/images/hood.png) |
| **Shootout results** | **Chat** |
| ![Shootout results: every model, engine and context size side by side](docs/images/shootout-results.png) | ![Chat with a persona](docs/images/chat.png) |

<sub>Shown with Qwen3-4B on llama.cpp. llama.cpp reports how many prompt tokens came from its cache, but not the
expert hit rate, MTP draft acceptance, KV-cache hit rate or where the model sits, so HOOD hides those dials here;
Strata and Basalt fill them in.</sub>

---

## Features

- **Live dials.** Tokens per second while the AI writes, first-word time, prompt progress, queue, and your graphics
  card's temperature, load, power and memory. Every number says whether the engine reported it or the app measured it.
- **HOOD (under the hood).** What the engine reports about itself: expert hit rate, MTP draft acceptance, KV-cache hits,
  where the model lives (graphics card or RAM), the last reply in detail, and how much graphics memory is left.
- **Benchmark and quality check.** Fixed test prompts (500 to 100K tokens) for reading and writing speed, plus 57
  original quality tasks graded by code, not by another AI. Every run gets a receipt of exactly what was measured.
- **Shootout with quality checks.** Tick models, engines and context sizes; it runs every combination back to back
  and shows a table, a chart and three picks: fastest, best quality, best balance.
- **Chat with personas.** Starter personas (Assistant, Coder, Writer, Researcher) or your own; your chats stay in a
  local database.
- **Workspace (experimental).** The AI can make files and run builds in its own folder, with three modes: **Ask**
  (a card for anything risky), **Auto** (works inside its walls, asks before big deletes or admin) and **Read-only**.
  Set it up with one button (Settings › Workspace › SET UP SAFE WORKSPACE): it makes the AI its own limited Windows
  account, locked into one work folder, closes your private folders and home network to it, and checks the walls.
  Windows asks for admin permission once. REMOVE WORKSPACE undoes it.
- **Web lookups.** With 🌐 WEB on, the AI can search and read public web pages, with numbered sources. Pages are
  read in a locked-down browser that can't reach your home network. Needs SearXNG or a Brave Search API key.
- **Image generation**, if you have SwarmUI, ComfyUI or Automatic1111/Forge on your PC: the AI can make and edit
  pictures in the chat, and add text with a real font.
- **Engine update watchdog.** When Strata updates itself, a quick speed check compares the new version with the old
  one and offers a one-click rollback if it got slower. For every engine, a stat that an update renamed or dropped is
  hidden with a short note instead of showing a wrong number.
- **Share images** of your results, without user names or folders on them.

---

## Requirements

| What | Needed |
|---|---|
| **Windows** | Windows 10 or 11, 64-bit |
| **Graphics card** | An NVIDIA card is recommended: full dials (temperature, clocks, power, fan). AMD and Intel cards get load and memory only, and haven't been tested yet. |
| **Graphics memory (VRAM)** | Depends on the model you run: about 6–8 GB for small models (3–8B), 16 GB or more for 20–35B models. |
| **RAM** | 16 GB minimum, 32 GB or more suggested. The app itself uses about 200 MB. |
| **.NET** | Nothing to install: the .NET runtime is included in the download. (To build from source you need the .NET 10 SDK.) |
| **An AI engine** | Not included. See below. |

Tested on an NVIDIA RTX 5070 Ti (16 GB) with 64 GB RAM.

---

## Supported engines

The app doesn't include any engine or model: you install an engine yourself, or let the Shootout download one from
its approved list (you confirm every download). It only shows what an engine reports, so the stats differ:

| Engine | What it can load | Stats you'll see | Official page |
|---|---|---|---|
| **Strata** | GGUF models set up through Strata (its own presets) | The most: live state, prompt progress, queue, every app's requests, speeds and token counts; in HOOD: expert hit %, MTP accept, KV hit %, where the model lives, engine build. Speed check after its updates. | [github.com/Niko1221/Strata](https://github.com/Niko1221/Strata) |
| **llama.cpp** (`llama-server`) | GGUF files (any quant, split files) | Live state and queue (start it with `--slots --metrics`), speeds and token counts per answer, MTP accept when speculative decoding is on, version and context. | [github.com/ggml-org/llama.cpp](https://github.com/ggml-org/llama.cpp) |
| **Ollama** | Models from its own library (and imported GGUF files) | Loaded or asleep, speeds and token counts per answer (live activity is measured by the app), how much of the model is on the graphics card. | [ollama.com](https://ollama.com) |
| **Basalt** | Its own `.basalt` model packs (NVFP4); not GGUF. NVIDIA RTX 50-series only. | Live state, queue, every app's requests, speeds, expert hit %, MTP accept, experts on the card, PCIe reads. | [github.com/jesdga95/basalt](https://github.com/jesdga95/basalt) |

LM Studio, KoboldCpp, vLLM, SGLang and any OpenAI-compatible server also work for chat and benchmarks, with basic
stats. They were built from each engine's documentation and haven't been tested on a real install yet. A dial an
engine can't fill is hidden, never shown as zero.

---

## Install

Download from the [Releases page](https://github.com/tiredsapps/tireds-ai-monitor/releases). Two choices:

### Installer (recommended): `TiredsAIMonitor-1.5.0-Setup.exe`

1. Run the file.
2. If Windows shows **"Windows protected your PC"**, click **More info**, then **Run anyway** (see below for why).
3. Choose **Install for me only** (no admin rights needed; goes to your user's Programs folder) or **Install for all
   users** (asks for admin; goes to `C:\Program Files\Tired's AI Monitor`). You can change the folder.
4. Tick **Create a desktop shortcut** if you want one. A Start-menu shortcut is always added.
5. Finish, and the app opens.

To uninstall: Windows **Settings › Apps › Installed apps › Tired's AI Monitor › Uninstall**. It asks whether to also
delete your chats and settings; the answer **No** (keep them) is the default.

### Zip (no install): `TiredsAIMonitor-1.5.0-win-x64.zip`

1. Optional but recommended: right-click the zip › **Properties** › tick **Unblock** › OK. This stops Windows warning
   about every file inside.
2. Unzip it anywhere, for example in your Documents folder.
3. Open the `TiredsAIMonitor-1.5.0` folder and run **TiredsAIMonitor.exe**.

To remove it, delete the folder. Your settings and chats are kept separately (see [Privacy](#privacy)).

### "Unknown publisher" and antivirus warnings

The app is new and **not code-signed yet**. Signing costs money and takes time to set up, and Windows and antivirus
programs are wary of any new, unsigned program, especially one that starts other programs (your AI engine) and
downloads files (the Shootout's approved list). So you may see:

- **SmartScreen:** "Windows protected your PC" / "Unknown publisher". Click **More info › Run anyway**.
- **Antivirus:** some programs (Malwarebytes in our tests) flag it with a machine-learning guess like
  `MachineLearning/Anomalous`. That's a guess based on how the file looks, not a match with known malware. Microsoft
  Defender didn't flag it.

To be sure your copy is the real one, compare its hash with `SHA256SUMS.txt` from the same release. In PowerShell:

```powershell
Get-FileHash .\TiredsAIMonitor-1.5.0-Setup.exe -Algorithm SHA256
```

If they match, you can restore the file in your antivirus and allow the app's folder. You can also build it yourself
from this source code. These warnings should mostly go away once releases are signed.

---

## First run

A short setup wizard opens (you can run it again any time from **Settings › Run setup again**):

1. **Find your AI engine.** It looks for engines running on this PC (127.0.0.1 only) on the usual ports, or you type
   an address (and an API key, if your server needs one; it's stored encrypted for your Windows account). If nothing
   is running, it shows what to install, with links to each engine's official site, and a **Scan again** button.
2. **Pick a model** from the ones your engine has.
3. **Your graphics card:** what it found and which dials it can show. No drivers are installed.
4. **Quick benchmark** (optional, about a minute).
5. **All set:** start chatting.

---

## Privacy

- **Everything runs locally.** Your chats, benchmark results and settings stay on your PC, in
  `%LOCALAPPDATA%\TiredsAIMonitor`. No accounts, no telemetry, no analytics.
- The app talks to the AI engine address you set. It goes online **only** for:
  - **web lookups**, when you turn 🌐 WEB on (only the search words and the pages the AI reads; they're shown in the chat),
  - **Shootout downloads** you confirm, from its approved list only,
  - the **update check** (see below).
- **Update check:** once a day it asks GitHub whether a newer version is out, and shows a small card with a link if
  there is. It **never downloads or installs anything by itself**, and it sends nothing about you or your PC (no ID,
  no stats). It's **on by default**; turn it off in **Settings › Updates**.

---

## Image rules

Settings › **Allow adult content (18+)** is off by default; turning it on asks once to confirm you're 18 or older.

> This app allows adult content for fictional adults when you turn it on. It always blocks any nudity involving
> anyone under 18 or anyone who looks underage, and any nude image made from a real person's photo. These two blocks
> can't be turned off.

How safe the pictures are also depends on the image model you install.

---

## Known issues

The short list (details and workarounds in [docs/KNOWN-ISSUES.md](docs/KNOWN-ISSUES.md)):

- Antivirus and SmartScreen warnings until the app is code-signed.
- Stats differ from engine to engine; LM Studio, KoboldCpp, vLLM and SGLang haven't been tested on a real install.
- Tested on NVIDIA cards only; with several cards, only the first is shown.
- Reading whole web pages needs a one-time 110 MB browser download (one button in Settings › Web or in the setup wizard).
- Web search needs SearXNG or your own Brave Search API key.
- Workspace is experimental; its one-click setup needs admin permission once.
- Speed with several chats at once isn't measured.
- Windows only.

---

## License

Tired's AI Monitor is free software under the **GNU General Public License v3**: you can use, study, share and change
it, and if you share a changed version, you must share its source under the same license. It comes with no warranty.
See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

---

## Contributing

Issues and pull requests are welcome. Found a bug, a dial that shows the wrong thing, or an engine that doesn't work?
[Open an issue](https://github.com/tiredsapps/tireds-ai-monitor/issues) with your engine name and version. How to
report, build and test: [CONTRIBUTING.md](CONTRIBUTING.md). Every contributor is credited in the release notes.

---

## Credits

**Tired's AI Monitor by Tired's.**

It builds on many open-source projects: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for each one, with its
authors and license.
