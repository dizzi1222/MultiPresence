#!/usr/bin/env python3
"""Discord Rich Presence for Bloodborne on Linux (bbport), limited to detection.

The Windows build reads Bloodborne's values out of bbport's guest memory (`bb-probe.exe`).
None of that survives the move to Linux, so this edition keeps the narrowest scope that is
still useful: find the game from the menu entries that launch it, tell Discord which edition
is running and since when.

Scope:

- The menu entries listed in `desktop_files` are the only definition of the game. Their
  `Exec=` lines carry the edition (`BBPORT_EDITION`) and, optionally, the data folder
  (`BB_DATA_DIR`); nothing about your paths is hardcoded.
- The game is the `bb-probe` process, the same name bbport uses on Windows.
- No memory reading, no statistics, no other games, no launcher of its own.

Run `bloodborne_presence.py --check` to see what it detects without touching Discord.
"""

from __future__ import annotations

import json
import os
import re
import shlex
import socket
import struct
import sys
import time
from dataclasses import dataclass, field
from pathlib import Path

#Configuration
APP_NAME = "bloodborne-presence"
VERSION = "0.1.1"
CONFIG_PATH = Path(os.environ.get("XDG_CONFIG_HOME", "~/.config")).expanduser() / APP_NAME / "config.json"

# The two entries that launch Bloodborne here. Add more in config.json if you move them.
DEFAULT_DESKTOP_FILES = (
    "~/.local/share/applications/bloodborne-bbport.desktop",
    "~/.local/share/applications/bloodborne-oficial.desktop",
)

# Bloodborne's own Discord application (see MultiPresence/Config/Bloodborne.json).
DEFAULT_APP_ID = "1559032305669115985"
DEFAULT_LARGE_IMAGE = "https://cdn2.steamgriddb.com/grid/dee4ed4d1e8d368ec034d1800085cd6d.png"
DEFAULT_SMALL_IMAGE = "https://cdn2.steamgriddb.com/icon/a512a13cba4f6c460635abf0b029fd63.png"

# bbport names the game process bb-probe on every platform; the launcher is a Python script.
GAME_PROCESS = "bb-probe"
LAUNCHER_HINTS = ("bbport_launcher.py",)
GAME_EDITION = "atlas"  # what the launcher picks when BBPORT_EDITION is not set

DEFAULT_CONFIG = {
    "app_id": DEFAULT_APP_ID,
    "desktop_files": list(DEFAULT_DESKTOP_FILES),
    "poll_seconds": 4,
    "details": "Bloodborne",
    "large_image": DEFAULT_LARGE_IMAGE,
    "small_image": DEFAULT_SMALL_IMAGE,
    "large_text": "Bloodborne",
    "small_text": "Bloodborne",
    "edition_labels": {"atlas": "Hunter's Atlas", "oficial": "Official"},
}

VERBOSE = False


def log(message: str) -> None:
    """Prints only when it matters: a terminal, --verbose, or an error."""
    if VERBOSE or sys.stderr.isatty():
        print(f"{APP_NAME}: {message}", file=sys.stderr, flush=True)


def expand(text: str) -> str:
    """Expands ~ and $VARS the way a shell would, and drops the quotes a .desktop uses."""
    text = text.strip()
    if len(text) >= 2 and text[0] == text[-1] and text[0] in "\"'":
        text = text[1:-1]
    return os.path.expanduser(os.path.expandvars(text))


#Desktop entries
@dataclass(frozen=True)
class Entry:
    """One menu entry: what it names, how it starts the game and which edition it opens."""

    path: str
    name: str
    exec_line: str
    argv: tuple[str, ...]
    env: dict[str, str]
    edition: str
    data_dir: str = ""
    appimage: str = ""


def split_exec(exec_line: str) -> tuple[dict[str, str], list[str]]:
    """Splits an `Exec=` line into its `env VAR=value` overrides and its command."""
    try:
        tokens = shlex.split(exec_line)
    except ValueError:
        tokens = exec_line.split()
    env: dict[str, str] = {}
    if tokens and os.path.basename(tokens[0]) == "env":
        tokens = tokens[1:]
        while tokens and re.match(r"^[A-Za-z_][A-Za-z0-9_]*=", tokens[0]):
            key, _, value = tokens.pop(0).partition("=")
            env[key] = value
    return env, tokens


def parse_desktop(path: str | Path) -> Entry | None:
    """Reads a .desktop file. Returns None when it is missing or names no command."""
    try:
        text = Path(expand(str(path))).read_text(encoding="utf-8", errors="replace")
    except OSError:
        return None
    values: dict[str, str] = {}
    in_entry = False
    for raw in text.splitlines():
        line = raw.strip()
        if line.startswith("["):
            in_entry = line == "[Desktop Entry]"
            continue
        if not in_entry or line.startswith("#") or "=" not in line:
            continue
        key, _, value = line.partition("=")
        values.setdefault(key.strip(), value.strip())
    exec_line = values.get("Exec", "")
    if not exec_line:
        return None
    env, argv = split_exec(exec_line)
    if not argv:
        return None
    data_dir = expand(env["BB_DATA_DIR"]) if env.get("BB_DATA_DIR") else ""
    appimage = next((token for token in argv if token.lower().endswith((".appimage", ".appimage.exe"))), "")
    return Entry(
        path=str(path),
        name=values.get("Name", os.path.basename(str(path))),
        exec_line=exec_line,
        argv=tuple(expand(token) for token in argv),
        env={key: expand(value) for key, value in env.items()},
        edition=env.get("BBPORT_EDITION") or GAME_EDITION,
        data_dir=data_dir,
        appimage=appimage,
    )


def load_entries(paths: list[str]) -> list[Entry]:
    """Every entry that exists and points at a command, in config order."""
    return [entry for entry in (parse_desktop(path) for path in paths) if entry]


#Processes
def _read(pid: int, name: str) -> bytes:
    try:
        return Path(f"/proc/{pid}/{name}").read_bytes()
    except OSError:
        return b""


def proc_cmdline(pid: int) -> list[str]:
    """argv of a process, empty when it is gone or belongs to another user."""
    return [part.decode("utf-8", "replace") for part in _read(pid, "cmdline").split(b"\0") if part]


def proc_comm(pid: int) -> str:
    return _read(pid, "comm").decode("utf-8", "replace").strip()


def proc_ppid(pid: int) -> int:
    for line in _read(pid, "status").decode("utf-8", "replace").splitlines():
        if line.startswith("PPid:"):
            try:
                return int(line.split()[1])
            except (IndexError, ValueError):
                return 0
    return 0


def proc_environ(pid: int) -> dict[str, str]:
    env: dict[str, str] = {}
    for part in _read(pid, "environ").split(b"\0"):
        key, sep, value = part.partition(b"=")
        if sep:
            env[key.decode("utf-8", "replace")] = value.decode("utf-8", "replace")
    return env


def signature(pid: int) -> dict[str, str]:
    """The bbport variables of a process, or of the nearest ancestor that still has them.

    The AppImage and the launcher pass BBPORT_EDITION and BB_DATA_DIR down, so the game's own
    environment normally answers; the walk covers hosts that exec through something else.
    """
    found: dict[str, str] = {}
    seen: set[int] = set()
    current = pid
    for _ in range(8):
        if current <= 1 or current in seen:
            break
        seen.add(current)
        env = proc_environ(current)
        for key in ("BBPORT_EDITION", "BB_DATA_DIR", "APPIMAGE"):
            if key not in found and env.get(key):
                found[key] = env[key]
        current = proc_ppid(current)
    return found


def edition_of(env: dict[str, str]) -> str:
    """Which edition runs: the variable first, then the data folder bbport was pointed at."""
    if env.get("BBPORT_EDITION"):
        return env["BBPORT_EDITION"]
    data = env.get("BB_DATA_DIR", "")
    if data and os.path.basename(os.path.normpath(data)) in ("bbport", "bbport-oficial"):
        return "oficial"
    return GAME_EDITION


@dataclass(frozen=True)
class Running:
    """A live process that belongs to the game or to its launcher."""

    pid: int
    role: str
    edition: str
    data_dir: str = ""


def looks_like_bloodborne(argv: list[str], env: dict[str, str]) -> bool:
    """Whether an AppImage belongs to the game and not, say, to this very app.

    The AppImage runtime can fork, so this app's own mount is not always one of its ancestors; the
    name check has to skip it explicitly.
    """
    if env.get("BB_DATA_DIR") or env.get("BBPORT_EDITION"):
        return True
    tokens = [token.lower() for token in argv]
    return any("bloodborne" in token and "presence" not in token for token in tokens)


def own_pids() -> set[int]:
    """This process and its ancestors, so the app never mistakes itself for the game."""
    pids: set[int] = set()
    current = os.getpid()
    for _ in range(8):
        if current <= 1 or current in pids:
            break
        pids.add(current)
        current = proc_ppid(current)
    return pids


def classify(pid: int) -> Running | None:
    """Game or launcher, with the edition taken from the process environment."""
    argv = proc_cmdline(pid)
    if not argv:
        return None
    comm = proc_comm(pid)
    command = " ".join(argv)
    if os.path.basename(argv[0]) == GAME_PROCESS or comm == GAME_PROCESS:
        role = "game"
    elif any(hint in command for hint in LAUNCHER_HINTS):
        role = "launcher"
    elif any(token.lower().endswith(".appimage") for token in argv) and looks_like_bloodborne(
        argv, signature(pid)
    ):
        role = "launcher"
    else:
        return None
    env = signature(pid)
    return Running(pid=pid, role=role, edition=edition_of(env), data_dir=env.get("BB_DATA_DIR", ""))


def find_running() -> Running | None:
    """The game if it is in play, otherwise its launcher, otherwise nothing."""
    game: Running | None = None
    launcher: Running | None = None
    try:
        pids = [int(name) for name in os.listdir("/proc") if name.isdigit()]
    except OSError:
        return None
    mine = own_pids()
    for pid in pids:
        if pid in mine:
            continue
        running = classify(pid)
        if running is None:
            continue
        if running.role == "game":
            game = game or running
        else:
            launcher = launcher or running
    return game or launcher


def match_entry(entries: list[Entry], running: Running) -> Entry | None:
    """The entry that started this process: by data folder if both name one, else by edition."""
    for entry in entries:
        if entry.data_dir and running.data_dir and os.path.normpath(entry.data_dir) == os.path.normpath(
            running.data_dir
        ):
            return entry
    for entry in entries:
        if entry.edition == running.edition:
            return entry
    return None


#Presence
@dataclass
class Presence:
    """Turns what is running into an activity, with the clock of the current session."""

    entries: list[Entry]
    config: dict
    started: dict[str, int] = field(default_factory=dict)

    def label(self, edition: str) -> str:
        labels = self.config.get("edition_labels") or {}
        return labels.get(edition) or edition.capitalize()

    def activity(self, running: Running | None) -> dict | None:
        if running is None:
            self.started.clear()
            return None
        entry = match_entry(self.entries, running)
        edition = entry.edition if entry else running.edition
        key = f"{running.role}:{edition}"
        self.started = {key: self.started.get(key, int(time.time()))}
        state = "In game" if running.role == "game" else "At the launcher"
        activity = {
            "details": self.config.get("details") or "Bloodborne",
            "state": f"{state} · {self.label(edition)}",
            "timestamps": {"start": self.started[key]},
            "instance": False,
        }
        assets = {
            "large_image": self.config.get("large_image", ""),
            "large_text": self.config.get("large_text", ""),
            "small_image": self.config.get("small_image", ""),
            "small_text": self.config.get("small_text", ""),
        }
        assets = {key: value for key, value in assets.items() if value}
        if assets:
            activity["assets"] = assets
        return activity


#Discord IPC
class Discord:
    """A small Discord IPC client: connect, set the activity, clear it, reconnect."""

    def __init__(self, client_id: str) -> None:
        self.client_id = client_id
        self.sock: socket.socket | None = None
        self.assets_rejected = False

    @staticmethod
    def pipes() -> list[str]:
        base = os.environ.get("XDG_RUNTIME_DIR") or f"/tmp"
        return [f"{base}/discord-ipc-{index}" for index in range(10)]

    def connect(self) -> bool:
        for path in self.pipes():
            if not os.path.exists(path):
                continue
            try:
                sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
                sock.settimeout(5)
                sock.connect(path)
            except OSError:
                continue
            self.sock = sock
            if self._handshake():
                log(f"connected to {path}")
                return True
            self.close()
        return False

    def close(self) -> None:
        if self.sock is not None:
            try:
                self.sock.close()
            except OSError:
                pass
        self.sock = None

    def _handshake(self) -> bool:
        if not self._send(0, {"v": 1, "client_id": self.client_id}):
            return False
        frame = self._receive()
        return bool(frame and frame.get("evt") == "READY")

    def _send(self, op: int, payload: dict) -> bool:
        if self.sock is None:
            return False
        data = json.dumps(payload).encode("utf-8")
        try:
            self.sock.sendall(struct.pack("<II", op, len(data)) + data)
            return True
        except OSError:
            return False

    def _receive(self) -> dict | None:
        if self.sock is None:
            return None
        try:
            header = self._recv_exact(8)
            if not header:
                return None
            _, length = struct.unpack("<II", header)
            body = self._recv_exact(length)
            return json.loads(body.decode("utf-8")) if body else None
        except (OSError, ValueError):
            return None

    def _recv_exact(self, size: int) -> bytes:
        assert self.sock is not None
        chunks = b""
        while len(chunks) < size:
            chunk = self.sock.recv(size - len(chunks))
            if not chunk:
                return b""
            chunks += chunk
        return chunks

    def set_activity(self, activity: dict) -> bool:
        """Publishes an activity. Retries without artwork if Discord rejects the URLs."""
        if self.sock is None and not self.connect():
            return False
        payload = activity
        if self.assets_rejected and "assets" in payload:
            payload = {key: value for key, value in payload.items() if key != "assets"}
        request = {
            "cmd": "SET_ACTIVITY",
            "args": {"pid": os.getpid(), "activity": payload},
            "nonce": os.urandom(16).hex(),
        }
        if not self._send(1, request):
            self.close()
            return False
        response = self._receive()
        if response and response.get("evt") == "ERROR":
            data = response.get("data") or {}
            code = data.get("code")
            message = data.get("message", "")
            if "assets" in payload and code in (4000, 4001, 4002, 4003, 4004):
                log(f"Discord rejected the artwork ({message}); sending text only")
                self.assets_rejected = True
                return self.set_activity(payload)
            log(f"Discord error {code}: {message}")
            return False
        return True

    def clear(self) -> bool:
        if self.sock is None:
            return True
        request = {
            "cmd": "SET_ACTIVITY",
            "args": {"pid": os.getpid(), "activity": None},
            "nonce": os.urandom(16).hex(),
        }
        sent = self._send(1, request)
        if sent:
            self._receive()
        return sent


#Configuration
def load_config() -> dict:
    """Reads config.json, creating it with the defaults on first run."""
    config = dict(DEFAULT_CONFIG)
    try:
        stored = json.loads(CONFIG_PATH.read_text(encoding="utf-8"))
    except FileNotFoundError:
        try:
            CONFIG_PATH.parent.mkdir(parents=True, exist_ok=True)
            CONFIG_PATH.write_text(json.dumps(DEFAULT_CONFIG, indent=4) + "\n", encoding="utf-8")
            log(f"created {CONFIG_PATH}")
        except OSError as error:
            log(f"cannot write {CONFIG_PATH}: {error}")
        stored = {}
    except (OSError, ValueError) as error:
        log(f"cannot read {CONFIG_PATH}: {error}")
        stored = {}
    if isinstance(stored, dict):
        config.update({key: value for key, value in stored.items() if value not in (None, "", [])})
    return config


#Entry points
def report(config: dict) -> int:
    """--check: what the entries say and what is running, without Discord."""
    entries = load_entries(config["desktop_files"])
    print(f"Desktop entries: {len(entries)}")
    for entry in entries:
        data = entry.data_dir or "-"
        print(f"  {entry.edition:8} {entry.name}")
        print(f"           exec={entry.exec_line}")
        print(f"           data={data}")
    missing = [path for path in config["desktop_files"] if not parse_desktop(path)]
    for path in missing:
        print(f"  missing: {path}")
    running = find_running()
    if running is None:
        print("Running: nothing")
    else:
        entry = match_entry(entries, running)
        print(
            f"Running: {running.role} pid={running.pid} edition={running.edition} "
            f"entry={entry.name if entry else '-'} data={running.data_dir or '-'}"
        )
    socket_path = next((path for path in Discord.pipes() if os.path.exists(path)), "")
    print(f"Discord: {socket_path or 'not running'}")
    return 0 if entries else 1


def autostart_path() -> Path:
    return Path(os.environ.get("XDG_CONFIG_HOME", "~/.config")).expanduser() / "autostart" / f"{APP_NAME}.desktop"


def menu_path() -> Path:
    return Path(os.environ.get("XDG_DATA_HOME", "~/.local/share")).expanduser() / "applications" / f"{APP_NAME}.desktop"


def icon_path() -> Path:
    data = Path(os.environ.get("XDG_DATA_HOME", "~/.local/share")).expanduser()
    return data / "icons" / "hicolor" / "256x256" / "apps" / f"{APP_NAME}.png"


def bundled_icon() -> Path:
    """The icon next to this script, or the one inside the AppImage."""
    appdir = os.environ.get("APPDIR", "")
    if appdir:
        candidate = Path(appdir) / f"{APP_NAME}.png"
        if candidate.exists():
            return candidate
    return Path(__file__).with_name(f"{APP_NAME}.png")


def desktop_entry(command: str, with_icon: str) -> str:
    """A menu entry, hidden from the autostart list, that opens the app."""
    lines = [
        "[Desktop Entry]",
        "Type=Application",
        "Name=Bloodborne Presence",
        "Comment=Discord Rich Presence for Bloodborne (bbport)",
        f"Exec={command}",
    ]
    if with_icon:
        lines.append(f"Icon={with_icon}")
    lines += [
        "Terminal=false",
        "Categories=Utility;Game;",
        "Keywords=Discord;Bloodborne;bbport;",
    ]
    return "\n".join(lines) + "\n"


def install() -> int:
    """--install: leaves the app in ~/.local/bin and starts it with the session."""
    source = os.environ.get("APPIMAGE", "")  # set by the AppImage runtime
    target = Path(os.environ.get("XDG_BIN_HOME", "~/.local/bin")).expanduser() / f"{APP_NAME}.AppImage"
    if source:
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(Path(source).read_bytes())
        target.chmod(0o755)
        command = str(target)
        print(f"Copied to {target}")
    else:
        command = f"{sys.executable} {Path(__file__).resolve()}"
    icon = icon_path()
    source_icon = bundled_icon()
    if source_icon.exists():
        icon.parent.mkdir(parents=True, exist_ok=True)
        icon.write_bytes(source_icon.read_bytes())
        print(f"Icon: {icon}")
    menu = menu_path()
    menu.parent.mkdir(parents=True, exist_ok=True)
    menu.write_text(desktop_entry(command, str(icon) if icon.exists() else ""), encoding="utf-8")
    print(f"Menu entry: {menu}")
    entry = autostart_path()
    entry.parent.mkdir(parents=True, exist_ok=True)
    entry.write_text(
        desktop_entry(command, str(icon) if icon.exists() else "") + "NoDisplay=true\n"
        "X-GNOME-Autostart-enabled=true\n",
        encoding="utf-8",
    )
    print(f"Autostart: {entry}")
    print("It is in the applications menu as \"Bloodborne Presence\". Start it now with:")
    print(f"  {command} &")
    return 0


def uninstall() -> int:
    """--uninstall: removes the autostart entry and the copy in ~/.local/bin."""
    for path in (autostart_path(), menu_path(), icon_path()):
        if path.exists():
            path.unlink()
            print(f"Removed {path}")
    target = Path(os.environ.get("XDG_BIN_HOME", "~/.local/bin")).expanduser() / f"{APP_NAME}.AppImage"
    if target.exists():
        target.unlink()
        print(f"Removed {target}")
    return 0


def run(config: dict) -> int:
    """The loop: detect, publish on change, reconnect when Discord restarts."""
    entries = load_entries(config["desktop_files"])
    if not entries:
        log("no desktop entry found; check desktop_files in " + str(CONFIG_PATH))
        return 1
    presence = Presence(entries=entries, config=config)
    discord = Discord(str(config["app_id"]))
    published: dict | None = None
    last_error = ""
    log(f"watching {len(entries)} entries; config {CONFIG_PATH}")
    while True:
        running = find_running()
        activity = presence.activity(running)
        if activity != published:
            if activity is None:
                discord.clear()
                log("cleared: Bloodborne is not running")
            elif discord.set_activity(activity):
                log(f"published: {activity['state']}")
            else:
                last_error = "Discord is not reachable; will retry"
                log(last_error)
                activity = None  # retry on the next round
            published = activity if activity is not None else None
            if activity is None and running is not None:
                discord.close()
        time.sleep(float(config.get("poll_seconds", 4)))


def main(argv: list[str]) -> int:
    global VERBOSE
    if sys.version_info < (3, 8):
        print(f"{APP_NAME}: Python 3.8 or newer is required", file=sys.stderr)
        return 2
    VERBOSE = "--verbose" in argv or "-v" in argv
    if "--version" in argv:
        print(f"{APP_NAME} {VERSION}")
        return 0
    config = load_config()
    if "--check" in argv:
        return report(config)
    if "--install" in argv:
        return install()
    if "--uninstall" in argv:
        return uninstall()
    try:
        return run(config)
    except KeyboardInterrupt:
        return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
