<img src="docs/icon.png" width="128" alt="RAMTree icon: a green tree growing from a stick of RAM">

# RAMTree

**See which apps are using your Mac's memory, live, as a circle or as bars.**

RAMTree is a small native macOS app. It adds up every helper process under the app it belongs to, so a browser with dozens of processes shows up as one number. Click an app to see what is inside it, and quit what you don't need.

![Circle view: a ring chart of memory by app, with a list beside it](docs/circle.png)

*All pictures here use made-up sample data.*

## Contents

- [Features](#features)
- [Two views](#two-views)
- [Install](#install)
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
- **Live, but light.** It updates about every 3 seconds, and stops completely while its window is out of sight.
- **Light and dark mode.**
- **No dependencies.** One Swift file, built with Apple's own tools.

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

You need macOS 14 or later, and Xcode or its command line tools. If you have neither:

```bash
xcode-select --install
```

Then download and build:

```bash
git clone https://github.com/brandonchanfennimore/RamTree.git
cd RamTree
./build.sh
open ~/Applications/RAMTree.app
```

The script puts the app in `~/Applications`, replacing any earlier build. Quit RAMTree before you build again.

To uninstall, delete `~/Applications/RAMTree.app`.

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

The seven largest items get colors. The rest share one gray slice or bar.

## How memory is measured

- **Each process** is measured by its memory footprint, the same figure Activity Monitor shows.
- **Slices can add up to more than the memory in use.** macOS compresses memory that is idle, but a footprint counts it at full size.
- **Free memory** includes files that macOS keeps around and can drop at any time.
- **macOS and system** covers system processes, the kernel, and shared memory. It also includes anything in use that the processes RAMTree can read do not explain.
- **Other users' processes**, including those run by the system, cannot be read directly. While you have the system group open, RAMTree measures them with `top`, about once a minute.

## Command line and browser versions

The repository also has two Python scripts. They need Python 3 and nothing else.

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

The Circle / Bars switch is only in the Mac app. The browser dashboard always uses bars.

## Privacy and safety

- Nothing is sent anywhere. The browser dashboard only accepts connections from your own Mac.
- Nothing is quit until you confirm it.
- In the Mac app, apps get a normal Quit, so they can offer to save your work. The Python scripts send a quit signal (`SIGTERM`) instead, so save first.
- RAMTree warns you before quitting something that is part of macOS.

## Development

| File | What it is |
| --- | --- |
| `main.swift` | The whole Mac app |
| `build.sh` | Builds and signs the app |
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

Print the overview as text:

```bash
~/Applications/RAMTree.app/Contents/MacOS/RAMTree --list
```

Make the pictures again after changing the design:

```bash
~/Applications/RAMTree.app/Contents/MacOS/RAMTree --screenshots docs
```
