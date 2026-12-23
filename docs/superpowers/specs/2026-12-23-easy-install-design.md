# Easy install for macOS and Windows: design

Approved 2026-12-23.

**Goal:** people install RAMTree with one pasted command, on macOS or Windows, without cloning or building.

**Approaches considered for Windows**
- Port the browser dashboard: smallest, but bars only and not a real app. Not chosen.
- **Native app (chosen).** C# and WPF on .NET Framework 4.8, which current Windows 10 and 11 include. WinUI and .NET 10 need a bundled runtime; Electron uses too much of the memory being measured.

**Windows app**
- One source file, compiled by the C# 5 compiler that ships with Windows.
- Same views and navigation as the Mac app. Updates every 3 seconds and pauses while minimized.
- Groups by program. A helper counts towards the program that started it when it lives in that program's folder, or is WebView2.
- Memory is the private working set. No admin rights.
- Quit always asks. Programs with a window get a normal close. Others are force-ended, with a warning. Critical Windows processes are refused.

**Install**
- macOS: `install.sh` puts a universal app in `~/Applications`.
- Windows: `install.ps1` puts `RAMTree.exe` in `%LOCALAPPDATA%\Programs\RAMTree`, with a Start menu shortcut.
- Both download the latest GitHub release. Running one again updates the app.
- Pushing a `v*` tag builds, tests and publishes both apps.

**Not included:** paid signing or notarization, automatic updates, an MSI, package managers.
