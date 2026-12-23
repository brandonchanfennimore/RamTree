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

You don't need administrator rights on Windows, or any developer tools.

### Install on a Mac

You need macOS 14 or later, on Apple Silicon or Intel.

1. Download **[RAMTree.dmg](https://github.com/brandonchanfennimore/RamTree/releases/latest/download/RAMTree.dmg)** and open it.
2. Drag **RAMTree** onto the **Applications** folder.
3. Open RAMTree from Applications. The first time, macOS blocks it, because the app is not signed with a paid Apple certificate. Click **Done**, open **System Settings > Privacy & Security**, scroll down, and click **Open Anyway** next to RAMTree.

**Or install it from Terminal**, which usually avoids that warning:

```bash
curl -fsSL https://raw.githubusercontent.com/brandonchanfennimore/RamTree/main/install.sh | sh
```

This puts RAMTree in the `Applications` folder inside your home folder, unless it is already in the main one.

**To uninstall:** quit RAMTree, then drag it from Applications to the Trash.

### Install on Windows

You need 64-bit Windows 11, or Windows 10 version 1903 or later.

1. Download **[RAMTree-Setup.exe](https://github.com/brandonchanfennimore/RamTree/releases/latest/download/RAMTree-Setup.exe)** and open it.
2. If Windows shows "Windows protected your PC", click **More info**, then **Run anyway**. It appears because the app is not signed with a paid certificate.
3. Follow the steps. RAMTree is then in the Start menu.

**Or install it from PowerShell**, which usually avoids that warning:

```powershell
irm https://raw.githubusercontent.com/brandonchanfennimore/RamTree/main/install.ps1 | iex
```

**To uninstall:** close RAMTree, then open **Settings > Apps > Installed apps**, find RAMTree, and choose **Uninstall**.

### Updates

RAMTree looks for a new version each time it opens. If there is one, you can choose **Install and Restart** or **Skip for Now**. If you skip, it asks again the next time you open it.

To look at any other time, choose **RAMTree > Check for Updates…** on a Mac, or click **Check for Updates** at the bottom of the window on Windows.

Versions 1.0 and 1.1 cannot update themselves. Install the new version once, as above.

### If something goes wrong

| Message or problem | What to do |
| --- | --- |
| `RAMTree is running` | Close RAMTree, then try again. |
| A security warning, or the app is blocked | Follow the step about it above, or use the Terminal or PowerShell line. Some work computers block unsigned apps either way. |
| RAMTree could not be updated | Your current version still works. Download the new one and install it over the old one. On a Mac, RAMTree must be in Applications, not opened from the `.dmg`. |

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

- RAMTree contacts only GitHub, to look for a new version when it opens and to download it if you agree. GitHub sees your IP address, as with any download. Nothing about your apps or memory is sent.
- Each update is checked against the checksum GitHub publishes for it before it is installed.
- The browser dashboard only accepts connections from your own Mac.
- Nothing is quit until you confirm it.
- Apps get a normal Quit, so they can offer to save your work. On Windows, a program without a window can only be ended at once; RAMTree says so before you confirm. The Python scripts send a quit signal (`SIGTERM`) instead, so save first.
- RAMTree warns you before quitting something that is part of macOS or Windows.

## Development

| File | What it is |
| --- | --- |
| `main.swift` | The whole Mac app |
| `build.sh` | Builds and signs the Mac app |
| `windows/` | The Windows app, its icon, its build script and its setup |
| `package.sh` | Makes the Mac `.dmg` and `.zip` |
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

To publish a release, push a version tag. Both apps are built, tested and attached to it, and installed copies then offer it as an update. Use numbers only, such as `v1.2` or `v1.2.1`:

```bash
git tag v1.2 && git push origin v1.2
```

A copy built from source has version 0.0 and does not look for updates by itself.

Print the overview as text:

```bash
~/Applications/RAMTree.app/Contents/MacOS/RAMTree --list
```

Make the pictures again after changing the design:

```bash
~/Applications/RAMTree.app/Contents/MacOS/RAMTree --screenshots docs
```
