"""What differs between platforms for the omh-* helpers, in one place: folders, the hub
connection, the small platform commands (omh-web, omh-focus, ...) and image encoding.

Load it like omh_style (the helpers run with python -I, so no sibling imports):
    plat = load_platform()   # see omh-teams-watch

Folders:
  CONFIG_DIR  ~/.config/openmasterhub on Linux and macOS; %APPDATA%\\openmasterhub on Windows,
              where masterhubd keeps config.toml. agent.toml goes here too.
  RUNTIME     $XDG_RUNTIME_DIR (else /tmp); %LOCALAPPDATA%\\openmasterhub\\run on Windows.

The hub: masterhubd listens on $XDG_RUNTIME_DIR/openmasterhub.sock (Linux), or on the named
pipe \\\\.\\pipe\\openmasterhub-<user> (Windows). hub_connect() returns a connected socket in
both cases, so select(), makefile() and timeouts work the same. On Windows the socket is one
end of a socketpair, and two threads copy bytes between its other end and the pipe: masterhubd
writes each response before it reads the next request, so a client must always be reading.
"""
import base64
import io
import os
import shutil
import socket
import sys
import threading

WINDOWS = sys.platform == "win32"
HERE = os.path.dirname(os.path.realpath(__file__))
ROOT = os.path.dirname(HERE)
OS_NAME = "windows" if WINDOWS else "mac" if sys.platform == "darwin" else "linux"

if WINDOWS:
    CONFIG_DIR = os.path.join(os.environ["APPDATA"], "openmasterhub")
    RUNTIME = os.path.join(os.environ["LOCALAPPDATA"], "openmasterhub", "run")
    # OMH_MASTERHUBD: another masterhubd.exe (tests point it at a stand-in).
    MASTERHUBD = os.environ.get("OMH_MASTERHUBD") or os.path.join(os.environ["LOCALAPPDATA"], "OpenMasterHUB", "masterhubd.exe")
    os.makedirs(RUNTIME, exist_ok=True)
else:
    CONFIG_DIR = os.path.expanduser("~/.config/openmasterhub")
    RUNTIME = os.environ.get("XDG_RUNTIME_DIR", "/tmp")
    MASTERHUBD = next((p for p in (os.path.expanduser("~/.cargo/bin/masterhubd"), shutil.which("masterhubd"),
                                   "/usr/bin/masterhubd") if p and os.path.exists(p)), "masterhubd")

os.makedirs(os.path.expanduser("~/.cache"), exist_ok=True)  # the helpers' small state files (Windows has none)

HUB_CONFIG = os.path.join(CONFIG_DIR, "config.toml")
ICONS = os.path.join(CONFIG_DIR, "icons")
# omh-winaudio (Windows audio and the Teams desktop app), on this PC; OMH_WINAUDIO_PORT moves it.
WIN_AUDIO = ("127.0.0.1", int(os.environ.get("OMH_WINAUDIO_PORT") or 47811))


def config_path(name):
    """A file next to config.toml, such as agent.toml."""
    return os.path.join(CONFIG_DIR, name)


# ── platform commands ──
# Installed on Linux, every script sits in ~/.local/bin; in a checkout they are in core/ and
# platform/<os>/. On Windows a script runs through this Python (pythonw when that's us).
SEARCH = [HERE, os.path.join(ROOT, "core"), os.path.join(ROOT, "platform", OS_NAME), os.path.expanduser("~/.local/bin")]


def tool(name):
    """argv prefix that runs the helper command `name` (omh-web, omh-focus, ...), or None when
    this platform has none yet."""
    path = next((os.path.join(d, name) for d in SEARCH if os.path.isfile(os.path.join(d, name))), None)
    if path is None:
        return None
    return [sys.executable, path] if WINDOWS else [path]


def spawn(name, *args, wait=False, **kw):
    """Run a helper command in the background (or wait for it); a no-op returning None when
    this platform has no such command."""
    import subprocess
    argv = tool(name)
    if argv is None:
        print(f"{name}: not available on {OS_NAME} yet", file=sys.stderr, flush=True)
        return None
    kw.setdefault("stdout", subprocess.DEVNULL)
    kw.setdefault("stderr", subprocess.DEVNULL)
    if WINDOWS:
        kw.setdefault("creationflags", subprocess.CREATE_NO_WINDOW)
    if wait:
        return subprocess.run(argv + list(args), **kw)
    if not WINDOWS:
        kw.setdefault("start_new_session", True)
    return subprocess.Popen(argv + list(args), **kw)


def copy_text(text):
    """Put text on the clipboard (xclip on Linux, clip on Windows)."""
    import subprocess
    if WINDOWS:
        subprocess.run(["clip"], input=text.encode("utf-16-le"), check=False, creationflags=subprocess.CREATE_NO_WINDOW)
    else:
        subprocess.run(["xclip", "-selection", "clipboard"], input=text.encode(), check=False)


def ctl_profile(name, wait=False):
    """masterhubd ctl profile <name>."""
    import subprocess
    kw = {"stdout": subprocess.DEVNULL, "stderr": subprocess.DEVNULL}
    if WINDOWS:
        kw["creationflags"] = subprocess.CREATE_NO_WINDOW
    argv = [MASTERHUBD, "ctl", "profile", name]
    return subprocess.run(argv, **kw) if wait else subprocess.Popen(argv, **kw)


# ── hub connection ──
def hub_connect():
    """A socket connected to masterhubd."""
    if not WINDOWS:
        s = socket.socket(socket.AF_UNIX)
        try:
            s.connect(os.path.join(RUNTIME, "openmasterhub.sock"))
        except OSError:
            s.close()
            raise
        return s
    # OMH_HUB_PIPE: another pipe name (tests point it at a stand-in hub).
    return _pipe_socket(os.environ.get("OMH_HUB_PIPE") or r"\\.\pipe\openmasterhub-" + "".join(
        c for c in os.environ.get("USERNAME", "user") if c.isascii() and (c.isalnum() or c == "-")))


def _pipe_socket(name):
    import ctypes
    from ctypes import wintypes

    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    k32.CreateFileW.restype = wintypes.HANDLE
    k32.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
                                wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
    k32.CreateEventW.restype = wintypes.HANDLE
    k32.CreateEventW.argtypes = [ctypes.c_void_p, wintypes.BOOL, wintypes.BOOL, wintypes.LPCWSTR]
    k32.ReadFile.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD, ctypes.c_void_p, ctypes.c_void_p]
    k32.WriteFile.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD, ctypes.c_void_p, ctypes.c_void_p]
    k32.GetOverlappedResult.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.POINTER(wintypes.DWORD), wintypes.BOOL]
    k32.CancelIoEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p]
    k32.CloseHandle.argtypes = [wintypes.HANDLE]

    class OVERLAPPED(ctypes.Structure):
        _fields_ = [("Internal", ctypes.c_size_t), ("InternalHigh", ctypes.c_size_t),
                    ("Offset", wintypes.DWORD), ("OffsetHigh", wintypes.DWORD), ("hEvent", wintypes.HANDLE)]

    GENERIC_RW, OPEN_EXISTING, FILE_FLAG_OVERLAPPED = 0xC0000000, 3, 0x40000000
    ERROR_IO_PENDING = 997
    INVALID = wintypes.HANDLE(-1).value
    h = k32.CreateFileW(name, GENERIC_RW, 0, None, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, None)
    if h == INVALID or h is None:
        raise ConnectionRefusedError(f"masterhubd isn't running (pipe {name}: error {ctypes.get_last_error()})")

    def io(fn, buf, n):
        """One overlapped ReadFile/WriteFile, waited for; bytes moved (0: the pipe closed)."""
        ov = OVERLAPPED()
        ov.hEvent = k32.CreateEventW(None, True, False, None)
        try:
            done = wintypes.DWORD()
            if not fn(h, buf, n, None, ctypes.byref(ov)) and ctypes.get_last_error() != ERROR_IO_PENDING:
                return 0
            if not k32.GetOverlappedResult(h, ctypes.byref(ov), ctypes.byref(done), True):
                return 0
            return done.value
        finally:
            k32.CloseHandle(ov.hEvent)

    ours, theirs = socket.socketpair()
    closed = threading.Event()

    def close():
        if not closed.is_set():
            closed.set()
            k32.CancelIoEx(h, None)
            for s in (theirs,):
                try:
                    s.shutdown(socket.SHUT_RDWR)
                except OSError:
                    pass
            k32.CloseHandle(h)
            theirs.close()

    def pipe_to_socket():
        buf = ctypes.create_string_buffer(1 << 16)
        try:
            while not closed.is_set():
                n = io(k32.ReadFile, buf, len(buf))
                if not n:
                    break
                theirs.sendall(buf.raw[:n])
        except OSError:
            pass
        close()

    def socket_to_pipe():
        try:
            while not closed.is_set():
                data = theirs.recv(1 << 16)
                if not data:
                    break
                while data:
                    n = io(k32.WriteFile, data, len(data))
                    if not n:
                        raise OSError("pipe closed")
                    data = data[n:]
        except OSError:
            pass
        close()

    for fn in (pipe_to_socket, socket_to_pipe):
        threading.Thread(target=fn, name=threading.current_thread().name, daemon=True).start()
    return ours


# ── omh-tabs (the Chrome extension's native host, one per Chrome profile) ──
TABS_DIR = os.path.join(RUNTIME, "omh-tabs")


def tabs_endpoints():
    """The running omh-tabs hosts: socket paths on Linux; on Windows, files with the loopback
    port and secret of each (Windows Python has no AF_UNIX)."""
    import glob
    return glob.glob(os.path.join(TABS_DIR, "*.json" if WINDOWS else "*.sock"))


def tabs_connect(endpoint, timeout):
    """A socket connected to one omh-tabs host, ready for a request line; raises OSError."""
    if not WINDOWS:
        s = socket.socket(socket.AF_UNIX)
        s.settimeout(timeout)
        try:
            s.connect(endpoint)
        except OSError:
            s.close()
            raise
        return s
    import json
    try:
        with open(endpoint) as f:
            info = json.load(f)
    except ValueError as e:
        raise OSError(f"{endpoint}: {e}")
    try:
        s = socket.create_connection(("127.0.0.1", info["port"]), timeout=timeout)
    except ConnectionRefusedError:
        try:
            os.unlink(endpoint)  # that host has gone
        except OSError:
            pass
        raise
    s.sendall((info["token"] + "\n").encode())
    return s


def foreground_exe():
    """Windows: the lower-case .exe name of the program in front (e.g. ms-teams.exe), or None."""
    if not WINDOWS:
        return None
    import ctypes
    from ctypes import wintypes
    u32, k32 = ctypes.windll.user32, ctypes.windll.kernel32
    u32.GetForegroundWindow.restype = wintypes.HWND
    k32.OpenProcess.restype = wintypes.HANDLE
    hwnd = u32.GetForegroundWindow()
    if not hwnd:
        return None
    pid = wintypes.DWORD()
    u32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
    h = k32.OpenProcess(0x1000, False, pid.value)  # PROCESS_QUERY_LIMITED_INFORMATION
    if not h:
        return None
    try:
        buf, n = ctypes.create_unicode_buffer(1024), wintypes.DWORD(1024)
        if not k32.QueryFullProcessImageNameW(wintypes.HANDLE(h), 0, buf, ctypes.byref(n)):
            return None
        return os.path.basename(buf.value).lower()
    finally:
        k32.CloseHandle(wintypes.HANDLE(h))


# ── wake-ups for select() ──
def wake_pair():
    """(read_end, write_fn): something select() can wait on, and a function that wakes it.
    os.pipe() on Linux; a socketpair on Windows, whose select() takes only sockets."""
    if WINDOWS:
        r, w = socket.socketpair()
        r.setblocking(False)
        return r, lambda: w.send(b"x")
    r, w = os.pipe()
    return r, lambda: os.write(w, b"x")


def drain(read_end):
    """Empty a wake_pair() read end."""
    try:
        if isinstance(read_end, socket.socket):
            read_end.recv(4096)
        else:
            os.read(read_end, 4096)
    except (BlockingIOError, OSError):
        pass


# ── images ──
def to_jpeg(surf, quality=90):
    """A cairo surface as base64 JPEG for a hub frame (GdkPixbuf on Linux, Pillow elsewhere)."""
    png = io.BytesIO()
    surf.write_to_png(png)
    try:
        import gi
        gi.require_version("GdkPixbuf", "2.0")
        from gi.repository import GdkPixbuf
        loader = GdkPixbuf.PixbufLoader.new_with_type("png")
        loader.write(png.getvalue())
        loader.close()
        _, data = loader.get_pixbuf().save_to_bufferv("jpeg", ["quality"], [str(quality)])
    except (ImportError, ValueError):
        from PIL import Image
        out = io.BytesIO()
        png.seek(0)
        Image.open(png).convert("RGB").save(out, "JPEG", quality=quality)
        data = out.getvalue()
    return base64.b64encode(data).decode()


def image_surface(path, size):
    """An image file scaled to fit size×size, as a cairo surface."""
    import cairo
    try:
        import gi
        gi.require_version("GdkPixbuf", "2.0")
        from gi.repository import GdkPixbuf
        pb = GdkPixbuf.Pixbuf.new_from_file_at_scale(path, size, size, True)
        png = pb.save_to_bufferv("png", [], [])[1]
    except (ImportError, ValueError):
        from PIL import Image
        img = Image.open(path).convert("RGBA")
        k = size / max(img.size)
        img = img.resize((max(1, round(img.width * k)), max(1, round(img.height * k))), Image.LANCZOS)
        out = io.BytesIO()
        img.save(out, "PNG")
        png = out.getvalue()
    return cairo.ImageSurface.create_from_png(io.BytesIO(png))
