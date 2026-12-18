# Tired's AI Monitor 1.5.0 Beta

The first public release of **Tired's AI Monitor**: a free, open-source Windows app to run, watch, test and chat with
the AI you run on your own PC. **Beta** means it works well on the setups it was tested on, but expect rough edges.
Please [report what goes wrong](https://github.com/tiredsapps/tireds-ai-monitor/issues).

## Downloads

- `TiredsAIMonitor-1.5.0-Setup.exe`: the installer (for you only without admin rights, or for all users).
- `TiredsAIMonitor-1.5.0-win-x64.zip`: no install; unzip and run `TiredsAIMonitor.exe`.
- `SHA256SUMS.txt`: hashes to check your download.

Windows 10 or 11, 64-bit. The .NET runtime is included. No AI engine or model is included: install one (Ollama is the
easiest start), or let the Shootout download one from its approved list (you confirm every download).

## What it is

Point it at an AI engine on your PC (Strata, llama.cpp, Ollama, Basalt, LM Studio and others) and you get:

- **The Shootout:** find which engine and model is actually fastest *and* smartest on your PC. It starts each engine
  with each model, measures writing and reading speed at the context sizes you pick, runs a quick quality check, and
  gives you a winner for speed, quality and balance, plus a share image.
- **Live dials:** writing speed, first word, reading speed, graphics card temperature, load, power and VRAM. Every
  number is labelled "engine-reported" or "measured by app". A number an engine can't give is hidden, never guessed.
- **Under the hood:** what the engine itself reports, such as expert hits, MTP drafts, KV cache hits and where the
  model sits (RAM or card).
- **Chat** with personas, attachments, pictures in (for models that can see), web lookups, and picture making (with
  SwarmUI, ComfyUI or Automatic1111/Forge).
- **Workspace (experimental):** the AI writes files and runs builds in its own folder, as its own limited Windows
  account. One-click setup and removal. Ask mode asks before anything risky; Auto mode checks each step itself.
- **Benchmark and quality check**, with receipts you can export.
- Everything stays on your PC: no accounts, no telemetry. It goes online only for things you switch on.

## Tested for this release

- **Engines, on an RTX 5070 Ti 16 GB / 64 GB RAM PC:** Strata, llama.cpp, Ollama and Basalt were each started and
  stopped from the app, with chat, streaming, stop, a long reply, every dial (checked against the engine's own record),
  pictures in, web lookups, Workspace (Ask and Auto), the after-update stats check, and "closing the app stops the
  engine". Then a full Shootout across all four.
- **A clean Windows 11 PC** (a test machine with nothing installed and no graphics card): install, setup wizard, web
  reader download, Workspace setup with its self-check and removal (the account's walls checked by hand), every screen,
  uninstall and reinstall.

## New since the test builds

- **Today's request count** now includes your own quick replies on Strata and Basalt (they were sometimes missed).
- **Ollama:** "where the model lives" and the real context size now show when the model name has no tag (for example
  `qwen3` instead of `qwen3:latest`); Under the hood no longer calls a reply "cold" when Ollama doesn't say.
- **Workspace** checks the engine's context size first. With Ollama's default 4K it used to wait forever; now it says
  at once that it needs at least 16K and how to raise it.
- **Shootout:** models split into several files (`…-00001-of-00002.gguf`) now load in Ollama.
- If the AI engine fails to start, the message now shows what the engine said (for example a mistake in its config
  file), not just "see the log".
- Workspace messages name the Workspace's real account instead of a fixed name.
- The version shows as "1.5.0 Beta" in the app and the installer.
- Fixes from the clean-PC test: the web reader download works behind antivirus or company-proxy web scanning;
  uninstalling while the app is open asks you to close it first and leaves no empty folder; the Shootout says plainly
  when a model is too big for the PC; the mouse wheel no longer sticks over text boxes in Settings; no graphics-card
  lines or confusing text on a PC without a card.

## Known issues

The short list; details and workarounds are in [KNOWN-ISSUES](https://github.com/tiredsapps/tireds-ai-monitor/blob/main/docs/KNOWN-ISSUES.md):

- Not code-signed yet, so Windows and some antivirus programs warn about it (see below).
- Stats differ from engine to engine; LM Studio, KoboldCpp, vLLM and SGLang haven't been tested on a real install.
- Tested on NVIDIA cards only; with several cards, only the first is shown (per-card support is on the
  [roadmap](https://github.com/tiredsapps/tireds-ai-monitor/blob/main/docs/ROADMAP.md)).
- On a PC with 8 GB of RAM or less and no graphics card, the Shootout's suggested models don't fit.
- Speed with several chats at once isn't measured yet.
- This Beta is marked as a GitHub pre-release, and the app's update check only looks at full releases, so it says
  "No release found yet" until the first full release. Watch this repo's releases to hear about Beta updates.
- Windows only.

## "Unknown publisher" and antivirus warnings

The app isn't code-signed yet. Windows may show **"Windows protected your PC"**: click **More info › Run anyway**. The
installer's admin prompt says "Unknown publisher". Some antivirus programs may flag it with a machine-learning guess
(for example `MachineLearning/Anomalous`), because it's new, unsigned, starts other programs (your AI engine) and
can download files you confirm. Microsoft Defender found nothing in this release's files.

To be sure your copy is the real one, compare its SHA-256 with `SHA256SUMS.txt` from this release:

```powershell
Get-FileHash .\TiredsAIMonitor-1.5.0-Setup.exe -Algorithm SHA256
```

You can also build it yourself from the source code (see CONTRIBUTING.md).

Tired's AI Monitor by Tired's. Free software under the GNU General Public License v3, with no warranty.
