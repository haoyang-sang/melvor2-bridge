"""Farms and animals looked after beside a plan's steps, on the mod's real plan engine and a scripted game.

The scripted farm knows the crops Potato and Onion (Allotments; Onion is locked until a test unlocks it) and Penril
(Herbs), and Mulch (Compost Bins), each planted with one of its own seed. The scripted ranch knows Sheep (1000 gold) and Chicken (100 gold).
"""
import unittest

from melvor2 import BridgeError
from tests.host import HAVE_DOTNET
from tests.test_plan_runner import OAK, PlanCase, plan

LONG = {**OAK, "for": "1h"}


@unittest.skipUnless(HAVE_DOTNET, "needs the .NET SDK")
class UpkeepCase(PlanCase):
    def work(self, seconds=6):
        """What upkeep asked of the game in the next seconds, without what the steps asked."""
        self.calls()
        self.status = self.advance(seconds)
        return [c for c in self.calls() if c.split()[0] in ("harvest", "plant", "water", "compost", "pet", "repair", "add", "buy")]

    def farm(self, plots, **fake):
        self.call("fake", plots=plots, **fake)


class FarmTest(UpkeepCase):
    def test_a_ripe_plot_is_harvested_replanted_and_watered(self):
        self.farm({"A1": {"crop": "Potato", "state": "ripe"}}, items={"Potato Seed": 5})
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.assertEqual(self.work(), ["harvest A1", "plant A1 Potato", "water A1"])
        self.assertEqual(self.work(60), [])
        self.assertEqual(self.status["step"]["name"], "Woodcutting/Oak")
        self.farm({"A1": {"state": "ripe"}})
        self.assertEqual(self.work(), ["harvest A1", "plant A1 Potato", "water A1"])

    def test_the_first_crop_of_the_list_that_can_be_planted_is_planted(self):
        self.farm({"A1": {"state": "empty"}, "A2": {"state": "empty"}, "A3": {"state": "empty"}}, items={"Potato Seed": 1, "Onion Seed": 1})
        self.apply(plan(LONG, upkeep={"farm": {"plant": {"Allotments": ["Onion", "Potato"]}, "water": False}}))
        self.assertEqual(self.work(), ["plant A1 Potato"])
        self.assertIn("Allotments", self.status["upkeep"]["needs"][0])
        self.farm({}, crops={"Onion": {"unlocked": True}})
        self.assertEqual(self.work(), ["plant A2 Onion"])

    def test_an_empty_plot_nobody_planned_for_is_left_alone(self):
        self.farm({"H1": {"category": "Herbs", "state": "empty"}}, items={"Penril Seed": 5})
        self.apply(plan(LONG, upkeep={"farm": {"plant": {"Allotments": "Potato"}}}))
        self.assertEqual(self.work(), [])
        self.assertEqual(self.status["upkeep"]["needs"], [])

    def test_compost_goes_on_before_planting_while_there_is_any(self):
        self.farm({"A1": {"state": "empty"}, "A2": {"state": "empty"}}, items={"Potato Seed": 5, "Compost": 1})
        self.apply(plan(LONG, upkeep={"farm": {"plant": {"Allotments": "Potato"}, "water": False, "compost": "Compost"}}))
        self.assertEqual(self.work(), ["compost A1 Compost", "plant A1 Potato", "plant A2 Potato"])

    def test_compost_is_tracked(self):
        self.farm({"A1": {"state": "empty"}, "A2": {"state": "empty"}}, items={"Potato Seed": 5, "Compost": 2})
        self.apply(plan(LONG, upkeep={"farm": {"plant": {"Allotments": "Potato"}, "compost": "Compost"}}))
        self.work()
        compost = self.status["upkeep"]["compost"]
        self.assertEqual((compost["use"], compost["left"], compost["on"]), ("Compost", 0, {"A1": "Compost", "A2": "Compost"}))
        self.assertEqual(self.status["upkeep"]["needs"], ["Compost: no Compost left in the bank"])
        self.farm({}, items={"Compost": 3})
        self.work()
        self.assertEqual((self.status["upkeep"]["compost"]["left"], self.status["upkeep"]["needs"]), (3, []))

    def test_a_compost_bin_is_tracked_emptied_and_filled_again(self):
        self.farm({"C1": {"category": "Compost Bins", "crop": "Mulch", "state": "growing", "minutesLeft": 90}}, items={"Mulch Seed": 1})
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.assertEqual(self.work(), [])
        compost = self.status["upkeep"]["compost"]
        self.assertEqual((compost["use"], compost["left"], compost["on"]), (None, None, {}))
        self.assertEqual(compost["bins"], [{"id": "C1", "making": "Mulch", "ready": False, "readyInMinutes": 90}])
        self.farm({"C1": {"state": "ripe", "minutesLeft": None}})
        self.assertEqual(self.work(), ["harvest C1", "plant C1 Mulch"])
        self.farm({"C1": {"state": "ripe"}})
        self.assertEqual(self.work(), ["harvest C1"])
        self.assertEqual(self.status["upkeep"]["compost"]["bins"], [{"id": "C1", "making": None, "ready": False, "readyInMinutes": None}])
        self.assertIn("Compost Bins: nothing to plant", self.status["upkeep"]["needs"][0])

    def test_a_farm_that_cannot_be_read_does_not_break_the_status(self):
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.farm({}, brokenFarm="no farm today")
        self.work()
        self.assertEqual((self.status["state"], self.status["upkeep"]["compost"]), ("running", None))

    def test_a_refusal_is_reported_and_not_tried_again_at_once(self):
        self.farm({"A1": {"crop": "Potato", "state": "ripe"}}, items={"Potato Seed": 5}, failTend={"harvest": "the bank is full"})
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.assertEqual(self.work(60), ["harvest A1"])
        self.assertIn("the bank is full", self.status["upkeep"]["needs"][0])
        self.assertEqual(self.status["state"], "running")
        self.farm({}, failTend={"harvest": ""})
        self.assertEqual(self.work(300), ["harvest A1", "plant A1 Potato", "water A1"])
        self.assertEqual(self.status["upkeep"]["needs"], [])

    def test_what_was_done_and_what_is_needed_is_logged_once(self):
        self.farm({"A1": {"crop": "Potato", "state": "ripe"}, "A2": {"crop": "Potato", "state": "ripe"}}, items={"Potato Seed": 1})
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.work(60)
        notes = [e["note"] for e in reversed(self.call("plan_log")) if e["event"].startswith("upkeep")]
        self.assertEqual(len(notes), 2)
        self.assertIn("harvested Potato (A1, A2)", notes[0])
        self.assertIn("Potato Seed", notes[1])


class RanchTest(UpkeepCase):
    def test_animals_are_petted_and_pens_repaired(self):
        self.call("fake", pens={"Land1": {"takes": ["Sheep"], "room": 1, "animals": {"Sheep": 1}, "maintenance": 0.95, "wantPets": 1}})
        self.apply(plan(LONG, upkeep={"ranch": True}))
        self.assertEqual(self.work(60), ["pet Land1"])
        self.call("fake", pens={"Land1": {"maintenance": 0.89}})
        self.assertEqual(self.work(60), ["repair Land1"])

    def test_missing_animals_are_bought_but_not_with_the_gold_to_keep(self):
        self.call("fake", gold=2500, pens={"Land1": {"takes": ["Chicken"], "room": 5}, "Land2": {"takes": ["Sheep"], "room": 3}})
        self.apply(plan(LONG, upkeep={"ranch": {"animals": {"Sheep": 2}, "keep_gold": 1000}}))
        self.assertEqual(self.work(60), ["add Land2 Sheep"])
        self.assertIn("gold", self.status["upkeep"]["needs"][0])
        self.call("fake", gold=2000)
        self.assertEqual(self.work(60), ["add Land2 Sheep"])
        self.assertEqual(self.work(60), [])
        self.call("fake", gold=5000, pens={"Land2": {"animals": {"Sheep": 1}, "room": 2}})   # one died of old age
        self.assertEqual(self.work(60), ["add Land2 Sheep"])

    def test_no_pen_with_room_is_said(self):
        self.call("fake", gold=9000)
        self.apply(plan(LONG, upkeep={"ranch": {"animals": {"Sheep": 1}}}))
        self.assertEqual(self.work(), [])
        self.assertIn("Sheep", self.status["upkeep"]["needs"][0])


class UpgradesTest(UpkeepCase):
    def shop(self, gold=None, **purchases):
        self.call("fake", purchases=purchases, **({} if gold is None else {"gold": gold}))

    def buying(self, *what, **settings):
        self.apply(plan(LONG, upkeep={"upgrades": {"buy": list(what), **settings}}))

    def states(self):
        return {u["id"]: u["state"] for u in self.status["upkeep"]["upgrades"]}

    def test_an_upgrade_is_bought_once_as_soon_as_it_is_unlocked_and_affordable(self):
        self.shop(500, Reel={"gold": 1000, "unlocked": False})
        self.buying("Reel")
        self.assertEqual((self.work(), self.states(), self.status["upkeep"]["needs"]), ([], {"Reel": "locked"}, []))
        self.shop(Reel={"unlocked": True})
        self.assertEqual((self.work(), self.states()), ([], {"Reel": "costs 1000 gold"}))
        self.assertEqual(self.status["upkeep"]["needs"], ["Reel: costs 1000 gold"])
        self.shop(1000)
        self.assertEqual((self.work(60), self.states()), (["buy Reel"], {"Reel": "bought"}))
        self.assertEqual(self.status["upkeep"]["needs"], [])
        self.assertIn("bought Reel", self.call("plan_log")[0]["note"] + self.call("plan_log")[1]["note"])

    def test_gold_is_saved_for_the_first_of_the_list(self):
        self.shop(1200, Plot={"gold": 1000}, Reel={"gold": 300}, Pole={"gold": 100})
        self.buying("Plot", "Reel", "Pole", keep_gold=300)
        self.assertEqual(self.work(60), [])                         # 1200 - 1000 leaves less than 300, and the others wait for it
        self.shop(1450)
        self.assertEqual(self.work(60), ["buy Plot"])
        self.assertEqual(self.states(), {"Plot": "bought", "Reel": "costs 300 gold", "Pole": "costs 100 gold"})
        self.shop(750)
        self.assertEqual(self.work(60), ["buy Reel", "buy Pole"])

    def test_what_is_locked_or_lacks_materials_holds_nothing_up(self):
        self.shop(500, Plot={"gold": 400, "unlocked": False}, Reel={"gold": 400, "missing": "Steel Bar"}, Pole={"gold": 400})
        self.buying("Plot", "Reel", "Pole")
        self.assertEqual(self.work(60), ["buy Pole"])
        self.assertEqual(self.states(), {"Plot": "locked", "Reel": "not enough Steel Bar", "Pole": "bought"})
        self.assertEqual(self.status["upkeep"]["needs"], ["Reel: not enough Steel Bar"])

    def test_a_refusal_is_reported(self):
        self.call("fake", failTend={"buy": "the shop is closed"})
        self.shop(500, Reel={"gold": 100})
        self.buying("Reel")
        self.assertEqual(self.work(60), ["buy Reel"])
        self.assertIn("the shop is closed", self.status["upkeep"]["needs"][0])

    def test_a_bad_list_is_refused(self):
        self.shop(Reel={"gold": 100}, Feed={"gold": 1, "once": False})
        for place, upgrades in (("upkeep.upgrades", True), ("upkeep.upgrades", {}), ("upkeep.upgrades.buy", {"buy": "Reel"}), ("upkeep.upgrades.buy", {"buy": []}),
                                ("upkeep.upgrades.buy", {"buy": ["Yacht"]}), ("upkeep.upgrades.buy", {"buy": ["Feed"]}),
                                ("upkeep.upgrades.keep_gold", {"buy": ["Reel"], "keep_gold": -1}), ("upkeep.upgrades.sell", {"buy": ["Reel"], "sell": True})):
            with self.subTest(place, upgrades=upgrades):
                self.assertIn(place, self.problems(plan(OAK, upkeep={"upgrades": upgrades})))


class WhenTest(UpkeepCase):
    RIPE = {"A1": {"crop": "Potato", "state": "ripe"}}
    WORK = ["harvest A1", "plant A1 Potato", "water A1"]

    def setUp(self):
        super().setUp()
        self.call("fake", items={"Potato Seed": 50})

    def test_it_goes_on_when_the_plan_is_finished_or_paused_itself(self):
        self.apply(plan({**OAK, "for": "10s"}, upkeep={"farm": True}))
        self.assertEqual(self.advance(20)["state"], "finished")
        self.farm(self.RIPE)
        self.assertEqual(self.work(), self.WORK)
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.advance(3)
        self.call("fake", running="Fishing/Shrimp")
        self.assertEqual(self.advance(3)["state"], "paused")
        self.farm(self.RIPE)
        self.assertEqual(self.work(), self.WORK)

    def test_a_pause_by_hand_stops_it_until_the_plan_is_resumed(self):
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.call("plan_pause")
        self.farm(self.RIPE)
        self.assertEqual(self.work(30), [])
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.assertEqual(self.work(30), [])
        self.restart(plots=self.RIPE, items={"Potato Seed": 50})
        self.assertEqual(self.work(30), [])
        self.call("plan_resume")
        self.assertEqual(self.work(), self.WORK)

    def test_it_does_nothing_without_a_plan_or_for_another_character(self):
        self.farm(self.RIPE)
        self.assertEqual(self.work(), [])
        self.apply(plan(LONG))
        self.assertEqual(self.work(), [])
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.call("plan_clear")
        self.assertEqual(self.work(), [])
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.call("fake", character="Somebody Else")
        self.assertEqual(self.work(30), [])

    def test_it_waits_until_the_game_has_caught_up_with_time_away(self):
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.advance(3)
        self.farm(self.RIPE)
        self.advance(600, step=600)
        self.assertEqual(self.work(7), [])
        self.assertEqual(self.work(10), self.WORK)

    def test_an_error_in_the_game_does_not_stop_the_steps(self):
        self.farm(self.RIPE, brokenFarm="farm broke")
        self.apply(plan(LONG, upkeep={"farm": True}))
        self.work(30)
        self.assertEqual(self.status["state"], "running")
        self.assertIn("farm broke", self.status["upkeep"]["needs"][0])


class UpkeepCheckTest(UpkeepCase):
    def test_each_mistake_is_reported_at_its_place(self):
        for place, upkeep in (("upkeep", True), ("upkeep", {}), ("upkeep.fish", {"fish": True}), ("upkeep.farm", {"farm": "yes"}),
                              ("upkeep.farm.pick", {"farm": {"pick": True}}), ("upkeep.farm.water", {"farm": {"water": "often"}}),
                              ("upkeep.farm.compost", {"farm": {"compost": "Gold Dust"}}), ("upkeep.farm.plant", {"farm": {"plant": "Potato"}}),
                              ("upkeep.farm.plant.Trees", {"farm": {"plant": {"Trees": "Potato"}}}),
                              ("upkeep.farm.plant.Herbs", {"farm": {"plant": {"Herbs": "Potato"}}}),
                              ("upkeep.farm.plant.Herbs", {"farm": {"plant": {"Herbs": []}}}),
                              ("upkeep.ranch.pet", {"ranch": {"pet": 1}}), ("upkeep.ranch.keep_gold", {"ranch": {"keep_gold": -1}}),
                              ("upkeep.ranch.animals", {"ranch": {"animals": ["Sheep"]}}),
                              ("upkeep.ranch.animals.Dragon", {"ranch": {"animals": {"Dragon": 1}}}),
                              ("upkeep.ranch.animals.Sheep", {"ranch": {"animals": {"Sheep": 0}}})):
            with self.subTest(place, upkeep=upkeep):
                self.assertIn(place, self.problems(plan(OAK, upkeep=upkeep)))

    def test_a_good_one_is_accepted(self):
        self.check(plan(OAK, upkeep={"farm": {"plant": {"allotments": ["Onion", "Potato"]}, "compost": "Compost"},
                                     "ranch": {"animals": {"sheep": 2}, "keep_gold": 5000, "pet": True, "repair": False}}))


if __name__ == "__main__":
    unittest.main()
