"""The mod's real plan engine, run in TestHost against a scripted game whose clock the test moves.

The scripted game starts as character "Hero" with these actions: Woodcutting/Oak, Woodcutting/Magic (locked),
Fishing/Shrimp, Mining/Copper, Cooking/Shrimp (needs Raw Shrimp), Combat/Farm/Chicken (dangerous).
Needs the .NET 10 SDK, not the game.
"""
import copy
import json
import os
import unittest

from melvor2 import BridgeError
from tests.host import HAVE_DOTNET, Host

OAK = {"do": "Woodcutting/Oak", "for": "1m"}
SHRIMP = {"do": "Fishing/Shrimp", "for": "2m"}
SELL = {"run": "sell", "with": {"item": "Oak Logs", "quantity": "all"}}


def plan(*steps, **top):
    return {"character": "Hero", "steps": copy.deepcopy(list(steps)), **top}


@unittest.skipUnless(HAVE_DOTNET, "needs the .NET SDK")
class PlanCase(unittest.TestCase):
    def setUp(self):
        self.host = Host()
        self.addCleanup(lambda: self.host.close())
        self.call = self.host.client.call

    def check(self, plan):
        return self.call("plan_check", plan=plan)

    def apply(self, plan, **flags):
        return self.call("plan_apply", plan=plan, source="# the file as written\n", file="test.yaml", **flags)

    def advance(self, seconds, step=1):
        """Moves the game's clock, letting the plan engine look at the game every `step` seconds. Returns the status."""
        return self.call("advance", seconds=seconds, step=step)

    def calls(self):
        """What the plan engine asked of the game since the last time this was read."""
        return self.call("calls")

    def restart(self, **fake):
        """Closes the game and opens it again: a new process with the same files, and a game in the state given."""
        old = self.host
        old.stop()
        self.addCleanup(old.close)
        self.host = Host(old.state_dir)
        self.call = self.host.client.call
        if fake:
            self.call("fake", **fake)

    def problems(self, plan, command="plan_check"):
        """The places the mod found fault with, from a plan that must be refused."""
        with self.assertRaises(BridgeError) as e:
            self.call(command, plan=plan, source="text", file="test.yaml")
        self.assertEqual(e.exception.code, "invalid_plan")
        lines = [line[2:] for line in str(e.exception).splitlines() if line.startswith("- ")]
        return {line.split(": ", 1)[0]: line.split(": ", 1)[1] for line in lines}


class CheckTest(PlanCase):
    def test_a_good_plan_comes_back_as_a_timeline(self):
        reply = self.check(plan(OAK, SELL, SHRIMP, goal="logs and fish"))
        self.assertEqual([(s["number"], s["name"], s["seconds"]) for s in reply["steps"]],
                         [(1, "Woodcutting/Oak", 60), (2, "sell", None), (3, "Fishing/Shrimp", 120)])
        self.assertEqual((reply["longestSeconds"], reply["warnings"]), (180, []))

    def test_durations(self):
        for text, seconds in (("45s", 45), ("30m", 1800), ("2h", 7200), ("1h30m", 5400), ("1h 30m 15s", 5415),
                              ("1d", 86400), ("7d", 604800), ("10s", 10), ("2H", 7200)):
            with self.subTest(text):
                self.assertEqual(self.check(plan({"do": "Woodcutting/Oak", "for": text}))["steps"][0]["seconds"], seconds)

    def test_each_mistake_is_reported_at_its_place(self):
        def without(key):
            p = plan(OAK)
            del p[key]
            return p

        def step(**fields):
            return plan({k: v for k, v in fields.items() if v is not None})

        cases = [
            ("character", without("character")),
            ("character", plan(OAK, character=5)),
            ("character", plan(OAK, character="Somebody Else")),
            ("steps", without("steps")),
            ("steps", plan()),
            ("stepz", plan(OAK, stepz=[])),
            ("repeat", plan(OAK, repeat=0)),
            ("repeat", plan(OAK, repeat="always")),
            ("repeat", plan(OAK, repeat=1.5)),
            ("safety.min_health", plan(OAK, safety={"min_health": 120})),
            ("safety.eat", plan(OAK, safety={"min_health": 50, "eat": True})),
            ("safety", plan({"do": "Combat/Farm/Chicken", "for": "1m"})),
            ("steps[0]", plan("Woodcutting/Oak")),
            ("steps[0]", step(name="nothing to do")),
            ("steps[0]", step(do="Woodcutting/Oak", run="sell")),
            ("steps[0].for", step(do="Woodcutting/Oak")),
            ("steps[0].for", step(do="Woodcutting/Oak", **{"for": 90})),
            ("steps[0].for", step(do="Woodcutting/Oak", **{"for": "2 hours"})),
            ("steps[0].for", step(do="Woodcutting/Oak", **{"for": ""})),
            ("steps[0].for", step(do="Woodcutting/Oak", **{"for": "9s"})),
            ("steps[0].for", step(do="Woodcutting/Oak", **{"for": "7d1s"})),
            ("steps[0].for", step(run="eat", **{"for": "1m"})),
            ("steps[0].four", step(do="Woodcutting/Oak", four="1m", **{"for": "1m"})),
            ("steps[0].do", step(do="Woodcutting/Oka", **{"for": "1m"})),
            ("steps[0].do", step(do=7, **{"for": "1m"})),
            ("steps[0].until", step(do="Woodcutting/Oak", until={}, **{"for": "1m"})),
            ("steps[0].until.xp", step(do="Woodcutting/Oak", until={"xp": {"Woodcutting": 5}}, **{"for": "1m"})),
            ("steps[0].until.level.Woodcutting", step(do="Woodcutting/Oak", until={"level": {"Woodcutting": 0}}, **{"for": "1m"})),
            ("steps[0].until.level.Woodcutting", step(do="Woodcutting/Oak", until={"level": {"Woodcutting": "30"}}, **{"for": "1m"})),
            ("steps[0].until.level.Woodcutting", step(do="Woodcutting/Oak", until={"level": {"Woodcutting": 100}}, **{"for": "1m"})),
            ("steps[0].until.level.Woodcuting", step(do="Woodcutting/Oak", until={"level": {"Woodcuting": 30}}, **{"for": "1m"})),
            ("steps[0].until.have.Oak Log", step(do="Woodcutting/Oak", until={"have": {"Oak Log": 5}}, **{"for": "1m"})),
            ("steps[0].until.have", step(do="Woodcutting/Oak", until={"have": 5}, **{"for": "1m"})),
            ("steps[0].run", step(run="start", **{"with": {"action": "Woodcutting/Oak"}})),
            ("steps[0].with", step(run="eat", **{"with": "nothing"})),
            ("steps[0].with.quantity", step(run="sell", **{"with": {"item": "Oak Logs"}})),
            ("steps[0].with.dryRun", step(run="sell", **{"with": {"item": "Oak Logs", "quantity": 1, "dryRun": True}})),
            ("steps[0].with.item", step(run="sell", **{"with": {"item": "Oak Log", "quantity": 1}})),
            ("steps[0].until", step(run="eat", until={"level": {"Woodcutting": 30}})),
            ("steps[0].if_fails", step(do="Woodcutting/Oak", if_fails="retry", **{"for": "1m"})),
            ("steps[0].name", step(do="Woodcutting/Oak", name="", **{"for": "1m"})),
            ("steps[1].name", plan({**OAK, "name": "wood"}, {**SHRIMP, "name": "wood"})),
            ("steps[1].name", plan(OAK, {**SHRIMP, "name": "Woodcutting/Oak"})),
        ]
        for place, bad in cases:
            with self.subTest(place=place, plan=bad):
                self.assertEqual(list(self.problems(bad)), [place])

    def test_all_mistakes_come_back_at_once(self):
        bad = plan({"do": "Woodcutting/Oak"}, {"run": "dance"}, character="Somebody Else", repeat=0)
        self.assertEqual(sorted(self.problems(bad)), ["character", "repeat", "steps[0].for", "steps[1].run"])

    def test_a_misspelt_action_gets_a_suggestion(self):
        found = self.problems(plan({"do": "Fishing/Shrimps", "for": "1m"}))
        self.assertIn("Fishing/Shrimp", found["steps[0].do"].replace("Fishing/Shrimps", ""))

    def test_a_dangerous_step_is_allowed_once_safety_is_decided(self):
        chicken = {"do": "Combat/Farm/Chicken", "for": "1m"}
        self.assertEqual(self.check(plan(chicken, safety={"min_health": 40}))["warnings"], [])
        self.assertEqual(self.check(plan(chicken, safety={"min_health": 0}))["warnings"], [])

    def test_things_that_may_still_work_out_are_warnings(self):
        self.call("fake", actions={"Combat/Farm/Chicken": {"caution": "no food is selected"}}, levels={"Fishing": 20})
        reply = self.check(plan(
            {"do": "Woodcutting/Magic", "for": "1m"},
            {"do": "Cooking/Shrimp", "for": "1m"},
            {"do": "Fishing/Shrimp", "for": "1m", "until": {"level": {"Fishing": 20}}},
            {"do": "Combat/Farm/Chicken", "for": "1m"}, safety={"min_health": 50}))
        self.assertEqual([w["step"] for w in reply["warnings"]], [1, 2, 3, 4])
        self.assertIn("locked", reply["warnings"][0]["text"])
        self.assertIn("Raw Shrimp", reply["warnings"][1]["text"])
        self.assertIn("no food is selected", reply["warnings"][3]["text"])

    def test_checking_needs_an_open_character(self):
        self.call("fake", open=False)
        with self.assertRaises(BridgeError) as e:
            self.check(plan(OAK))
        self.assertEqual(e.exception.code, "not_ready")

    def test_checking_changes_nothing(self):
        self.check(plan(OAK))
        self.assertEqual(self.call("plan_status")["state"], "none")
        self.assertEqual(self.call("calls"), [])


class RunTest(PlanCase):
    def test_nothing_happens_without_a_plan(self):
        self.assertEqual(self.advance(10)["state"], "none")
        self.assertEqual(self.calls(), [])

    def test_steps_run_one_after_another_for_their_time(self):
        self.assertEqual(self.apply(plan(OAK, SHRIMP))["state"], "running")
        self.advance(1)
        self.assertEqual(self.calls(), ["start Woodcutting/Oak"])
        self.assertEqual(self.advance(59)["step"]["name"], "Woodcutting/Oak")
        self.assertEqual(self.calls(), [])
        self.advance(2)
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])
        self.assertEqual(self.advance(119)["state"], "running")
        self.assertEqual(self.advance(1)["state"], "finished")
        self.assertEqual(self.calls(), ["stop"])

    def test_a_finished_plan_asks_nothing_more_of_the_game(self):
        self.apply(plan(OAK))
        self.advance(70)
        self.calls()
        self.assertEqual(self.advance(600)["state"], "finished")
        self.assertEqual(self.calls(), [])

    def test_status_tells_where_the_plan_is(self):
        self.apply(plan(OAK, SELL, SHRIMP, goal="logs, then fish"))
        status = self.advance(31)
        self.assertEqual({k: status[k] for k in ("state", "file", "character", "goal", "round", "repeat", "leftSeconds")},
                         {"state": "running", "file": "test.yaml", "character": "Hero", "goal": "logs, then fish",
                          "round": 1, "repeat": 1, "leftSeconds": 150})
        self.assertEqual({k: status["step"][k] for k in ("number", "of", "name", "spentSeconds", "forSeconds", "leftSeconds")},
                         {"number": 1, "of": 3, "name": "Woodcutting/Oak", "spentSeconds": 30, "forSeconds": 60, "leftSeconds": 30})
        self.assertEqual([(s["number"], s["name"], s["state"]) for s in status["steps"]],
                         [(1, "Woodcutting/Oak", "current"), (2, "sell", "waiting"), (3, "Fishing/Shrimp", "waiting")])

    def test_a_finished_plan_shows_how_each_step_ended(self):
        self.apply(plan(OAK, SHRIMP))
        status = self.advance(200)
        self.assertEqual((status["state"], status["step"]), ("finished", None))
        self.assertEqual([s["state"] for s in status["steps"]], ["done", "done"])
        self.assertIn("1m", status["steps"][0]["note"])

    def test_a_refused_plan_leaves_the_running_one_alone(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.calls()
        self.assertEqual(list(self.problems(plan({"do": "Mining/Copper"}), "plan_apply")), ["steps[0].for"])
        status = self.advance(5)
        self.assertEqual((status["step"]["name"], status["step"]["spentSeconds"]), ("Woodcutting/Oak", 14))
        self.assertEqual(self.calls(), [])

    def test_applying_needs_an_open_character(self):
        self.call("fake", open=False)
        with self.assertRaises(BridgeError) as e:
            self.apply(plan(OAK))
        self.assertEqual(e.exception.code, "not_ready")

    def test_applying_passes_on_the_warnings(self):
        self.assertIn("locked", self.apply(plan(OAK, {"do": "Woodcutting/Magic", "for": "1m"}))["warnings"][0]["text"])


class GoalTest(PlanCase):
    WOOD = {"do": "Woodcutting/Oak", "for": "1h", "until": {"level": {"Woodcutting": 11}, "have": {"Oak Logs": 50}}}

    def test_status_shows_how_far_each_goal_is(self):
        self.apply(plan(self.WOOD))
        self.call("fake", items={"Oak Logs": 7})
        self.assertEqual([(g["now"], g["want"]) for g in self.advance(5)["step"]["until"]], [(10, 11), (7, 50)])

    def test_a_step_ends_when_its_level_is_reached(self):
        self.apply(plan(self.WOOD, SHRIMP))
        self.advance(10)
        self.call("fake", levels={"Woodcutting": 11})
        self.advance(2)
        self.assertEqual(self.calls(), ["start Woodcutting/Oak", "stop", "start Fishing/Shrimp"])

    def test_a_step_ends_when_enough_is_in_the_bank(self):
        self.apply(plan(self.WOOD, SHRIMP))
        self.advance(10)
        self.call("fake", items={"Oak Logs": 50})
        self.advance(2)
        self.assertEqual(self.calls(), ["start Woodcutting/Oak", "stop", "start Fishing/Shrimp"])

    def test_a_step_ends_when_a_quest_step_is_done(self):
        self.apply(plan({**self.WOOD, "until": {"quest": "MQ1/2"}}, SHRIMP))
        self.advance(10)
        self.assertEqual(self.calls(), ["start Woodcutting/Oak"])
        self.call("fake", quests={"MQ1/2": True})
        self.advance(2)
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])

    def test_the_log_and_status_name_the_quest_step(self):
        status = self.apply(plan({**self.WOOD, "until": {"quest": "MQ1/2"}}, SHRIMP))
        self.assertEqual([(g["goal"], g["now"], g["want"]) for g in status["step"]["until"]], [("quest MQ1/2 done", 0, 1)])

    def test_a_quest_that_does_not_exist_is_a_problem(self):
        self.assertIn("steps[0].until.quest", self.problems(plan({**self.WOOD, "until": {"quest": "MQ99"}})))

    def test_a_quest_goal_must_be_text(self):
        self.assertIn("steps[0].until.quest", self.problems(plan({**self.WOOD, "until": {"quest": 3}})))

    def test_one_short_of_a_goal_is_not_enough(self):
        self.apply(plan(self.WOOD, SHRIMP))
        self.call("fake", items={"Oak Logs": 49})
        self.advance(10)
        self.assertEqual(self.calls(), ["start Woodcutting/Oak"])

    def test_a_goal_reached_beforehand_ends_the_step_without_starting_it(self):
        self.call("fake", levels={"Woodcutting": 11})
        self.apply(plan(self.WOOD, SHRIMP))
        status = self.advance(2)
        self.assertEqual(self.calls(), ["start Fishing/Shrimp"])
        self.assertEqual(status["steps"][0]["state"], "done")


class OutsideTest(PlanCase):
    """What the plan does when the game changes without it."""

    def started(self, *steps, **top):
        self.apply(plan(*(steps or (OAK, SHRIMP)), **top))
        self.advance(10)
        self.calls()

    def test_another_action_started_by_hand_pauses_the_plan(self):
        self.started()
        self.call("fake", running="Mining/Copper")
        status = self.advance(5)
        self.assertEqual(status["state"], "paused")
        self.assertIn("Copper Ore", status["why"])
        self.assertEqual(self.calls(), [])

    def test_a_paused_plan_keeps_out_of_the_game_and_counts_no_time(self):
        self.started()
        self.call("fake", running="Mining/Copper")
        self.assertEqual(self.advance(5)["step"]["spentSeconds"], 10)
        status = self.advance(600)
        self.assertEqual((status["state"], status["step"]["spentSeconds"]), ("paused", 10))
        self.assertEqual(self.calls(), [])

    def test_an_action_stopped_by_hand_pauses_the_plan(self):
        self.started()
        self.call("fake", running="")
        status = self.advance(5)
        self.assertEqual(status["state"], "paused")
        self.assertIn("stopped outside the plan", status["why"])
        self.assertEqual(self.calls(), [])

    CHICKEN = {"do": "Combat/Farm/Chicken", "for": "1m"}

    def test_a_fight_moved_by_the_games_auto_slayer_is_taken_back(self):
        """A finished slayer task makes the game itself go to the next enemy. Nobody clicked, so the plan goes on."""
        self.started(self.CHICKEN, SHRIMP, safety={"min_health": 0})
        self.advance(20)
        self.call("fake", actions={"Combat/Farm/Cow": {"name": "Cow (Farm)", "dangerous": True}}, running="Combat/Farm/Cow", slayerSwitch=True)
        self.calls()
        status = self.advance(5)
        self.assertEqual(status["state"], "running")
        self.assertEqual(self.calls(), ["start Combat/Farm/Chicken"])
        self.assertGreater(status["step"]["spentSeconds"], 20)
        self.assertIn("Cow (Farm)", [e for e in self.call("plan_log") if e["event"] == "taken back"][0]["note"])

    def test_auto_slayer_moving_the_fight_at_the_end_of_a_step_does_not_pause(self):
        self.started(self.CHICKEN, SHRIMP, safety={"min_health": 0})
        self.call("fake", stunned=True)
        self.advance(70)
        self.call("fake", stunned=False, running="Mining/Copper", slayerSwitch=True)
        self.calls()
        self.assertEqual(self.advance(5)["state"], "running")
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])

    def test_a_click_after_an_auto_slayer_task_that_changed_nothing_still_pauses(self):
        self.started(self.CHICKEN, SHRIMP, safety={"min_health": 0})
        self.call("fake", slayerSwitch=True)
        self.advance(5)
        self.call("fake", running="Mining/Copper")
        self.assertEqual(self.advance(5)["state"], "paused")

    def test_a_moment_without_an_action_is_not_a_stop(self):
        self.started()
        self.call("fake", running="")
        self.advance(2)
        self.call("fake", running="Woodcutting/Oak")
        self.assertEqual(self.advance(5)["state"], "running")

    def test_death_pauses_the_plan(self):
        self.started({"do": "Combat/Farm/Chicken", "for": "1h"}, SHRIMP, safety={"min_health": 0})
        self.call("fake", running="", died=True)
        status = self.advance(5)
        self.assertEqual(status["state"], "paused")
        self.assertIn("died", status["why"])
        self.assertEqual(self.calls(), [])


    def test_a_death_that_cost_an_item_says_which(self):
        self.started()
        self.call("fake", running="", died=True, lost="1 Bronze Sword")
        self.assertIn("1 Bronze Sword", self.advance(5)["why"])
    def test_a_death_before_the_step_began_is_not_held_against_it(self):
        self.call("fake", died=True, items={"Raw Shrimp": 5})
        self.started({"do": "Cooking/Shrimp", "for": "1h"}, OAK)
        self.call("fake", running="", items={"Raw Shrimp": 0})
        self.assertEqual(self.advance(5)["state"], "running")

    def test_a_safety_stop_pauses_the_plan_and_says_so(self):
        self.started({"do": "Combat/Farm/Chicken", "for": "1h"}, SHRIMP, safety={"min_health": 50})
        self.call("fake", running="", safetyStop="stopped Chicken at 12/140 HP")
        status = self.advance(5)
        self.assertEqual(status["state"], "paused")
        self.assertIn("12/140 HP", status["why"])

    def test_running_out_of_materials_ends_the_step(self):
        self.call("fake", items={"Raw Shrimp": 10})
        self.started({"do": "Cooking/Shrimp", "for": "1h"}, OAK)
        self.call("fake", running="", items={"Raw Shrimp": 0})
        status = self.advance(5)
        self.assertEqual(self.calls(), ["start Woodcutting/Oak"])
        self.assertEqual(status["steps"][0]["state"], "done")
        self.assertIn("Raw Shrimp", status["steps"][0]["note"])

    def test_a_full_bank_pauses_the_plan(self):
        self.started()
        self.call("fake", running="", bankFull=True)
        status = self.advance(5)
        self.assertEqual(status["state"], "paused")
        self.assertIn("bank is full", status["why"])

    def test_a_stop_after_the_time_was_up_just_ends_the_step(self):
        self.started()
        self.call("fake", running="")
        self.advance(400, step=400)
        self.advance(20)
        self.assertEqual(self.calls(), ["start Fishing/Shrimp"])


class StunTest(PlanCase):
    def test_a_stunned_character_is_never_forced_to_stop(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(1)
        self.calls()
        self.call("fake", stunned=True)
        self.assertEqual(self.advance(70)["step"]["name"], "Woodcutting/Oak")
        self.assertEqual(set(self.calls()), {"stop refused"})
        self.call("fake", stunned=False)
        self.advance(2)
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])

    def test_a_stun_delays_the_start_of_a_step(self):
        self.call("fake", running="Mining/Copper", stunned=True)
        self.apply(plan(OAK))
        self.assertEqual(self.advance(5)["state"], "running")
        self.assertEqual(set(self.calls()), {"stop refused"})
        self.call("fake", stunned=False)
        self.advance(1)
        self.assertEqual(self.calls(), ["start Woodcutting/Oak"])

    def test_a_game_that_will_not_stop_for_five_minutes_pauses_the_plan(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(1)
        self.call("fake", stunned=True)
        self.assertEqual(self.advance(60 + 299)["state"], "running")
        status = self.advance(2)
        self.assertEqual(status["state"], "paused")
        self.assertIn("Woodcutting/Oak", status["why"])

    def test_a_game_that_will_not_start_for_five_minutes_pauses_the_plan(self):
        self.call("fake", running="Mining/Copper", stunned=True)
        self.apply(plan(OAK))
        self.assertEqual(self.advance(300)["state"], "running")
        self.assertEqual(self.advance(2)["state"], "paused")


class HeldTest(PlanCase):
    """The game can hold the running action still, as it does with a paused fight. Nothing happens meanwhile."""

    def held(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.calls()
        self.call("fake", held="The fight is paused in the game")

    def test_a_step_that_the_game_holds_still_counts_no_time_and_does_not_end(self):
        self.held()
        status = self.advance(600)
        self.assertEqual((status["state"], status["step"]["name"], status["step"]["spentSeconds"]), ("running", "Woodcutting/Oak", 9))
        self.assertEqual(self.calls(), [])

    def test_the_status_says_what_the_plan_is_waiting_for(self):
        self.held()
        self.assertEqual(self.advance(5)["why"], "The fight is paused in the game. The plan goes on when the game does.")

    def test_the_step_goes_on_when_the_game_lets_go(self):
        self.held()
        self.advance(600)
        self.call("fake", held="")
        status = self.advance(10)
        self.assertEqual((status["why"], status["step"]["spentSeconds"]), (None, 19))
        self.advance(42)
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])

    def test_another_action_started_by_hand_still_pauses_the_plan(self):
        self.held()
        self.call("fake", running="Mining/Copper")
        self.assertEqual(self.advance(5)["state"], "paused")


class EndingTest(PlanCase):
    def test_an_action_started_outside_while_a_step_could_not_stop_is_left_alone(self):
        """The step's time is up but the character is stunned. Before the stun ends, the player starts something else."""
        self.apply(plan(OAK, SHRIMP))
        self.advance(1)
        self.call("fake", stunned=True)
        self.advance(70)
        self.call("fake", stunned=False, running="Mining/Copper")
        self.calls()
        status = self.advance(5)
        self.assertEqual(status["state"], "paused")
        self.assertIn("Copper Ore", status["why"])
        self.assertEqual(self.calls(), [])

    def test_a_goal_that_is_reached_already_does_not_stop_what_the_plan_did_not_start(self):
        self.call("fake", running="Mining/Copper", levels={"Woodcutting": 50})
        self.apply(plan({**OAK, "until": {"level": {"Woodcutting": 30}}}, SHRIMP))
        self.advance(2)
        self.assertEqual(self.calls(), ["start Fishing/Shrimp"])


class StartTest(PlanCase):
    MAGIC = {"do": "Woodcutting/Magic", "for": "1m"}

    def test_a_step_that_cannot_start_is_skipped(self):
        self.apply(plan(self.MAGIC, SHRIMP))
        status = self.advance(2)
        self.assertEqual(self.calls(), ["start Fishing/Shrimp"])
        self.assertEqual(status["steps"][0]["state"], "skipped")
        self.assertIn("locked", status["steps"][0]["note"])

    def test_a_step_without_its_materials_is_skipped(self):
        self.apply(plan({"do": "Cooking/Shrimp", "for": "1m"}, SHRIMP))
        status = self.advance(2)
        self.assertEqual(self.calls(), ["start Fishing/Shrimp"])
        self.assertIn("Raw Shrimp", status["steps"][0]["note"])

    def test_a_step_can_ask_for_a_pause_when_it_cannot_start(self):
        self.apply(plan({**self.MAGIC, "if_fails": "pause"}, SHRIMP))
        status = self.advance(5)
        self.assertEqual((status["state"], status["step"]["number"]), ("paused", 1))
        self.assertIn("locked", status["why"])
        self.assertEqual(self.calls(), [])

    def test_a_plan_of_steps_that_all_cannot_start_finishes_without_touching_the_game(self):
        self.call("fake", running="Mining/Copper")
        self.apply(plan(self.MAGIC, {"do": "Cooking/Shrimp", "for": "1m"}))
        self.assertEqual(self.advance(5)["state"], "finished")
        self.assertEqual(self.calls(), [])


class ControlTest(PlanCase):
    def refused(self, command):
        with self.assertRaises(BridgeError) as e:
            self.call(command)
        return e.exception.code

    def test_pause_leaves_the_game_alone_and_stops_the_clock(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.calls()
        self.assertEqual(self.call("plan_pause")["state"], "paused")
        status = self.advance(600)
        self.assertEqual((status["state"], status["step"]["spentSeconds"]), ("paused", 9))
        self.assertEqual(self.calls(), [])

    def test_resume_goes_on_with_the_time_that_was_left(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.call("plan_pause")
        self.advance(600)
        self.calls()
        self.assertEqual(self.call("plan_resume")["state"], "running")
        self.assertEqual(self.advance(51)["step"]["spentSeconds"], 59)
        self.assertEqual(self.calls(), [])
        self.advance(1)
        self.assertEqual(self.calls(), ["stop"])

    def test_resume_takes_the_game_back_after_a_manual_action(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.call("fake", running="Mining/Copper")
        self.advance(5)
        self.calls()
        self.call("plan_resume")
        self.assertEqual(self.advance(1)["state"], "running")
        self.assertEqual(self.calls(), ["start Woodcutting/Oak"])

    def test_skip_ends_the_running_step_now(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.calls()
        status = self.call("plan_skip")
        self.assertEqual((status["step"]["name"], status["steps"][0]["state"]), ("Fishing/Shrimp", "skipped"))
        self.advance(1)
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])

    def test_skip_while_paused_moves_on_without_touching_the_game(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.call("plan_pause")
        self.calls()
        status = self.call("plan_skip")
        self.assertEqual((status["state"], status["step"]["name"]), ("paused", "Fishing/Shrimp"))
        self.assertEqual(self.calls(), [])

    def test_skipping_the_last_step_finishes_the_plan(self):
        self.apply(plan(OAK))
        self.advance(10)
        self.assertEqual(self.call("plan_skip")["state"], "finished")

    def test_clear_forgets_the_plan_and_leaves_the_game_alone(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.calls()
        self.assertEqual(self.call("plan_clear")["state"], "none")
        self.assertEqual(self.advance(600)["state"], "none")
        self.assertEqual(self.calls(), [])

    def test_there_is_nothing_to_steer_without_a_plan(self):
        self.assertEqual([self.refused(c) for c in ("plan_pause", "plan_resume", "plan_skip")], ["refused"] * 3)
        self.assertEqual(self.call("plan_clear")["state"], "none")

    def test_a_finished_plan_cannot_be_steered(self):
        self.apply(plan(OAK))
        self.advance(70)
        self.assertEqual([self.refused(c) for c in ("plan_pause", "plan_resume", "plan_skip")], ["refused"] * 3)

    def test_pausing_twice_and_resuming_twice_is_harmless(self):
        self.apply(plan(OAK))
        self.advance(10)
        self.call("plan_pause")
        self.assertEqual(self.call("plan_pause")["state"], "paused")
        self.call("plan_resume")
        self.assertEqual(self.call("plan_resume")["state"], "running")
        self.assertEqual(self.advance(5)["step"]["spentSeconds"], 13)


class CommandStepTest(PlanCase):
    def test_an_imbuement_can_be_chosen(self):
        self.apply(plan({"run": "imbue", "with": {"id": "FractureI"}}, OAK))
        self.advance(2)
        self.assertTrue(any("imbue" in c and "FractureI" in c for c in self.calls()), self.calls())
        self.assertIn("steps[0].with.id", self.problems(plan({"run": "imbue", "with": {}}, OAK)))

    def test_the_attack_style_can_be_chosen(self):
        self.apply(plan({"run": "select_stance", "with": {"stance": "Block"}}, OAK))
        self.advance(2)
        self.assertTrue(any("select_stance" in c for c in self.calls()))
        self.assertIn("steps[0].with.stance", self.problems(plan({"run": "select_stance", "with": {}}, OAK)))

    RAN = 'run sell {"item":"Oak Logs","quantity":"all"}'

    def test_a_command_runs_once_between_the_steps_around_it(self):
        self.apply(plan(OAK, SELL, SHRIMP))
        self.advance(70)
        self.assertEqual(self.calls(), ["start Woodcutting/Oak", "stop", self.RAN, "start Fishing/Shrimp"])

    def test_a_command_without_arguments(self):
        self.apply(plan({"run": "eat"}))
        self.assertEqual(self.advance(5)["state"], "finished")
        self.assertEqual(self.calls(), ["run eat {}"])

    def test_a_failing_command_pauses_the_plan(self):
        self.call("fake", failRun={"sell": "There is no Oak Logs in the bank"})
        self.apply(plan(SELL, OAK))
        status = self.advance(5)
        self.assertEqual((status["state"], status["step"]["number"]), ("paused", 1))
        self.assertIn("no Oak Logs", status["why"])
        self.assertEqual(self.calls(), [self.RAN])

    def test_resuming_tries_a_failed_command_again(self):
        self.call("fake", failRun={"sell": "There is no Oak Logs in the bank"})
        self.apply(plan(SELL, OAK))
        self.advance(5)
        self.call("fake", failRun={"sell": ""})
        self.call("plan_resume")
        self.advance(5)
        self.assertEqual(self.calls(), [self.RAN, self.RAN, "start Woodcutting/Oak"])

    def test_a_command_may_be_allowed_to_fail(self):
        self.call("fake", failRun={"sell": "There is no Oak Logs in the bank"})
        self.apply(plan({**SELL, "if_fails": "skip"}, OAK))
        status = self.advance(5)
        self.assertEqual(self.calls(), [self.RAN, "start Woodcutting/Oak"])
        self.assertEqual(status["steps"][0]["state"], "skipped")
        self.assertIn("no Oak Logs", status["steps"][0]["note"])


class SafetyTest(PlanCase):
    CHICKEN = {"do": "Combat/Farm/Chicken", "for": "1m"}

    def test_the_plan_sets_its_safety_before_it_starts_anything(self):
        self.apply(plan(self.CHICKEN, safety={"min_health": 40}))
        self.advance(5)
        self.assertEqual(self.calls(), ["safety 40", "start Combat/Farm/Chicken"])

    def test_resuming_sets_the_safety_again(self):
        self.apply(plan(self.CHICKEN, safety={"min_health": 40}))
        self.advance(5)
        self.call("plan_pause")
        self.calls()
        self.call("plan_resume")
        self.advance(5)
        self.assertEqual(self.calls(), ["safety 40"])

    def test_safety_is_back_at_once_when_the_game_is_started_again(self):
        """The game forgets the setting when it closes. The fight goes on, so it must not wait for the plan's next move."""
        self.apply(plan(self.CHICKEN, safety={"min_health": 40}))
        self.advance(5)
        self.restart(now="2027-01-01T00:30:00Z", running="Combat/Farm/Chicken")
        self.advance(1)
        self.assertEqual(self.calls(), ["safety 40"])

    def test_a_paused_plan_still_keeps_its_character_safe_after_a_restart(self):
        self.apply(plan(self.CHICKEN, safety={"min_health": 40}))
        self.advance(5)
        self.call("plan_pause")
        self.restart(now="2027-01-01T00:30:00Z", running="Combat/Farm/Chicken")
        self.advance(1)
        self.assertEqual(self.calls(), ["safety 40"])

    def test_a_finished_plan_sets_nothing(self):
        self.apply(plan(OAK, safety={"min_health": 40}))
        self.advance(70)
        self.restart(now="2027-01-01T00:30:00Z")
        self.advance(20)
        self.assertEqual(self.calls(), [])

    def test_a_new_plan_sets_its_own_safety(self):
        self.apply(plan(self.CHICKEN, safety={"min_health": 40}))
        self.advance(5)
        self.calls()
        self.apply(plan(self.CHICKEN, safety={"min_health": 0}))
        self.advance(5)
        self.assertEqual(self.calls(), ["safety 0"])


class WaitingTest(PlanCase):
    def test_another_character_makes_the_plan_wait(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.calls()
        self.call("fake", character="Somebody Else", running="Mining/Copper")
        status = self.advance(100)
        self.assertEqual(status["state"], "waiting")
        self.assertIn("Somebody Else", status["why"])
        self.assertEqual(self.calls(), [])

    def test_the_main_menu_makes_the_plan_wait(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.calls()
        self.call("fake", open=False)
        self.assertEqual(self.advance(100)["state"], "waiting")
        self.assertEqual(self.calls(), [])

    def test_time_spent_waiting_counts_for_the_step_as_the_game_makes_up_for_it(self):
        self.apply(plan({"do": "Woodcutting/Oak", "for": "10m"}, SHRIMP))
        self.advance(10)
        self.call("fake", open=False)
        self.advance(100)
        self.call("fake", open=True)
        self.assertEqual(self.advance(11)["step"]["spentSeconds"], 120)

    def test_a_paused_plan_says_paused_whoever_is_open(self):
        self.apply(plan(OAK))
        self.call("plan_pause")
        self.call("fake", character="Somebody Else")
        self.assertEqual(self.call("plan_status")["state"], "paused")


class ClockTest(PlanCase):
    def test_a_clock_set_back_adds_no_time_and_does_no_harm(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.call("fake", now="2026-12-31T00:00:00Z")
        status = self.advance(15)
        self.assertEqual((status["state"], status["step"]["spentSeconds"]), ("running", 13))
        self.assertEqual(self.calls(), ["start Woodcutting/Oak"])

    def test_time_away_counts_only_as_far_as_the_game_makes_up_for_it(self):
        self.call("fake", maxAwayMs=3_600_000)
        self.apply(plan({"do": "Woodcutting/Oak", "for": "3h"}, SHRIMP))
        self.advance(10)
        self.advance(7200, step=7200)
        self.assertEqual(self.advance(10)["step"]["spentSeconds"], 3609)


class TroubleTest(PlanCase):
    """An error in the game's own code must not come back four times a second, and must not be lost either."""

    def test_an_error_from_the_game_pauses_the_plan(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(5)
        self.calls()
        self.call("fake", broken="the game changed under the plan")
        status = self.advance(5)
        self.assertEqual(status["state"], "paused")
        self.assertIn("the game changed under the plan", status["why"])
        self.assertEqual(self.calls(), [])

    def test_the_plan_can_go_on_once_the_trouble_is_over(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(5)
        self.call("fake", broken="the game changed under the plan")
        self.advance(5)
        self.call("fake", broken="")
        self.call("plan_resume")
        self.assertEqual(self.advance(5)["state"], "running")


class AwayTest(PlanCase):
    """After time away the game first makes up for that time, with the action that was running. A plan that stopped
    the action the moment the game was back would throw that time away."""

    def test_after_time_away_the_plan_waits_for_the_game_to_catch_up(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.calls()
        self.advance(3600, step=3600)   # asleep for an hour; the step's minute is long over
        self.advance(9)
        self.assertEqual(self.calls(), [])
        self.advance(3)
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])

    def test_a_character_that_was_just_opened_again_is_left_alone_at_first(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.calls()
        self.call("fake", character="Somebody Else", running="Mining/Copper")
        self.advance(3600)
        self.call("fake", character="Hero", running="Woodcutting/Oak")
        self.advance(10)
        self.assertEqual(self.calls(), [])
        self.advance(2)
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])

    def test_nothing_is_started_either_before_the_game_caught_up(self):
        self.apply(plan(OAK, SHRIMP), paused=True)
        self.call("plan_resume")
        self.advance(3600, step=3600)
        self.advance(9)
        self.assertEqual(self.calls(), [])
        self.advance(2)
        self.assertEqual(self.calls(), ["start Woodcutting/Oak"])

    def test_the_status_says_that_the_plan_is_waiting_for_the_game(self):
        self.apply(plan(OAK, SHRIMP))
        self.assertIsNone(self.advance(10)["why"])
        status = self.advance(3600, step=3600)
        self.assertEqual(status["state"], "running")
        self.assertTrue(status["why"])
        self.assertIsNone(self.advance(15)["why"])

    def test_a_plan_applied_to_a_game_in_play_starts_at_once(self):
        self.advance(3)   # the game is open and has been looked at before any plan
        self.apply(plan(OAK, SHRIMP))
        self.advance(1)
        self.assertEqual(self.calls(), ["start Woodcutting/Oak"])


class ReapplyTest(PlanCase):
    """An edited plan is applied while the old one is in its first step, 30 seconds into Woodcutting/Oak."""
    COPPER = {"do": "Mining/Copper", "for": "5m"}

    def setUp(self):
        super().setUp()
        self.apply(plan(OAK, SHRIMP))
        self.advance(31)
        self.calls()

    def test_an_edited_plan_goes_on_in_the_step_that_is_running(self):
        status = self.apply(plan(self.COPPER, {**OAK, "for": "2m"}, SHRIMP))
        self.assertEqual({k: status["step"][k] for k in ("number", "spentSeconds", "forSeconds")},
                         {"number": 2, "spentSeconds": 30, "forSeconds": 120})
        self.assertEqual([s["state"] for s in status["steps"]], ["skipped", "current", "waiting"])
        self.assertEqual(self.advance(5)["step"]["spentSeconds"], 35)
        self.assertEqual(self.calls(), [])

    def test_restart_begins_at_the_top(self):
        status = self.apply(plan(self.COPPER, OAK, SHRIMP), restart=True)
        self.assertEqual((status["step"]["number"], status["step"]["spentSeconds"]), (1, 0))
        self.advance(1)
        self.assertEqual(self.calls(), ["start Mining/Copper"])

    def test_a_plan_without_the_running_step_begins_at_the_top(self):
        self.assertEqual(self.apply(plan(self.COPPER, SHRIMP))["step"]["number"], 1)
        self.advance(1)
        self.assertEqual(self.calls(), ["start Mining/Copper"])

    def test_a_step_with_another_name_is_another_step(self):
        status = self.apply(plan(self.COPPER, {**OAK, "name": "second wind"}))
        self.assertEqual(status["step"]["number"], 1)

    def test_a_step_with_the_same_name_but_another_action_is_another_step(self):
        status = self.apply(plan(self.COPPER, {**SHRIMP, "name": "Woodcutting/Oak"}))
        self.assertEqual(status["step"]["number"], 1)

    def test_applying_paused_waits_for_resume(self):
        status = self.apply(plan(self.COPPER), paused=True)
        self.assertEqual(status["state"], "paused")
        self.advance(10)
        self.assertEqual(self.calls(), [])
        self.call("plan_resume")
        self.advance(1)
        self.assertEqual(self.calls(), ["start Mining/Copper"])

    def test_applying_over_a_paused_plan_leaves_it_paused_with_its_time_kept(self):
        self.call("plan_pause")
        status = self.apply(plan(OAK, SHRIMP, self.COPPER))
        self.assertEqual((status["state"], status["why"], status["step"]["spentSeconds"]), ("paused", "Paused by command.", 30))
        self.assertIn("plan resume", status["hint"])
        self.advance(60)
        self.assertEqual(self.calls(), [])
        self.call("plan_resume")
        self.assertEqual(self.advance(6)["step"]["spentSeconds"], 35)

    def test_applying_does_not_take_the_game_back_from_an_action_started_by_hand(self):
        self.call("fake", running="Mining/Copper")
        self.advance(5)
        self.calls()
        status = self.apply(plan({**OAK, "for": "2m"}, SHRIMP))
        self.assertEqual(status["state"], "paused")
        self.assertIn("Copper Ore", status["why"])
        self.advance(60)
        self.assertEqual(self.calls(), [])

    def test_a_paused_plan_stays_paused_whatever_is_applied_over_it(self):
        self.call("plan_pause")
        for flags in ({}, {"restart": True}):
            with self.subTest(flags):
                status = self.apply(plan(self.COPPER), **flags)
                self.assertEqual((status["state"], status["step"]["number"], status["step"]["spentSeconds"]), ("paused", 1, 0))
                self.advance(10)
                self.assertEqual(self.calls(), [])
        self.call("plan_resume")
        self.advance(1)
        self.assertEqual(self.calls(), ["start Mining/Copper"])

    def test_a_plan_that_runs_gets_no_hint_about_resuming(self):
        self.assertNotIn("hint", self.apply(plan(OAK, SHRIMP, self.COPPER)))

    def test_applying_over_a_finished_plan_begins_at_the_top(self):
        self.advance(400)
        status = self.apply(plan(OAK, SHRIMP))
        self.assertEqual((status["state"], status["step"]["number"], status["step"]["spentSeconds"]), ("running", 1, 0))

    def test_a_command_that_failed_is_where_the_fixed_plan_goes_on(self):
        self.call("fake", failRun={"sell": "There is no Oak Logs in the bank"})
        self.apply(plan(OAK, SELL, SHRIMP), restart=True)
        self.assertEqual(self.advance(70)["state"], "paused")
        self.call("fake", failRun={"sell": ""})
        self.calls()
        status = self.apply(plan(OAK, {"run": "sell", "with": {"item": "Oak Logs", "quantity": 5}}, SHRIMP))
        self.assertEqual((status["state"], status["step"]["number"]), ("paused", 2))
        self.call("plan_resume")
        self.advance(2)
        self.assertEqual(self.calls(), ['run sell {"item":"Oak Logs","quantity":5}', "start Fishing/Shrimp"])

    def test_a_step_that_was_ending_keeps_ending(self):
        self.call("fake", stunned=True)
        self.advance(40)
        self.apply(plan(OAK, SHRIMP, self.COPPER))
        self.call("fake", stunned=False)
        self.calls()
        self.advance(2)
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])


class RepeatTest(PlanCase):
    def test_a_plan_runs_as_many_rounds_as_it_says(self):
        self.apply(plan(OAK, repeat=2))
        self.assertEqual(self.advance(100)["round"], 2)
        self.assertEqual(self.advance(100)["state"], "finished")
        self.assertEqual(self.calls(), ["start Woodcutting/Oak", "stop"] * 2)

    def test_a_new_round_starts_with_a_clean_sheet(self):
        self.apply(plan(OAK, SHRIMP, repeat=2))
        status = self.advance(200)
        self.assertEqual((status["round"], [s["state"] for s in status["steps"]]), (2, ["current", "waiting"]))

    def test_forever_keeps_going(self):
        self.apply(plan(OAK, repeat="forever"))
        status = self.advance(1000)
        self.assertEqual((status["state"], status["repeat"], status["round"]), ("running", "forever", 17))

    def test_a_round_in_which_nothing_took_time_ends_the_plan(self):
        self.apply(plan({"do": "Woodcutting/Magic", "for": "1m"}, {"run": "eat"}, repeat="forever"))
        status = self.advance(60)
        self.assertEqual((status["state"], status["round"]), ("finished", 1))
        self.assertEqual(self.calls(), ["run eat {}"])


class RestartTest(PlanCase):
    """The clock starts at 2027-01-01 00:00:00; a restarted game is told what time it is."""

    def test_the_plan_goes_on_after_the_game_is_restarted(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(31)
        self.restart(now="2027-01-01T00:00:41Z", running="Woodcutting/Oak")
        status = self.advance(11)
        self.assertEqual((status["state"], status["step"]["name"], status["step"]["spentSeconds"]), ("running", "Woodcutting/Oak", 51))
        self.assertEqual(self.calls(), [])

    def test_a_long_time_away_counts_as_far_as_the_game_makes_up_for_it(self):
        self.apply(plan({"do": "Woodcutting/Oak", "for": "7d"}))
        self.advance(31)
        self.restart(now="2027-01-03T00:00:30Z", running="Woodcutting/Oak")
        self.assertEqual(self.advance(11)["step"]["spentSeconds"], 30 + 86400)

    def test_the_plan_moves_on_when_the_step_ran_out_while_away(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(31)
        self.restart(now="2027-01-01T01:00:00Z", running="Woodcutting/Oak")
        self.advance(12)
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])

    def test_a_game_that_was_just_opened_gets_a_moment_before_the_plan_acts(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(31)
        self.restart(now="2027-01-01T01:00:00Z", running="Woodcutting/Oak")
        self.advance(10)
        self.assertEqual(self.calls(), [])

    def test_how_earlier_steps_ended_is_remembered(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(70)
        self.restart(now="2027-01-01T00:01:20Z", running="Fishing/Shrimp")
        status = self.advance(1)
        self.assertEqual([s["state"] for s in status["steps"]], ["done", "current"])
        self.assertIn("1m", status["steps"][0]["note"])
        self.assertEqual((status["file"], status["appliedAt"][:19]), ("test.yaml", "2027-01-01T00:00:00"))

    def test_a_paused_plan_is_still_paused(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.call("fake", running="Mining/Copper")
        why = self.advance(5)["why"]
        self.restart(now="2027-01-01T05:00:00Z", running="Mining/Copper")
        status = self.advance(100)
        self.assertEqual((status["state"], status["why"], status["step"]["spentSeconds"]), ("paused", why, 10))
        self.assertEqual(self.calls(), [])

    def test_a_finished_plan_is_still_finished(self):
        self.apply(plan(OAK))
        self.advance(70)
        self.restart(now="2027-01-01T05:00:00Z")
        self.assertEqual(self.advance(100)["state"], "finished")
        self.assertEqual(self.calls(), [])

    def test_a_cleared_plan_stays_away(self):
        self.apply(plan(OAK))
        self.call("plan_clear")
        self.restart(now="2027-01-01T05:00:00Z")
        self.assertEqual(self.advance(10)["state"], "none")

    def test_a_command_cut_short_by_a_crash_is_not_run_twice(self):
        self.call("fake", exitOnRun=True)
        self.apply(plan(SELL, OAK))
        with self.assertRaises(BridgeError):
            self.advance(1)
        self.restart(now="2027-01-01T00:05:00Z")
        status = self.advance(5)
        self.assertEqual(status["state"], "paused")
        self.assertIn("sell", status["why"])
        self.assertEqual(self.calls(), [])
        self.call("plan_resume")
        self.advance(10)
        self.assertEqual(self.calls(), [CommandStepTest.RAN, "start Woodcutting/Oak"])

    def saved(self):
        return os.path.join(self.host.state_dir, "plan.json")

    def test_a_saved_plan_that_cannot_be_read_is_set_aside(self):
        self.apply(plan(OAK))
        self.host.stop()
        with open(self.saved(), "w") as f:
            f.write("{ this is not json")
        self.restart(now="2027-01-01T05:00:00Z")
        self.assertEqual(self.advance(10)["state"], "none")
        kept = [name for name in os.listdir(self.host.state_dir) if name.startswith("plan.json.")]
        self.assertEqual(len(kept), 1)
        with open(os.path.join(self.host.state_dir, kept[0])) as f:
            self.assertEqual(f.read(), "{ this is not json")

    def test_a_saved_plan_with_parts_missing_is_set_aside(self):
        """The game must still start: a file this mod cannot use is no reason to lose the bridge."""
        self.apply(plan(OAK, SHRIMP))
        self.advance(5)
        self.host.stop()
        with open(self.saved()) as f:
            good = json.load(f)
        self.assertEqual(good["at"]["state"], "running")   # the cases below break a file that was fine
        cases = {
            "nothing in it": {},
            "no plan": {k: v for k, v in good.items() if k != "plan"},
            "nowhere": {**good, "at": None},
            "a step that is not there": {**good, "at": {**good["at"], "step": 7}},
            "an unknown state": {**good, "at": {**good["at"], "state": "sleeping"}},
            "another version": {**good, "version": 99},
            "not an object": [1, 2, 3],
        }
        for name, state in cases.items():
            with self.subTest(name):
                with open(self.saved(), "w") as f:
                    json.dump(state, f)
                self.restart(now="2027-01-01T05:00:00Z")
                self.assertEqual(self.advance(3)["state"], "none")
                self.assertEqual(self.calls(), [])
                self.assertFalse(os.path.exists(self.saved()))
                self.host.stop()

    def test_a_saved_plan_without_its_notes_still_runs(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(5)
        self.host.stop()
        with open(self.saved()) as f:
            state = json.load(f)
        state["at"]["notes"] = None
        with open(self.saved(), "w") as f:
            json.dump(state, f)
        self.restart(now="2027-01-01T05:00:00Z", running="Woodcutting/Oak")
        self.advance(12)
        self.assertEqual(self.calls(), ["stop", "start Fishing/Shrimp"])

    def test_a_saved_plan_that_breaks_the_rules_is_set_aside(self):
        self.apply(plan(OAK))
        self.host.stop()
        with open(self.saved()) as f:
            state = json.load(f)
        state["plan"]["steps"][0]["for"] = "a fortnight"
        with open(self.saved(), "w") as f:
            json.dump(state, f)
        self.restart(now="2027-01-01T05:00:00Z")
        self.assertEqual(self.advance(10)["state"], "none")
        self.assertEqual(self.calls(), [])


class RecordTest(PlanCase):
    def test_the_applied_file_can_be_shown(self):
        self.apply(plan(OAK))
        shown = self.call("plan_show")
        self.assertEqual((shown["file"], shown["source"]), ("test.yaml", "# the file as written\n"))

    def test_there_is_nothing_to_show_without_a_plan(self):
        with self.assertRaises(BridgeError) as e:
            self.call("plan_show")
        self.assertEqual(e.exception.code, "refused")

    def test_a_limit_that_is_not_a_number_is_a_bad_request(self):
        with self.assertRaises(BridgeError) as e:
            self.call("plan_log", limit="ten")
        self.assertEqual(e.exception.code, "bad_request")

    def history(self):
        folder = os.path.join(self.host.state_dir, "plans")
        texts = []
        for name in sorted(os.listdir(folder)):
            with open(os.path.join(folder, name)) as f:
                texts.append(f.read())
        return texts

    def test_every_applied_file_is_kept(self):
        for version in ("first", "second"):
            self.call("plan_apply", plan=plan(OAK), source=version, file="test.yaml")
        self.assertEqual(self.history(), ["first", "second"])

    def test_a_refused_file_is_not_kept(self):
        self.apply(plan(OAK))
        self.problems(plan({"do": "Mining/Copper"}), "plan_apply")
        self.assertEqual(self.history(), ["# the file as written\n"])

    def test_only_the_last_fifty_applied_files_are_kept(self):
        for version in range(1, 53):
            self.call("plan_apply", plan=plan(OAK), source=f"version {version}", file="test.yaml")
        self.assertEqual(self.history(), [f"version {version}" for version in range(3, 53)])

    def test_the_log_tells_the_story_newest_first(self):
        self.apply(plan(OAK, SELL))
        self.advance(70)
        log = self.call("plan_log")
        self.assertEqual([(e["event"], e.get("step")) for e in log],
                         [("finished", None), ("done", 2), ("done", 1), ("started", 1), ("applied", None)])
        self.assertEqual((log[2]["name"], log[2]["time"][:19]), ("Woodcutting/Oak", "2027-01-01T00:01:01"))
        self.assertIn("1m", log[2]["note"])

    def test_the_log_can_be_cut_short(self):
        self.apply(plan(OAK, SELL))
        self.advance(70)
        self.assertEqual([e["event"] for e in self.call("plan_log", limit=2)], ["finished", "done"])

    def test_the_log_says_why_the_plan_paused_and_that_it_went_on(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.call("fake", running="Mining/Copper")
        self.advance(5)
        self.call("plan_resume")
        log = self.call("plan_log", limit=2)
        self.assertEqual([e["event"] for e in log], ["resumed", "paused"])
        self.assertIn("Copper Ore", log[1]["note"])

    def test_the_log_outlives_the_plan_and_the_game(self):
        self.apply(plan(OAK, SHRIMP))
        self.advance(10)
        self.call("plan_skip")
        self.call("plan_clear")
        self.restart(now="2027-01-01T05:00:00Z")
        self.assertEqual([e["event"] for e in self.call("plan_log")], ["cleared", "skipped", "started", "applied"])

    def test_a_new_round_is_in_the_log(self):
        self.apply(plan(OAK, repeat=2))
        self.advance(65)
        self.assertEqual([e["event"] for e in self.call("plan_log", limit=2)], ["started", "round"])


if __name__ == "__main__":
    unittest.main()
