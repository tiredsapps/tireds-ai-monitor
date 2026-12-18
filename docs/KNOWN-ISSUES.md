# Known issues: Tired's AI Monitor

Things that don't work perfectly yet, who they affect, and what you can do about them.

## Antivirus may flag the app (until it is code-signed)

- **Problem:** Some antivirus programs flag `TiredsAIMonitor.dll` or the exe as suspicious. Malwarebytes has quarantined
  test builds with a machine-learning detection (`MachineLearning/Anomalous`), which is a guess based on how the file
  looks, not a match with known malware. We checked 40 test builds and found no single cause: the score comes from the
  overall profile of an unsigned app that starts programs, downloads files and reads web pages. Microsoft Defender has
  not flagged it.
- **Who:** Anyone running Malwarebytes or another antivirus with machine-learning detection.
- **Workaround:** Check the file hashes against `SHA256SUMS.txt` from the same release (you can also look them up on
  VirusTotal), then restore the file and add the app's folder to your antivirus exclusions. Or build the app yourself
  from source. We are working on code signing, which should stop most of these warnings.

## Windows says "unknown publisher" or SmartScreen blocks it

- **Problem:** Because the app isn't signed yet, Windows SmartScreen may show "Windows protected your PC", and the file
  properties show an unknown publisher.
- **Who:** Everyone, on first run of a downloaded copy.
- **Workaround:** Click **More info**, then **Run anyway**, if you trust the download (check the hash first). This goes
  away once releases are signed and have built up reputation.

## Building from source needs the .NET 10 SDK

- **Problem:** The downloads (installer and zip) include the .NET runtime, so they need nothing else. Building the app
  yourself needs the .NET 10 SDK.
- **Who:** Anyone building from source.
- **Workaround:** Install the .NET 10 SDK (x64) from Microsoft, then run `dotnet build src\AIMonitor -c Release`.

## Stats differ from engine to engine

- **Problem:** The app only shows what each engine reports about itself, and engines report different things. Dials
  an engine doesn't report are hidden, never guessed. Ollama shows the fewest stats: no expert-cache hit rate, no MTP
  (draft) acceptance and no KV-cache hit rate; its live activity is measured by the app, with exact timings only after
  each answer. llama.cpp server only reports some stats when started with `--slots` and `--metrics`. LM Studio,
  KoboldCpp, vLLM, SGLang and other OpenAI-compatible servers are supported from their documentation but haven't been
  tested on a real install yet.
- **Who:** Anyone not using an engine with rich stats.
- **Workaround:** None needed; it's expected. See `docs/engine-stats.md` for which stat comes from where.

## An engine update can hide dials until a fix ships

- **Problem:** Engines change their stats between versions. When a stat is renamed or dropped, the app hides that dial
  and shows a short note naming the stat and both versions. A bigger change can stop the app reading an engine's stats
  or starting it from the Shootout until the app is updated.
- **Who:** Anyone whose engine updates itself or who installs a newer engine.
- **Workaround:** Chat and benchmarks keep working through the standard OpenAI-style API. Keep the older engine version
  if you need the dials, and report the issue with the engine name and version.

## Tested on NVIDIA graphics cards only

- **Problem:** Full graphics-card dials (temperature, clocks, power, fan) come from NVIDIA's own library. AMD and Intel
  cards get only what Windows reports (load and memory), and that path hasn't been tested on real AMD or Intel cards
  yet. With more than one NVIDIA card, only the first card is shown.
- **Who:** AMD and Intel users; PCs with several graphics cards.
- **Workaround:** Settings > Graphics card lets you choose NVIDIA, Windows counters or none.

## The Shootout's suggested models need more memory than small PCs have

- **Problem:** Each suggested download is checked against this PC's graphics card and RAM, with room for a long
  conversation and for Windows itself. On a PC with 8 GB of RAM and no graphics card none of them fit, so they are
  greyed out (each says how much it needs and how much is free).
- **Who:** PCs with 8 GB of RAM or less and no graphics card.
- **Workaround:** Test models you already have (add your models folder in Settings), or use a PC with more memory.

## No AI engine is included

- **Problem:** The app doesn't run models by itself. On a fresh PC the setup scan finds nothing.
- **Who:** New users without a local AI app.
- **Workaround:** The setup wizard lists engines to install, with links to their official sites. Install and start
  one (for example Ollama, LM Studio or llama.cpp server), load a model, then press SCAN AGAIN (or Settings > RUN
  SETUP AGAIN later). The 🏁 Shootout can also download llama.cpp and a small model from its approved list.

## Reading web pages needs a one-time browser download

- **Problem:** The 🌐 WEB tool reads pages with a headless browser that isn't included in the download. Without it, pages
  are fetched as plain text, and pages built by JavaScript may come back empty.
- **Who:** Anyone using the web tool.
- **Workaround:** Press INSTALL WEB READER (ABOUT 110 MB) in Settings › Web or in the setup wizard's extras. It comes from
  Playwright's official browser download and goes to `%LOCALAPPDATA%\TiredsAIMonitor\browsers`. If it fails (no internet,
  a firewall), the card says so and offers RETRY; 🌐 WEB stays off until you turn it on again.
  Downloads behind antivirus web scanning or a company proxy work too: the download trusts the same certificates as
  Windows does.

## Web search needs SearXNG or a Brave Search API key

- **Problem:** Searching the web needs a search service. The app doesn't include one.
- **Who:** Anyone turning on 🌐 WEB.
- **Workaround:** Install SearXNG yourself and enter its address in Settings, or enter your own Brave Search API key.

## Making pictures depends on your image engine

- **Problem:** Picture making needs SwarmUI, ComfyUI or Automatic1111/Forge running on this PC. The app's own rules
  (adult content off by default; two blocks that are always on) check every request, but they work on words, so what
  an image model actually draws also depends on the model you installed. On cards with less than 10 GB free, the chat
  model is paused while a picture is made, so the next answer takes longer to start.
- **Who:** Anyone using 🎨 IMAGES.
- **Workaround:** Use image models suited to your audience.

## Workspace is experimental and needs admin permission once

- **Problem:** The 🛠 Workspace feature (the AI makes and runs programs in its own folder) runs opencode as a separate,
  limited Windows account. SET UP SAFE WORKSPACE makes that account and its walls, which needs an administrator's
  permission once (a Windows prompt). On a PC with big extra drives, closing them to the account can take a few minutes.
  The walls are Windows permissions and firewall rules: a program you run yourself as an administrator can still change
  them.
- **Who:** Anyone wanting Workspace.
- **Workaround:** Settings › Workspace › SET UP SAFE WORKSPACE, then RUN THE SELF-CHECK any time. REMOVE WORKSPACE undoes
  it (it asks before deleting the work folder).

## Strata update watch expects Strata's usual folders

- **Problem:** The Strata speed check and rollback find Strata through the `strata` command on your PATH and the
  `STRATA_DATA_DIR` environment variable. If Strata isn't on your PATH, those features stay hidden.
- **Who:** Strata users who didn't add Strata's `bin` folder to PATH.
- **Workaround:** Add it to PATH (Strata's README shows how), or set `StrataCli` and `StrataDataDir` in settings.json.

## Many chats at once haven't been measured

- **Problem:** Benchmarks and the Shootout send one request at a time. Speed with several chats in parallel isn't
  measured yet.
- **Who:** Anyone running a shared or multi-user engine.
- **Workaround:** None yet.

## Windows only

- **Problem:** The app is built with WPF and runs only on Windows 10/11 (x64).
- **Who:** macOS and Linux users.
- **Workaround:** None.
