# Contributing to Tired's AI Monitor

Thanks for helping. Tired's AI Monitor is a Beta, so bug reports are the most useful thing you can send.

## Reporting a bug
Open an issue with the **Bug report** form. The most helpful reports say:
- the version (Settings › About), your Windows version, graphics card and RAM
- which AI engine and model you use (Strata, llama.cpp, Ollama, Basalt, LM Studio…) and its version
- what you did, what you expected, and what happened instead
- any error text, and the log lines from `%LOCALAPPDATA%\TiredsAIMonitor\data\` (`error.log`, `commands.log`)

**Before you attach anything, check it for private things:** chat text, file paths with your name, keys or tokens.
The app never sends anything itself; only what you paste into the issue is shared.

## Asking for a feature
Use the **Feature request** form. Say what you want to do and why; a screenshot or sketch helps.

## Security problems
Please don't open a public issue for something that could put people at risk (for example a way around the
Workspace's walls or the web reader's address checks). Open an issue that only says "security report, please
contact me", and we'll find a private way to talk.

## Building it yourself
You need Windows 10 or 11 (x64) and the [.NET 10 SDK](https://dotnet.microsoft.com/download).
```
dotnet build src\AIMonitor -c Release
```
The program is `src\AIMonitor\bin\Release\net10.0-windows\TiredsAIMonitor.exe`.
To make the download packages (zip, installer, SHA256SUMS) you also need [Inno Setup 6](https://jrsoftware.org/isinfo.php):
```
powershell -File tools\build-release.ps1
```
Test builds with the developer test switches: `dotnet build src\AIMonitor -c Debug` (see `docs\DEVELOPER-NOTES.md`).
Always test with a separate profile (`--profile=C:\somewhere\test-profile`) so your own chats and settings aren't touched.

## Pull requests
- Keep each one to a single change, and say how you tested it (engine, model, screenshots for anything on screen).
- Follow the house rules in `docs\DEVELOPER-NOTES.md`: numbers on screen come from the engine or are labelled
  "measured by app"; a stat an engine can't give is hidden, never shown as zero or guessed.
- No telemetry, no accounts, no network use beyond what the user switches on.
- By sending a pull request you agree that your change is licensed under the GPLv3, like the rest of the project.
