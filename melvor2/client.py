"""Talks to the mod's localhost API. Standard library only."""
import glob
import json
import os
import subprocess
import time
import urllib.error
import urllib.request

WINDOWS_CURL = "/mnt/c/Windows/System32/curl.exe"
TIMEOUT = 20
MAX_REQUEST = 1024 * 1024  # the mod reads no more


class BridgeError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


def find_connection_file():
    """The file the mod writes on every game start: port and token."""
    if path := os.environ.get("MELVOR_BRIDGE_CONNECTION"):
        return path
    if appdata := os.environ.get("APPDATA"):
        return os.path.join(appdata, "MelvorBridge", "connection.json")
    found = glob.glob("/mnt/c/Users/*/AppData/Roaming/MelvorBridge/connection.json")
    if found:
        return max(found, key=os.path.getmtime)
    raise BridgeError("not_connected", "MelvorBridge has never run here. Install the mod and start the game.")


def _curl_quote(text):
    return '"' + text.replace("\\", "\\\\").replace('"', '\\"') + '"'


class Client:
    def __init__(self, connection_file=None):
        self._file = connection_file

    def call(self, cmd, **args):
        """Run one command. Never retried: a command that changes the game must not run twice."""
        path = self._file or find_connection_file()
        try:
            with open(path, encoding="utf-8") as f:
                info = json.load(f)
            url, token = f"http://127.0.0.1:{int(info['port'])}/call", info["token"]
        except (OSError, ValueError, KeyError) as e:
            raise BridgeError("not_connected", f"Cannot read {path}: {e}") from e
        body = json.dumps({"cmd": cmd, "args": {k: v for k, v in args.items() if v is not None}})
        if len(body) > MAX_REQUEST:
            raise BridgeError("too_large", f"The request is larger than {MAX_REQUEST // 1024} KB")
        # WSL2 cannot reach the Windows localhost, but Windows' own curl can.
        raw = self._curl(url, token, body) if path.startswith("/mnt/") else self._http(url, token, body)
        try:
            reply = json.loads(raw)
        except ValueError as e:
            raise BridgeError("bad_reply", f"Unexpected reply: {raw[:200]!r}") from e
        if reply.get("ok"):
            return reply["data"]
        error = reply.get("error") or {}
        raise BridgeError(error.get("code", "internal"), error.get("message", "Unknown error"))

    @staticmethod
    def _http(url, token, body):
        request = urllib.request.Request(
            url, body.encode(), {"Authorization": f"Bearer {token}", "Content-Type": "application/json"})
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        try:
            with opener.open(request, timeout=TIMEOUT) as response:
                return response.read()
        except urllib.error.HTTPError as e:
            return e.read()
        except OSError as e:
            raise BridgeError("not_connected", f"The game is not answering ({e}). Is it running with the mod?") from e

    @staticmethod
    def _curl(url, token, body):
        # Request details go through stdin: command-line arguments are visible to other programs.
        config = "\n".join([
            f"url = {_curl_quote(url)}", 'noproxy = "*"', "silent", "show-error", f"max-time = {TIMEOUT}",
            f"header = {_curl_quote('Authorization: Bearer ' + token)}", 'header = "Content-Type: application/json"',
            f"data-raw = {_curl_quote(body)}",
        ])
        try:
            done = subprocess.run([WINDOWS_CURL, "-q", "-K", "-"], input=config.encode(), capture_output=True,
                                  timeout=TIMEOUT + 10, cwd="/mnt/c")
        except (OSError, subprocess.TimeoutExpired) as e:
            raise BridgeError("not_connected", f"Windows curl failed: {e}") from e
        if done.returncode:
            why = done.stderr.decode(errors="replace").strip()
            raise BridgeError("not_connected", f"The game is not answering ({why}). Is it running with the mod?")
        return done.stdout

    def wait(self, skill=None, level=None, item=None, quantity=None, hp_below=None, max_seconds=60, poll=2.0):
        """Watch until a goal is met, the running action changes or stops, or time is up. Changes nothing."""
        if (skill is None) != (level is None) or (item is None) != (quantity is None):
            raise BridgeError("bad_request", "Give skill with level, and item with quantity")
        end = time.monotonic() + max_seconds
        first = None
        while True:
            status = self.call("status")
            running = status["action"] or {}
            action = running.get("id") or running.get("name")
            first = first or (action,)
            reason = None
            if hp_below is not None and status["hp"]["percent"] < hp_below:
                reason = "hp_below"
            elif skill is not None:
                found = [s for s in self.call("skills") if s["skill"].lower() == skill.lower()]
                if not found:
                    raise BridgeError("not_found", f"Unknown skill '{skill}'")
                reason = "level_reached" if found[0]["level"] >= level else None
            if reason is None and item is not None and self.call("item", item=item)["have"] >= quantity:
                reason = "quantity_reached"
            if reason is None and action != first[0]:
                reason = "action_changed"
            if reason is None and action is None:
                reason = "nothing_running"
            if reason is None and time.monotonic() >= end:
                reason = "time_up"
            if reason:
                return {"reason": reason, "status": status}
            time.sleep(min(poll, max(0.05, end - time.monotonic())))
