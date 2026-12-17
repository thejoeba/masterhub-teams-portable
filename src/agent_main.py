"""omh-agent.exe: the frozen (PyInstaller) entry point of the portable bundle.

usage: omh-agent.exe                 run the agent (the teams and mic modules)
       omh-agent.exe --list          which modules would run
       omh-agent.exe --selftest      load every module and draw a few keys, then exit
       omh-agent.exe <script> [args] run one of the scripts in modules\\ (omh-focus, omh-teams)
       omh-agent.exe --install-config <bundle config folder> [--replace]   (setup.cmd)

The helper scripts are not frozen into the exe: they sit in modules\\ beside it and load from
disk as they do in a checkout (omh-agent finds them through its SEARCH list). A module that
shells out to a helper command runs [sys.executable, script], which here is this exe, hence
the <script> form.
"""
import os
import sys

# The modules are plain files loaded at run time, so PyInstaller can't see what they import:
# name it all here so it gets bundled.
import asyncio, base64, ctypes, ctypes.wintypes, fnmatch, glob, importlib.machinery, importlib.util  # noqa: E401,F401
import io, json, math, re, runpy, select, socket, subprocess, threading, time, tomllib  # noqa: E401,F401
import urllib.request, urllib.parse  # noqa: E401,F401
import cairo  # noqa: F401
from PIL import Image  # noqa: F401
import winrt.windows.foundation  # noqa: F401
import winrt.windows.foundation.collections  # noqa: F401
import winrt.windows.media.control  # noqa: F401

APP = os.path.dirname(os.path.abspath(sys.executable if getattr(sys, "frozen", False) else __file__))
MODULES = os.path.join(APP, "modules")


def load(path, name):
    loader = importlib.machinery.SourceFileLoader(name, path)
    mod = importlib.util.module_from_spec(importlib.util.spec_from_loader(name, loader))
    loader.exec_module(mod)
    return mod


def selftest():
    """Loads each module as the agent would and draws with cairo + Pillow; prints what worked."""
    agent = load(os.path.join(MODULES, "omh-agent"), "omh_agent_main")
    here, chosen, skipped = agent.plan()
    print("platform:", ", ".join(here))
    print("modules:", chosen, "skipped:", skipped)
    ok = True
    for name, script in chosen.items():
        try:
            mod = agent.load(name, script)
            print(f"  {name}: loaded {script} from {mod.__file__}")
        except Exception as e:
            ok = False
            print(f"  {name}: FAILED {type(e).__name__}: {e}")
            continue
        try:
            if name == "mic":
                print(f"    draw_volume -> {len(mod.draw_volume(42, False, 0))} base64 bytes")
                print(f"    draw_idle_play -> {len(mod.draw_idle_play(0))} base64 bytes")
            if name == "teams":
                jpeg = mod.draw_key({"label": "Mic", "image": os.path.join(mod.plat.ICONS, "teams", "mic.png")}, 0,
                                    dot=(0.36, 0.75, 0.29), badge=3)
                print(f"    draw_key -> {len(jpeg)} base64 bytes")
        except Exception as e:
            ok = False
            print(f"    drawing FAILED {type(e).__name__}: {e}")
    try:
        from winrt.windows.media.control import GlobalSystemMediaTransportControlsSessionManager as M

        async def count():
            return len((await M.request_async()).get_sessions())
        print(f"  winrt media sessions: {asyncio.run(count())}")
    except Exception as e:
        ok = False
        print(f"  winrt FAILED {type(e).__name__}: {e}")
    print("selftest", "ok" if ok else "FAILED")
    return 0 if ok else 1


MARKER = "omh-teams starter config"
BACKUP = "config.before-omh-teams.toml"
BESIDE = "config.omh-teams.toml"


def install_config(src, replace):
    """Writes the starter config.toml into %APPDATA%\\openmasterhub with this PC's icon paths.
    An existing config.toml that isn't ours is kept: the new one goes beside it, or with
    --replace it's backed up to BACKUP (once) and replaced. Exit code 0 installed, 2 written
    beside, 1 failed. Icons are copied by setup.cmd."""
    dest = os.path.join(os.environ["APPDATA"], "openmasterhub")
    os.makedirs(dest, exist_ok=True)
    icons = os.path.join(dest, "icons").replace("\\", "/")
    text = open(os.path.join(src, "config.toml"), encoding="utf-8").read().replace("@ICONS@", icons)
    target = os.path.join(dest, "config.toml")
    code = 0
    if os.path.exists(target):
        theirs = open(target, encoding="utf-8", errors="replace").read()
        if MARKER in theirs:
            pass  # ours from an earlier setup: update it
        elif replace:
            backup = os.path.join(dest, BACKUP)
            if not os.path.exists(backup):
                os.replace(target, backup)
                print(f"Your old config.toml is saved as {backup}")
        else:
            target, code = os.path.join(dest, BESIDE), 2
    tmp = target + ".tmp"
    with open(tmp, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    os.replace(tmp, target)
    print(f"Wrote {target}")
    agent_toml = os.path.join(dest, "agent.toml")
    if not os.path.exists(agent_toml):
        with open(agent_toml, "w", encoding="utf-8", newline="\n") as f, \
                open(os.path.join(src, "agent.toml"), encoding="utf-8") as g:
            f.write(g.read())
        print(f"Wrote {agent_toml}")
    hubd = os.path.join(os.environ.get("LOCALAPPDATA", ""), "OpenMasterHUB", "masterhubd.exe")
    if os.path.isfile(hubd):
        r = subprocess.run([hubd, "--config", target, "--check"], capture_output=True, text=True,
                           creationflags=subprocess.CREATE_NO_WINDOW)
        print((r.stdout + r.stderr).strip())
        if r.returncode != 0:
            return 1
    else:
        print("OpenMasterHUB isn't installed for this user (no masterhubd.exe); config not checked")
    return code


def main():
    args = sys.argv[1:]
    if args[:1] == ["--install-config"] and len(args) >= 2:
        if sys.stdout is None:
            sys.stdout = sys.stderr = open(os.path.join(APP, "setup.log"), "a", encoding="utf-8")
        sys.exit(install_config(args[1], "--replace" in args[2:]))
    if args[:1] == ["--selftest"]:
        if sys.stdout is None:  # windowed exe: no console
            sys.stdout = sys.stderr = open(os.path.join(APP, "selftest.log"), "w", encoding="utf-8")
        sys.exit(selftest())
    if args and os.path.isfile(args[0]):  # a helper command, run as `python script args`
        sys.argv = args
        runpy.run_path(args[0], run_name="__main__")
        return
    agent = load(os.path.join(MODULES, "omh-agent"), "omh_agent_main")
    agent.main()


if __name__ == "__main__":
    main()
