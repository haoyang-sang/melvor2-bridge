"""Plan files: reading the YAML, and the way from a file through the command line to the plan engine."""
import contextlib
import io
import json
import os
import sys
import tempfile
import textwrap
import unittest
from unittest import mock

from melvor2 import BridgeError, cli, mcp, plans
from melvor2.commands import COMMANDS, run
from tests.host import HAVE_DOTNET, Host
from tests.test_client import Fake

GOOD = textwrap.dedent("""\
    # Oak first, then sell it
    character: Hero
    goal: Woodcutting 30
    repeat: forever
    safety:
      min_health: 50
    steps:
      - do: Woodcutting/Oak
        for: 2h
        until:
          level: {Woodcutting: 30}
          have: {Oak Logs: 2000}
      - run: sell
        with: {item: Oak Logs, quantity: all}
      - run: prayer
        with: {id: Thick_Skin, enabled: yes}
        if_fails: skip
    """)


class FileCase(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        self.addCleanup(self.folder.cleanup)

    def file(self, text, name="plan.yaml"):
        path = os.path.join(self.folder.name, name)
        with open(path, "wb") as f:
            f.write(text if isinstance(text, bytes) else text.encode())
        return path

    def refused(self, text):
        """The error a plan file is refused with."""
        with self.assertRaises(BridgeError) as e:
            plans.load(self.file(text))
        self.assertEqual(e.exception.code, "invalid_plan")
        return str(e.exception)


class LoadTest(FileCase):
    def test_a_plan_file_becomes_plain_data_and_keeps_its_text(self):
        data, text, path = plans.load(self.file(GOOD))
        self.assertEqual(data, {
            "character": "Hero", "goal": "Woodcutting 30", "repeat": "forever", "safety": {"min_health": 50},
            "steps": [
                {"do": "Woodcutting/Oak", "for": "2h", "until": {"level": {"Woodcutting": 30}, "have": {"Oak Logs": 2000}}},
                {"run": "sell", "with": {"item": "Oak Logs", "quantity": "all"}},
                {"run": "prayer", "with": {"id": "Thick_Skin", "enabled": True}, "if_fails": "skip"},
            ]})
        self.assertEqual(text, GOOD)
        self.assertEqual(path, os.path.join(self.folder.name, "plan.yaml"))

    def test_a_key_given_twice_is_refused(self):
        """YAML would quietly keep the last one: a step meant for 1h would run for 9h."""
        why = self.refused("steps:\n  - do: Woodcutting/Oak\n    for: 1h\n    for: 9h\n")
        self.assertIn("'for'", why)
        self.assertIn("line 4", why)

    def test_broken_yaml_says_where(self):
        self.assertIn("line 2", self.refused("character: Hero\n  goal: more to the right than it may be\n"))

    def test_a_date_stays_the_text_it_is(self):
        self.assertEqual(plans.load(self.file("character: Hero\ngoal: 2027-01-01\n"))[0]["goal"], "2027-01-01")

    def test_a_value_the_mod_could_not_be_sent_is_refused(self):
        self.assertIn("repeat", self.refused("character: Hero\nrepeat: .inf\n"))
        self.assertIn("steps[0].name", self.refused("steps:\n  - {do: Woodcutting/Oak, for: 1h, name: !!binary aGk=}\n"))

    def test_a_key_that_yaml_reads_as_something_else_is_refused(self):
        why = self.refused("steps:\n  - do: Woodcutting/Oak\n    for: 1h\n    until:\n      have: {yes: 5}\n")
        self.assertIn("line 5", why)

    def test_references_inside_the_file_are_refused(self):
        self.refused("steps:\n  - &chop {do: Woodcutting/Oak, for: 1h}\n  - *chop\n")

    def test_a_file_must_hold_a_mapping(self):
        for text in ("", "- do: Woodcutting/Oak\n", "just words\n"):
            with self.subTest(text):
                self.refused(text)

    def test_a_file_over_the_size_limit_is_refused(self):
        self.refused(GOOD + "#" * 64 * 1024)

    def test_a_file_that_is_not_text_is_refused(self):
        self.refused(b"character: \xff\xfe\n")

    def test_a_byte_order_mark_is_no_problem(self):
        data, text, _ = plans.load(self.file(b"\xef\xbb\xbf" + GOOD.encode()))
        self.assertEqual((data["character"], text), ("Hero", GOOD))

    def test_a_missing_file_is_named(self):
        gone = os.path.join(self.folder.name, "nowhere.yaml")
        with self.assertRaises(BridgeError) as e:
            plans.load(gone)
        self.assertEqual(e.exception.code, "not_found")
        self.assertIn(gone, str(e.exception))

    def test_a_bare_name_is_also_looked_up_in_the_plans_folder(self):
        self.file(GOOD, "woodcutting.yaml")
        with mock.patch.object(plans, "FOLDER", self.folder.name):
            self.assertEqual(plans.load("woodcutting.yaml")[2], os.path.join(self.folder.name, "woodcutting.yaml"))


class WiringTest(FileCase):
    def cli(self, *argv, fake=None):
        fake = fake or Fake()
        out, err = io.StringIO(), io.StringIO()
        with mock.patch.object(cli, "Client", lambda: fake), contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = cli.main(list(argv))
        return code, fake.calls, out.getvalue() + err.getvalue()

    def test_apply_sends_the_plan_its_text_and_where_it_came_from(self):
        path, fake = self.file(GOOD), Fake()
        run(fake, "plan_apply", {"file": path, "restart": True})
        (name, sent), = fake.calls
        self.assertEqual(name, "plan_apply")
        self.assertEqual((sent["plan"]["character"], sent["source"], sent["file"], sent["restart"]), ("Hero", GOOD, path, True))

    def test_plan_commands_read_as_two_words_on_the_command_line(self):
        path = self.file(GOOD)
        self.assertEqual(self.cli("plan", "apply", path, "--paused")[1][0][1]["paused"], True)
        self.assertEqual(self.cli("plan", "status")[1], [("plan_status", {})])
        self.assertEqual(self.cli("plan", "log", "--limit", "5")[1], [("plan_log", {"limit": 5})])

    def test_plan_alone_lists_what_can_follow(self):
        code, calls, said = self.cli("plan")
        self.assertEqual((code, calls), (2, []))
        for word in ("check", "apply", "status", "pause", "resume", "skip", "clear", "log", "show"):
            self.assertIn("plan " + word, said)

    def test_a_bad_file_is_an_answer_and_not_a_crash(self):
        code, calls, said = self.cli("plan", "check", self.file("steps: ["))
        self.assertEqual((code, calls), (1, []))
        self.assertEqual(json.loads(said)["error"], "invalid_plan")

    def test_only_plan_files_need_the_yaml_library(self):
        path, fake = self.file(GOOD), Fake()
        with mock.patch.dict(sys.modules, {"yaml": None}):
            run(fake, "status", {})
            with self.assertRaises(BridgeError) as e:
                run(fake, "plan_check", {"file": path})
        self.assertIn("PyYAML", str(e.exception))
        self.assertEqual(fake.calls, [("status", {})])

    def ask(self, method, params=None, client=None):
        return mcp.handle(client or Fake(), {"jsonrpc": "2.0", "id": 1, "method": method, "params": params})["result"]

    def test_an_agent_is_told_to_work_through_the_plan_file(self):
        told = self.ask("initialize", {"protocolVersion": "2025-06-18"})["instructions"]
        for tool in ("plan_check", "plan_apply", "plan_status"):
            self.assertIn(tool, told)
            self.assertIn(tool, COMMANDS)

    def test_an_agent_is_told_where_plans_are_kept_and_how_they_are_written(self):
        """An agent that is pointed at a file that is not there has nothing to work from."""
        told = self.ask("initialize", {"protocolVersion": "2025-06-18"})["instructions"]
        guide = os.path.join(os.path.dirname(plans.FOLDER), "docs", "plan-format.md")
        self.assertTrue(os.path.isfile(guide))
        self.assertIn(guide, told)
        self.assertIn(plans.FOLDER, told)

    def test_an_agent_without_the_project_folder_is_not_sent_to_it(self):
        with mock.patch.object(plans, "FOLDER", os.path.join(self.folder.name, "nowhere", "plans")):
            told = self.ask("initialize", {"protocolVersion": "2025-06-18"})["instructions"]
        self.assertNotIn("nowhere", told)
        self.assertIn("plan_apply", told)

    def test_an_agent_applies_a_plan_by_its_path(self):
        path, fake = self.file(GOOD), Fake()
        self.assertNotIn("isError", self.ask("tools/call", {"name": "plan_apply", "arguments": {"file": path}}, fake))
        self.assertEqual(fake.calls[0][1]["source"], GOOD)
        answer = self.ask("tools/call", {"name": "plan_check", "arguments": {"file": path + ".gone"}}, fake)
        self.assertTrue(answer["isError"])
        self.assertEqual(len(fake.calls), 1)

    def test_starting_by_hand_is_marked_as_the_exception(self):
        tools = {t["name"]: t for t in self.ask("tools/list")["tools"]}
        self.assertIn("plan", tools["start"]["description"])
        self.assertIn("plan", tools["stop"]["description"])
        self.assertTrue(tools["plan_apply"]["annotations"]["destructiveHint"])
        self.assertTrue(tools["plan_status"]["annotations"]["readOnlyHint"])


@unittest.skipUnless(HAVE_DOTNET, "needs the .NET SDK")
class EndToEndTest(FileCase):
    """From a YAML file to the plan engine, with the scripted game."""

    def setUp(self):
        super().setUp()
        self.host = Host()
        self.addCleanup(self.host.close)
        self.client = self.host.client

    PLAN = "character: Hero\nsteps:\n  - {do: Woodcutting/Oak, for: 1m}\n  - {do: Fishing/Shrimp, for: 1m}\n"

    def test_a_file_is_applied_and_followed(self):
        path = self.file(self.PLAN)
        self.assertEqual(run(self.client, "plan_apply", {"file": path})["state"], "running")
        self.client.call("advance", seconds=1)
        self.assertEqual(self.client.call("calls"), ["start Woodcutting/Oak"])
        shown = run(self.client, "plan_show", {})
        self.assertEqual((shown["source"], shown["file"]), (self.PLAN, path))

    def test_every_mistake_in_a_file_is_named(self):
        path = self.file("character: Hero\nsteps:\n  - {do: Woodcutting/Oka, for: 1m}\n  - {do: Fishing/Shrimp, for: soon}\n"
                         "  - {do: Mining/Copper, for: 1:30, until: {have: {Copper Ore: 99999999999999999999999}}}\n")
        with self.assertRaises(BridgeError) as e:
            run(self.client, "plan_check", {"file": path})
        self.assertEqual(e.exception.code, "invalid_plan")
        for place in ("steps[0].do", "steps[1].for", "steps[2].for", "steps[2].until.have.Copper Ore"):
            self.assertIn(place, str(e.exception))

    def test_words_numbers_and_yes_no_arrive_as_meant(self):
        path = self.file("character: Hero\nsteps:\n  - {run: sell, with: {item: Oak Logs, quantity: all}}\n"
                         "  - {run: sell, with: {item: Oak Logs, quantity: 5}}\n  - {run: prayer, with: {id: Thick_Skin, enabled: yes}}\n")
        run(self.client, "plan_apply", {"file": path})
        self.client.call("advance", seconds=3)
        self.assertEqual(self.client.call("calls"), ['run sell {"item":"Oak Logs","quantity":"all"}',
                                                     'run sell {"item":"Oak Logs","quantity":5}', 'run prayer {"id":"Thick_Skin","enabled":true}'])

    def largest(self):
        """A plan file of the largest size allowed, with as many steps as allowed."""
        steps = "".join(f"  - {{do: Woodcutting/Oak, for: 1m, name: 'step {n} {'x' * 50}'}}\n" for n in range(200))
        text = "character: Hero\nsteps:\n" + steps
        return text + "#" * (plans.MAX_BYTES - len(text) - 1) + "\n"

    def test_the_largest_plan_file_fits(self):
        text = self.largest()
        self.assertEqual(len(text), plans.MAX_BYTES)
        run(self.client, "plan_apply", {"file": self.file(text)})
        self.assertEqual(run(self.client, "plan_show", {})["source"], text)


if __name__ == "__main__":
    unittest.main()
