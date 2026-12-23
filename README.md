<img src="docs/icon.png" width="128" alt="RAMTree icon: a green tree growing from a stick of RAM">

# RAMTree

**See which apps are using your computer's memory, live, as a circle or as bars.**

RAMTree is a small native app for macOS and Windows. It adds up every helper process under the app it belongs to, so a browser with dozens of processes shows up as one number. Click an app to see what is inside it, and quit what you don't need.

![Circle view: a ring chart of memory by app, with a list beside it](docs/circle.png)

*All pictures here use made-up sample data.*

## Contents

- [Features](#features)
- [Two views](#two-views)
- [Install](#install): [Mac](#install-on-a-mac) or [Windows](#install-on-windows)
- [Using it](#using-it)
- [How memory is measured](#how-memory-is-measured)
- [Command line and browser versions](#command-line-and-browser-versions)
- [Privacy and safety](#privacy-and-safety)
- [Development](#development)

## Features

- **Grouped by app.** Helper processes count towards the app that contains them.
- **Two views of the same data.** Switch between a circle and bars at any time.
- **Look inside.** Open an app to see its processes, or open "macOS and system" to see what the system uses.
- **Readable helper names.** Chromium and Electron helpers are labelled by what they do: tab / window, extension, graphics (GPU), network service.
- **Quit from the list.** RAMTree always asks first.
- **Live, but light.** It updates about every 3 seconds, and stops completely while its window is out of sight (on Windows, while it is minimized).
- **Light and dark mode.**
- **No dependencies.** One source file for each system, built with tools from Apple or Windows itself.

## Two views

Use the **Circle / Bars** switch at the top of the window, or press <kbd>⌘1</kbd> and <kbd>⌘2</kbd>. RAMTree remembers your choice.

### Circle

A ring with the total in the middle, and the list beside it. It is good for seeing how all of your memory is divided up.

![Circle view](docs/circle.png)

### Bars

One bar for each of the largest items, with its name above and its size at the end, and the list beside it. All bars start at the same place, which makes similar sizes easier to compare. Point at a bar to see its percentage.

![Bars view: one bar for each app, with a list beside them](docs/bar.png)

In dark mode:

![Bars view in dark mode](docs/bar-dark.png)

### Inside an app

Both views open the same way. This is a browser, split into its processes:

![The processes inside a browser, each labelled by its job](docs/inside-app.png)

## Install

[Mac](#install-on-a-mac) · [Windows](#install-on-windows) · [Build it yourself](#build-it-yourself)

You don't need administrator rights or any developer tools.

### Install on a Mac

You need macOS 14 or later, on Apple Silicon or Intel.

1. Open **Terminal**: press <kbd>⌘</kbd> <kbd>Space</kbd>, type `Terminal`, and press <kbd>Return</kbd>.
2. Paste this line and press <kbd>Return</kbd>:

   ```bash
   curl -fsSL https://raw.githubusercontent.com/brandonchanfennimore/RamTree/main/install.sh | sh
   ```

3. RAMTree opens by itself. To open it later, search for `RAMTree` with <kbd>⌘</kbd> <kbd>Space</kbd>, or look in the `Applications` folder inside your home folder.

**To update:** quit RAMTree, then do the same steps again.

**To uninstall:** quit RAMTree, then run:

```bash
rm -rf ~/Applications/RAMTree.app
```

### Install on Windows

You need 64-bit Windows 11, or Windows 10 version 1903 or later.

1. Open **PowerShell**: press the <kbd>Windows</kbd> key, type `PowerShell`, and press <kbd>Enter</kbd>.
2. Paste this line and press <kbd>Enter</kbd>:

   ```powershell
   irm https://raw.githubusercontent.com/brandonchanfennimore/RamTree/main/install.ps1 | iex
   ```

3. RAMTree opens by itself. To open it later, search for `RAMTree` in the Start menu.

**To update:** close RAMTree, then do the same steps again.

**To uninstall:** run this in PowerShell. It closes RAMTree first, because Windows does not delete an app that is running:

```powershell
Stop-Process -Name RAMTree -Force -ErrorAction SilentlyContinue
Start-Sleep 2
Remove-Item -Recurse "$env:LOCALAPPDATA\Programs\RAMTree"
Remove-Item "$([Environment]::GetFolderPath('Programs'))\RAMTree.lnk"
```

### If something goes wrong

| Message or problem | What to do |
| --- | --- |
| `RAMTree is running` | Quit RAMTree, then run the install line again. |
| `Access to the path 'RAMTree.exe' is denied` | RAMTree is still running. End it in Task Manager, then try again. If it is not running, security software may be holding the file: restart the PC and try again. |
| `404` or `Not Found` | There may be no [release](https://github.com/brandonchanfennimore/RamTree/releases) to download yet. You can [build it yourself](#build-it-yourself). |
| `RAMTree needs .NET Framework 4.8` | Run Windows Update, then try again. |
| A security warning, or the app is blocked | The apps are not signed with a paid certificate. Use the install line instead of downloading in a browser, which usually avoids the warning. Some work computers block unsigned apps either way. |

### Build it yourself

**On a Mac**, you need Xcode or its command line tools. If you have neither, run `xcode-select --install` first.

```bash
git clone https://github.com/brandonchanfennimore/RamTree.git
cd RamTree
./build.sh
open ~/Applications/RAMTree.app
```

**On Windows**, you need Git to get the code. The compiler comes with Windows.

```powershell
git clone https://github.com/brandonchanfennimore/RamTree.git
cd RamTree
powershell -ExecutionPolicy Bypass -File windows\build.ps1
.\windows\RAMTree.exe
```

## Using it

| To do this | Do this |
| --- | --- |
| Switch views | Use the **Circle / Bars** switch, or <kbd>⌘1</kbd> / <kbd>⌘2</kbd> |
| See details of a slice or bar | Point at it |
| Open an app or group | Click its slice, bar or row (names in blue can be opened) |
| Open the small items | Click the last, gray slice or bar |
| Go back | Click **Back**, the middle of the circle, or the path at the top, or press <kbd>⌘[</kbd> |
| Quit an app or process | Right-click its row and choose **Quit**, or select it and use the button at the top right |
| Find an app on disk | Right-click its row and choose **Show in Finder** |
| Refresh now | Press <kbd>⌘R</kbd> |

On Windows, use <kbd>Ctrl</kbd> instead of <kbd>⌘</kbd>, <kbd>Backspace</kbd> to go back, and **Show in File Explorer** to find an app.

The seven largest items get colors. The rest share one gray slice or bar.

## How memory is measured

On a Mac:

- **Each process** is measured by its memory footprint, the same figure Activity Monitor shows.
- **Slices can add up to more than the memory in use.** macOS compresses memory that is idle, but a footprint counts it at full size.
- **Free memory** includes files that macOS keeps around and can drop at any time.
- **macOS and system** covers system processes, the kernel, and shared memory. It also includes anything in use that the processes RAMTree can read do not explain.
- **Other users' processes**, including those run by the system, cannot be read directly. While you have the system group open, RAMTree measures them with `top`, about once a minute.

On Windows:

- **Each process** is measured by its private working set, the same figure Task Manager shows.
- **Programs are grouped by their file.** A helper counts towards the program that started it if it sits in that program's folder, or is a WebView2 browser.
- **Windows and system** covers Windows' own processes, drivers, and memory shared between processes.

## Command line and browser versions

The repository also has two Python scripts, for macOS only. They need Python 3 and nothing else.

**In the terminal**, list apps by memory, then choose one to quit or press Return to exit:

```bash
python3 ramtree.py
```

Add `-a` to list every process under each app.

**In the browser**, open a live dashboard at `http://127.0.0.1:8765`:

```bash
python3 ramviz.py
```

These scripts measure *resident* memory, which counts shared memory once for every process that uses it. Their numbers will differ from the Mac app's.

The Circle / Bars switch is only in the apps. The browser dashboard always uses bars.

## Privacy and safety

- Nothing is sent anywhere. The browser dashboard only accepts connections from your own Mac.
- Nothing is quit until you confirm it.
- Apps get a normal Quit, so they can offer to save your work. On Windows, a program without a window can only be ended at once; RAMTree says so before you confirm. The Python scripts send a quit signal (`SIGTERM`) instead, so save first.
- RAMTree warns you before quitting something that is part of macOS or Windows.

## Development

| File | What it is |
| --- | --- |
| `main.swift` | The whole Mac app |
| `build.sh` | Builds and signs the Mac app |
| `windows/` | The Windows app, its icon and its build script |
| `install.sh`, `install.ps1` | The install commands for Mac and Windows |
| `.github/workflows/build.yml` | Builds and tests both apps, and publishes releases |
| `AppIcon.svg`, `AppIcon.icns` | The app icon: drawing, and the file the app uses |
| `ramtree.py` | Terminal version |
| `ramviz.py` | Browser version |
| `test_ramtree.py` | Checks for the Python code |
| `docs/` | Pictures for this page |

Run the checks:

```bash
~/Applications/RAMTree.app/Contents/MacOS/RAMTree --test
python3 test_ramtree.py
```

On Windows, `RAMTree.exe --test` and `RAMTree.exe --screenshots <folder>` do the same as on a Mac.

To publish a release, push a version tag. Both apps are built, tested and attached to it:

```bash
git tag v1.0 && git push origin v1.0
```

Print the overview as text:

```bash
~/Applications/RAMTree.app/Contents/MacOS/RAMTree --list
```

Make the pictures again after changing the design:

```bash
~/Applications/RAMTree.app/Contents/MacOS/RAMTree --screenshots docs
```
