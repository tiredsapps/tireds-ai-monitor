# Tired's AI Monitor: false-positive reports (templates to send)

Nothing here has been sent. The owner of the build sends these, if and when they want to.

## What happened

On 16 Dec 2026 at 07:48 (a scheduled scan), Malwarebytes 5.8.2 quarantined a development build of AI Monitor:

| | |
|---|---|
| File | `C:\Users\…\AppData\Local\Temp\aimon-buildcheck\AIMonitor.dll` (a test build, since deleted) |
| Detection | `MachineLearning/Anomalous.100%` (engine "shuriken": machine-learning heuristics, not a signature for known malware) |
| SHA-256 | `c17c3e8787fd79abc60b286fd478848cfc8b4bfff373ee6e30ecb26ba9c98bfc` |
| MD5 | `cf45ddce9bb70a3441273c5a6d18d2c4` |

Microsoft Defender (signatures 1.467.26.0) found nothing in the installed release, before or after the changes below.

## What AI Monitor is (plain description for the report)

AI Monitor is a free Windows desktop app (C#, .NET 10, WPF) that shows how AI language models running on the user's
own PC are doing: speed, graphics-card use, and the engines' own statistics. It also has a chat window, a benchmark,
and a "Shootout" that compares AI engines. Everything runs locally.

Why a scanner's machine-learning model might find it unusual, and what each part really does:

* **It starts other programs.** It starts AI engines (llama.cpp's `llama-server.exe`, Strata, Basalt, Ollama) and short
  commands such as `llama-server --version`. All of this is in one component, `AIMonitor.Commands.dll`, with plain
  command lines. There is no PowerShell, no encoded command and no hidden window. Engines get their own console
  window, minimized to the taskbar, and every command line is written to `commands.log` in AI Monitor's data folder.
* **It runs a coding assistant under a separate, restricted Windows account (`TiredsAI`).** This uses
  `CreateProcessWithLogonW` and Windows job objects, so that the assistant can't reach the user's own files. This is
  in `AIMonitor.Commands.dll` too. The account's password is stored with Windows DPAPI for the current user.
* **It downloads files.** Model and engine files come only from a fixed, built-in list (Hugging Face and the engines'
  own GitHub releases), and each file is checked against its SHA-256. Playwright's headless Chromium is also downloaded
  if the user asks for it, to read web pages. All of this is in `AIMonitor.Downloads.dll`. Downloads go into AI
  Monitor's own folders, never into Temp.
* **It has a list of commands it refuses.** The workspace's safety rules name commands that the assistant may never
  run, such as firewall, account, service and Defender settings. These are a block list, not actions.
* **It isn't code-signed yet** (see `code-signing-options.md`).

The flagged file was built into the Windows Temp folder for a quick compile check. That is no longer done:
AI Monitor is now built only inside its own project folder.

## Changes made since the detection (16 Dec 2026)

* **File details:** every AI Monitor .exe and .dll now has product name, company, description, version and copyright
  set (before: product and company were just "AIMonitor", with no description or copyright).
* **No hidden windows:** engines, the search engine and the image engine now open their own minimized console windows
  instead of hidden ones. The restricted-account programs show minimized too (before: `SW_HIDE`).
* **Separate, plainly named components:** `AIMonitor.Commands.dll` starts programs and `AIMonitor.Downloads.dll`
  downloads files.
* **No Temp:** the headless browser and AI Monitor's scratch files now live in `%LOCALAPPDATA%\AIMonitor`.
* **No test data in the program:** a table of sample firewall and admin commands, which a test used to check they are
  refused, has moved out of the shipped DLL into the source tree's `tests` folder.
* **No unsigned bundled native library:** AI Monitor now uses Windows' own `winsqlite3.dll`, which is signed by
  Microsoft, instead of shipping its own unsigned `e_sqlite3.dll` (three copies, one per CPU type, with no file
  details).
* **Normal folder build:** no single-file bundle, no self-extracting or compressed exe, and no packer or obfuscation.
  The manifest asks for `asInvoker`, so it never asks for admin rights.

## What was tested to find the cause (16 Dec 2026)

Release 1.2.0's `AIMonitor.dll` (SHA-256 `cb2907bb9c84d28318e8af1c3e24ba28c2c1d35b3735c82fd2410610601db70d`) is still
flagged, as `MachineLearning/Anomalous.97%`. The other 145 files in the release folder, including
`AIMonitor.Commands.dll` and `AIMonitor.Downloads.dll`, are not flagged.

To find the cause, 40 test builds of the DLL were checked with Malwarebytes' real-time protection:

| Test build | Result |
|---|---|
| Unchanged | flagged 97% |
| All 42 Windows API declarations (P/Invoke) removed | flagged 97% |
| All text strings, identifiers, blobs or embedded resources blanked (binary edits) | flagged 100% (blanking itself looks odd) |
| Every method body emptied (valid DLL, no code) | clean |
| Either half of the code emptied | flagged 95% |
| Only one area's code kept, the rest emptied | Workspace, test harnesses or main window: flagged 93–94%; Shootout, web, engines or other services: clean |
| Only one source file's code kept (24 files tried) | all clean |
| Test harnesses and/or the Workspace removed | flagged 97% |
| Control: AIMonitor.Commands.dll, AIMonitor.Downloads.dll, Jint.dll or SmartReader.dll, renamed AIMonitor.dll | clean |

So no single API, string, resource or file causes it. The score comes from the overall profile of a large
(1.5 MB), unsigned, new .NET desktop app that starts programs, reads and writes files and talks to local servers.
Moving code between DLLs doesn't change the verdict. This is a false positive best fixed by review and allow-listing
on Malwarebytes' side, and in the long run by code signing.

## Files and hashes

See `release-hashes.md`, written for the build that was installed. It lists every .exe and .dll with size, maker,
version, whether it is signed, and its SHA-256.

## Source code

Repository link: *(add once the project is public on GitHub)*

---

## Malwarebytes false-positive submission

Where to send it: Malwarebytes' false-positive form on their support site, or the "False Positives" section of the
Malwarebytes forums. Use the current address from their website, and attach the file only if asked.

> **Product:** Malwarebytes 5.8.2.430 (Windows), scheduled scan, 16 Dec 2026
> **Detection:** MachineLearning/Anomalous.100%
> **File:** AIMonitor.dll, SHA-256 c17c3e8787fd79abc60b286fd478848cfc8b4bfff373ee6e30ecb26ba9c98bfc (a development
> build; the current release's files and hashes are listed below)
>
> AI Monitor is a free desktop app I wrote. It shows how AI models running locally on my own PC are performing, and it
> has a local chat and benchmark. It is a .NET 10 WPF app, built from source on my PC, and it isn't signed yet. It starts
> local AI engines (llama.cpp, Ollama and others) with plain command lines in visible windows, and downloads model files
> only from a fixed list (Hugging Face, GitHub), checked by SHA-256. It runs a coding assistant under a restricted local
> Windows account. It has no packer, obfuscation, persistence or self-update, and it doesn't change security settings.
>
> Since the detection I've added full file details, removed hidden windows, moved program-starting and download code
> into separately named DLLs, and stopped using the Temp folder. Current release files: *(paste the table from
> release-hashes.md)*. Source: *(repo link)*.
>
> Could you please review the detection? Thank you.

## Microsoft Defender submission (template, in case Defender ever flags it)

Where to send it: Microsoft Security Intelligence, "Submit a file for malware analysis"
(`https://www.microsoft.com/en-us/wdsi/filesubmission`). Choose "Home customer", then "Incorrectly detected as
malware/malicious".

> **Detection name:** *(as shown in Windows Security > Protection history)*
> **File name / SHA-256:** *(from release-hashes.md)*
> **Definition version:** *(Windows Security > About)*
>
> This is AI Monitor, a free desktop app I wrote that monitors AI models running locally on my PC. It is unsigned.
> It starts local AI engines with plain command lines in visible windows (`AIMonitor.Commands.dll`). It downloads model
> files only from a fixed list, checked by SHA-256 (`AIMonitor.Downloads.dll`). It does not change security settings,
> persist itself or need admin rights (manifest `asInvoker`). Please review the detection.
