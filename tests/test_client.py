"""CLI, MCP and wait logic. Needs nothing but Python."""
import contextlib
import io
import os
import re
import unittest
from unittest import mock

from melvor2 import BridgeError, Client, cli, mcp
from melvor2.commands import COMMANDS

MOD = os.path.join(os.path.dirname(__file__), "..", "mod", "Commands.cs")
PLAN_MOD = os.path.join(os.path.dirname(__file__), "..", "mod", "Plans", "PlanCommands.cs")


class Fake(Client):
    def __init__(self, replies=None):
        super().__init__("unused")
        self.calls, self.replies = [], replies or {}

    def call(self, cmd, **args):
        self.calls.append((cmd, args))
        reply = self.replies.get(cmd, {})
        if isinstance(reply, list):
            reply = reply.pop(0) if len(reply) > 1 else reply[0]
        if isinstance(reply, Exception):
            raise reply
        return reply


def status(action="Mining/Coal", hp=100):
    return {"action": action and {"id": action}, "hp": {"percent": hp}}


class CommandListTest(unittest.TestCase):
    def test_client_and_mod_know_the_same_commands(self):
        with open(MOD, encoding="utf-8") as f:
            switch = f.read().split("return name switch")[1].split("_ => throw")[0]
        with open(PLAN_MOD, encoding="utf-8") as f:
            plan = re.findall(r'case "(plan_\w+)":', f.read())
        self.assertEqual(len(plan), 9)
        self.assertEqual(set(re.findall(r'^\s+"(\w+)" =>', switch, re.M)) | set(plan), set(COMMANDS) - {"wait"})


class CliTest(unittest.TestCase):
    def run_cli(self, *argv, reply=None):
        fake = Fake({argv[0]: reply} if reply else None)
        out, err = io.StringIO(), io.StringIO()
        with mock.patch.object(cli, "Client", lambda: fake), contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = cli.main(list(argv))
        return code, fake.calls, err.getvalue()

    def test_arguments(self):
        self.assertEqual(self.run_cli("sell", "Normal Log", "all", "--dryRun")[1], [("sell", {"item": "Normal Log", "quantity": "all", "dryRun": True})])
        self.assertEqual(self.run_cli("guard", "40", "--eat", "false")[1], [("guard", {"minHpPercent": 40.0, "eat": False})])

    def test_failure_exit_code(self):
        code, _, err = self.run_cli("stop", reply=BridgeError("refused", "stunned"))
        self.assertEqual((code, "stunned" in err), (1, True))


class McpTest(unittest.TestCase):
    def ask(self, method, params=None, client=None):
        return mcp.handle(client or Fake(), {"jsonrpc": "2.0", "id": 1, "method": method, "params": params})

    def test_handshake_and_tools(self):
        self.assertEqual(self.ask("initialize", {"protocolVersion": "2025-03-26"})["result"]["protocolVersion"], "2025-03-26")
        self.assertEqual({t["name"] for t in self.ask("tools/list")["result"]["tools"]}, set(COMMANDS))
        self.assertIsNone(mcp.handle(Fake(), {"method": "notifications/initialized"}))
        self.assertEqual(self.ask("nope")["error"]["code"], -32601)

    def test_calls(self):
        fake = Fake()
        self.assertNotIn("isError", self.ask("tools/call", {"name": "start", "arguments": {"action": "Mining/Coal"}}, fake)["result"])
        self.assertEqual(fake.calls, [("start", {"action": "Mining/Coal"})])
        for bad in ({"name": "start"}, {"name": "stop", "arguments": {"x": 1}}, {"name": "zzz"}):
            self.assertTrue(self.ask("tools/call", bad)["result"]["isError"])


class WaitTest(unittest.TestCase):
    def wait(self, replies, **goal):
        return Fake(replies).wait(poll=0, **{"max_seconds": 5, **goal})["reason"]

    def test_reasons(self):
        self.assertEqual(self.wait({"status": [status(), status("Mining/Tin")]}), "action_changed")
        self.assertEqual(self.wait({"status": status(None)}), "nothing_running")
        self.assertEqual(self.wait({"status": [status(), status(hp=20)]}, hp_below=30), "hp_below")
        self.assertEqual(self.wait({"status": status(), "skills": [[{"skill": "Mining", "level": 5}]]}, skill="mining", level=5), "level_reached")
        self.assertEqual(self.wait({"status": status(), "item": [{"have": 1}, {"have": 9}]}, item="Coal", quantity=9), "quantity_reached")
        self.assertEqual(self.wait({"status": status()}, max_seconds=0), "time_up")

    def test_half_a_goal(self):
        with self.assertRaises(BridgeError):
            self.wait({}, skill="Mining")


if __name__ == "__main__":
    unittest.main()
