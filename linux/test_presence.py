#!/usr/bin/env python3
"""Unit tests for the Linux edition, with a stand-in for Discord's socket.

They cover what the app has to get right without the game or Discord at hand: reading the
entries, choosing the edition, building the card, and the IPC frames themselves.
"""

from __future__ import annotations

import importlib.util
import json
import os
import socket
import struct
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path

MODULE = Path(__file__).with_name("bloodborne_presence.py")
spec = importlib.util.spec_from_file_location("bloodborne_presence", MODULE)
bp = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = bp
assert spec.loader is not None
spec.loader.exec_module(bp)

ENTRY_ATLAS = """[Desktop Entry]
Type=Application
Name=Bloodborne Atlas (bbport)
Exec=/home/diego/.local/bin/bloodborne
Icon=bloodborne-bbport
Categories=Game;
"""

ENTRY_OFFICIAL = """[Desktop Entry]
Type=Application
Name=Bloodborne (oficial, Seamless co-op)
Exec=env BBPORT_EDITION=oficial /home/diego/.local/bin/bloodborne
"""

ENTRY_DIRECT = """[Desktop Entry]
Type=Application
Name=Bloodborne · Hunter's Atlas
Exec=env BB_DATA_DIR="/home/diego/.local/share/bbport-atlas" "/home/diego/.local/share/bbport-atlas/app/Bloodborne-HuntersAtlas.AppImage"
NoDisplay=true
"""


class EntryTests(unittest.TestCase):
    """What a .desktop entry tells the app."""

    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)

    def write(self, name: str, text: str) -> Path:
        path = Path(self.tmp.name) / name
        path.write_text(text, encoding="utf-8")
        return path

    def test_wrapper_entry_defaults_to_atlas(self) -> None:
        entry = bp.parse_desktop(self.write("atlas.desktop", ENTRY_ATLAS))
        assert entry is not None
        self.assertEqual(entry.edition, "atlas")
        self.assertEqual(entry.argv[0], "/home/diego/.local/bin/bloodborne")
        self.assertEqual(entry.data_dir, "")

    def test_official_entry_reads_edition_from_env(self) -> None:
        entry = bp.parse_desktop(self.write("oficial.desktop", ENTRY_OFFICIAL))
        assert entry is not None
        self.assertEqual(entry.edition, "oficial")
        self.assertEqual(entry.argv, ("/home/diego/.local/bin/bloodborne",))

    def test_direct_appimage_entry_keeps_data_dir(self) -> None:
        entry = bp.parse_desktop(self.write("directo.desktop", ENTRY_DIRECT))
        assert entry is not None
        self.assertTrue(entry.data_dir.endswith("/bbport-atlas"))
        self.assertTrue(entry.appimage.endswith(".AppImage"))
        self.assertEqual(entry.argv[0], entry.appimage)

    def test_missing_entry_is_none(self) -> None:
        self.assertIsNone(bp.parse_desktop(Path(self.tmp.name) / "nada.desktop"))

    def test_match_prefers_the_data_folder_then_the_edition(self) -> None:
        entries = bp.load_entries(
            [
                self.write("atlas.desktop", ENTRY_ATLAS),
                self.write("directo.desktop", ENTRY_DIRECT),
                self.write("oficial.desktop", ENTRY_OFFICIAL),
            ]
        )
        self.assertEqual(len(entries), 3)
        with_data = bp.Running(pid=1, role="game", edition="atlas", data_dir="/home/diego/.local/share/bbport-atlas")
        self.assertIn("Hunter's Atlas", bp.match_entry(entries, with_data).name)
        without_data = bp.Running(pid=1, role="game", edition="oficial")
        self.assertEqual(bp.match_entry(entries, without_data).edition, "oficial")


class ProcessTests(unittest.TestCase):
    """Recognising the game without catching this app or an unrelated AppImage."""

    def test_appimage_belongs_to_the_game_by_name_or_by_env(self) -> None:
        self.assertTrue(bp.looks_like_bloodborne(["/home/diego/Descargas/Bloodborne-Linux-x86_64.appimage"], {}))
        self.assertTrue(bp.looks_like_bloodborne(["/opt/x.AppImage"], {"BB_DATA_DIR": "/home/diego/.local/share/bbport"}))
        self.assertFalse(bp.looks_like_bloodborne(["/home/diego/.local/bin/bloodborne-presence.AppImage"], {}))

    def test_own_processes_are_never_the_game(self) -> None:
        self.assertIn(os.getpid(), bp.own_pids())


class PresenceTests(unittest.TestCase):
    """The card itself: text, artwork and the clock."""

    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        path = Path(self.tmp.name) / "atlas.desktop"
        path.write_text(ENTRY_ATLAS, encoding="utf-8")
        self.presence = bp.Presence(entries=bp.load_entries([str(path)]), config=dict(bp.DEFAULT_CONFIG))

    def test_game_card(self) -> None:
        activity = self.presence.activity(bp.Running(pid=1, role="game", edition="atlas"))
        assert activity is not None
        self.assertEqual(activity["details"], "Bloodborne")
        self.assertEqual(activity["state"], "In game · Hunter's Atlas")
        self.assertIn("large_image", activity["assets"])

    def test_launcher_card(self) -> None:
        activity = self.presence.activity(bp.Running(pid=1, role="launcher", edition="oficial"))
        assert activity is not None
        self.assertEqual(activity["state"], "At the launcher · Official")

    def test_clock_survives_polls(self) -> None:
        running = bp.Running(pid=1, role="game", edition="atlas")
        first = self.presence.activity(running)
        time.sleep(1.1)
        second = self.presence.activity(running)
        assert first is not None and second is not None
        self.assertEqual(first["timestamps"]["start"], second["timestamps"]["start"])

    def test_leaving_the_game_clears(self) -> None:
        self.assertIsNotNone(self.presence.activity(bp.Running(pid=1, role="game", edition="atlas")))
        self.assertIsNone(self.presence.activity(None))


class FakeDiscord:
    """A Discord IPC endpoint: answers the handshake and records SET_ACTIVITY."""

    def __init__(self, runtime: Path, reject_assets: bool = False) -> None:
        self.path = runtime / "discord-ipc-0"
        self.reject_assets = reject_assets
        self.activities: list[dict | None] = []
        self.server = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        self.server.bind(str(self.path))
        self.server.listen(4)
        self.server.settimeout(5)
        self.thread = threading.Thread(target=self.serve, daemon=True)
        self.thread.start()

    def serve(self) -> None:
        try:
            connection, _ = self.server.accept()
        except OSError:
            return
        with connection:
            connection.settimeout(5)
            while True:
                frame = self.read(connection)
                if frame is None:
                    return
                op, payload = frame
                if op == 0:
                    self.write(connection, 1, {"cmd": "DISPATCH", "evt": "READY", "data": {}})
                    continue
                activity = payload.get("args", {}).get("activity")
                self.activities.append(activity)
                if self.reject_assets and activity and activity.get("assets"):
                    self.write(connection, 1, {"evt": "ERROR", "data": {"code": 4000, "message": "bad assets"}})
                else:
                    self.write(connection, 1, {"cmd": "SET_ACTIVITY", "data": None, "evt": None})

    @staticmethod
    def read(connection: socket.socket) -> tuple[int, dict] | None:
        header = b""
        while len(header) < 8:
            chunk = connection.recv(8 - len(header))
            if not chunk:
                return None
            header += chunk
        op, length = struct.unpack("<II", header)
        body = b""
        while len(body) < length:
            chunk = connection.recv(length - len(body))
            if not chunk:
                return None
            body += chunk
        return op, json.loads(body.decode("utf-8"))

    @staticmethod
    def write(connection: socket.socket, op: int, payload: dict) -> None:
        data = json.dumps(payload).encode("utf-8")
        connection.sendall(struct.pack("<II", op, len(data)) + data)

    def close(self) -> None:
        self.server.close()
        self.thread.join(timeout=2)


class DiscordTests(unittest.TestCase):
    """The frames Discord actually receives."""

    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.runtime = Path(self.tmp.name)
        self.saved = os.environ.get("XDG_RUNTIME_DIR")
        os.environ["XDG_RUNTIME_DIR"] = str(self.runtime)
        self.addCleanup(self.restore)
        self.activity = {"details": "Bloodborne", "state": "In game · Hunter's Atlas"}

    def restore(self) -> None:
        if self.saved is None:
            os.environ.pop("XDG_RUNTIME_DIR", None)
        else:
            os.environ["XDG_RUNTIME_DIR"] = self.saved

    def test_publishes_and_clears(self) -> None:
        fake = FakeDiscord(self.runtime)
        self.addCleanup(fake.close)
        client = bp.Discord(bp.DEFAULT_APP_ID)
        self.addCleanup(client.close)
        self.assertTrue(client.set_activity(self.activity))
        self.assertTrue(client.clear())
        self.assertEqual(fake.activities[0], self.activity)
        self.assertIsNone(fake.activities[1])

    def test_retries_without_artwork_when_rejected(self) -> None:
        fake = FakeDiscord(self.runtime, reject_assets=True)
        self.addCleanup(fake.close)
        client = bp.Discord(bp.DEFAULT_APP_ID)
        self.addCleanup(client.close)
        with_assets = dict(self.activity, assets={"large_image": "https://example.invalid/a.png"})
        self.assertTrue(client.set_activity(with_assets))
        self.assertIn("assets", fake.activities[0])
        self.assertNotIn("assets", fake.activities[1])
        self.assertTrue(client.assets_rejected)

    def test_no_discord_is_not_a_crash(self) -> None:
        self.assertFalse(bp.Discord(bp.DEFAULT_APP_ID).set_activity(self.activity))


if __name__ == "__main__":
    unittest.main(verbosity=2)
