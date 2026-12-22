# Tired's AI Monitor 1.5.1 Beta

Code cleanup: removed unused packages, dead code and excess comments. No feature changes.

## Downloads

- `TiredsAIMonitor-1.5.1-Setup.exe`: the installer (for you only without admin rights, or for all users).
- `TiredsAIMonitor-1.5.1-win-x64.zip`: no install; unzip and run `TiredsAIMonitor.exe`.
- `SHA256SUMS.txt`: hashes to check your download.

Windows 10 or 11, 64-bit. The .NET runtime is included. Settings and data from 1.5.0 are kept as they are.

## What changed

- **Packages:** two duplicate package references removed from the app project (System.Security.Cryptography.ProtectedData
  is already part of the Windows Desktop runtime; Microsoft.Playwright already comes with the downloads component).
  Every package that remains is used. The shipped files are the same set as before.
- **Dead code:** unused `using` lines, methods, fields, parameters and an unused colour; an update fetch for
  the Shootout's download list that no button ever called; seven old measuring scripts in `tools/`. Test-only hooks
  that were still compiled into the normal build are now in test builds only, like the rest of the test code.
- **Comments:** labels that repeated the code, step-by-step narration and dated notes removed; long comments shortened.
  Comments that explain *why* (engine quirks, Windows quirks, safety rules) are kept. The comment pass changed no code:
  the compiled program was byte-for-byte the same before and after it.

## Before and after

| | 1.5.0 Beta | 1.5.1 Beta |
|---|---:|---:|
| Source files (C#, XAML, project, scripts) | 106 | 100 |
| Lines of code | 19,699 | 19,545 |
| Comment lines | 1,356 | 1,139 |
| Comments, share of source characters | 10.4% | 8.9% |
| Package references | 9 | 7 |
| Compiler warnings | 15 | 4 |
| `TiredsAIMonitor.dll` | 1,472,000 bytes | 1,465,856 bytes |
| Installer | 75,238,724 bytes | 75,241,878 bytes |
| Zip | 104,757,777 bytes | 104,754,677 bytes |

The download size is about the same: almost all of it is the included .NET runtime, and no shipped file was dropped.

## Tested

Unit checks (quality graders 327/327, Shootout download refusals 9/9, update check 30/30, setup cards 13/13), and on
Strata, llama.cpp, Basalt and Ollama: start and close, chat, a long reply, Stop, Under the Hood, a picture, the web
reader, the Workspace in Ask mode, and a short Shootout across all four. On a clean Windows 11 PC with no .NET: install,
first-run setup, the web reader, Safe Workspace setup and removal, and uninstall.
