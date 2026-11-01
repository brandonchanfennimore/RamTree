#!/usr/bin/env python3
"""Group running processes by the app they belong to and show RAM per app.

Usage:
  python3 ramtree.py          # list apps, then optionally quit one
  python3 ramtree.py -a       # also list every subprocess under each app
"""
import os
import re
import signal
import subprocess
import sys
from collections import defaultdict


def processes():
    # comm = full executable path on macOS; rss in KB
    out = subprocess.run(["ps", "-axo", "pid=,ppid=,rss=,comm="],
                         capture_output=True, text=True, check=True).stdout
    for line in out.splitlines():
        parts = line.split(None, 3)
        if len(parts) == 4:
            pid, ppid, rss, path = parts
            yield int(pid), int(ppid), int(rss), path


def arguments():
    """{pid: full command line}. Separate ps call since comm paths contain spaces and can't be split from args."""
    out = subprocess.run(["ps", "-axo", "pid=,args="], capture_output=True, text=True, check=True).stdout
    return {int(pid): args for pid, args in (line.split(None, 1) for line in out.splitlines() if " " in line.strip())}


def role(args):
    """What a Chromium/Electron helper does, from its --type flags; "" for anything else."""
    t = re.search(r"--type=(\S+)", args)
    if not t:
        return ""
    if "--extension-process" in args:
        return "extension"
    if t.group(1) == "renderer":
        return "tab / window"
    if t.group(1) == "gpu-process":
        return "graphics (GPU)"
    sub = re.search(r"--utility-sub-type=([^.\s]+)", args)
    return f"{sub.group(1)} service" if sub else t.group(1)


def owner(path):
    # First ".app" in the path is the owning app: /Applications/Slack.app/.../Slack Helper (Renderer).app/...
    m = re.search(r"([^/]+)\.app(/|$)", path)
    if m:
        return m.group(1)
    # ponytail: non-app processes (daemons, XPC services) grouped by binary name; macOS
    # "responsible pid" would attribute XPC helpers to their app but needs private APIs.
    return "[system] " + os.path.basename(path)


def memory():
    """(total_kb, used_kb) the way Activity Monitor counts it: used = app memory + wired + compressed."""
    total = int(subprocess.run(["sysctl", "-n", "hw.memsize"], capture_output=True, text=True, check=True).stdout)
    out = subprocess.run(["vm_stat"], capture_output=True, text=True, check=True).stdout
    page = int(re.search(r"page size of (\d+)", out).group(1))
    pages = {k: int(v) for k, v in re.findall(r'^"?([^":]+)"?:\s+(\d+)\.', out, re.M)}
    used = (pages["Anonymous pages"] - pages["Pages purgeable"] + pages["Pages wired down"]
            + pages["Pages occupied by compressor"]) * page
    return total // 1024, used // 1024


def human(kb):
    return f"{kb / 1024 / 1024:.2f} GB" if kb >= 1024 * 1024 else f"{kb / 1024:.0f} MB"


def grouped():
    """[(app, [(rss_kb, pid, name), ...]), ...] sorted by total RAM, biggest first."""
    apps = defaultdict(list)
    me = os.getpid()
    args = arguments()
    for pid, ppid, rss, path in processes():
        if pid != me:
            r = role(args.get(pid, ""))
            name = os.path.basename(path) + (f" · {r}" if r else "")
            apps[owner(path)].append((rss, pid, name))
    return sorted(apps.items(), key=lambda kv: -sum(p[0] for p in kv[1]))


def quit_pids(pids):
    """SIGTERM each pid (polite quit, like Activity Monitor's "Quit"). Returns pids we lacked permission for."""
    denied = []
    for pid in pids:
        try:
            os.kill(pid, signal.SIGTERM)
        except ProcessLookupError:
            pass  # already gone (helpers exit when parent quits)
        except PermissionError:
            denied.append(pid)
    return denied


def main():
    show_all = "-a" in sys.argv
    ranked = grouped()
    apps = dict(ranked)
    total = sum(p[0] for procs in apps.values() for p in procs)
    print(f"\nTotal resident memory across processes: {human(total)}\n")
    print(f"{'#':>3}  {'RAM':>9}  {'procs':>5}  APP")
    for i, (app, procs) in enumerate(ranked, 1):
        print(f"{i:>3}  {human(sum(p[0] for p in procs)):>9}  {len(procs):>5}  {app}")
        if show_all or i <= 10:
            for rss, pid, name in sorted(procs, reverse=True)[: None if show_all else 5]:
                print(f"{'':>3}  {human(rss):>9}  {'':>5}    └ {name}  (pid {pid})")
            if not show_all and len(procs) > 5:
                print(f"{'':>22}    └ … {len(procs) - 5} more (run with -a)")

    choice = input("\nNumber of app to quit (Enter to exit): ").strip()
    if not choice.isdigit() or not 1 <= int(choice) <= len(ranked):
        return
    app, procs = ranked[int(choice) - 1]
    if app.startswith("[system]"):
        print("Warning: this is a system process; quitting it may destabilize macOS.")
    if input(f"Quit '{app}' ({len(procs)} processes)? [y/N] ").lower() != "y":
        return
    for pid in quit_pids([pid for _, pid, _ in procs]):
        print(f"  no permission for pid {pid} (owned by another user / root)")
    print("Sent quit signal.")


if __name__ == "__main__":
    main()
