"""The one list of commands. The CLI and the MCP server are both generated from it."""

S, I, N, B = "string", "integer", "number", "boolean"
QUANTITY = {"type": ["integer", "string"], "description": 'How many, or "all"'}


def p(kind, text):
    return {"type": kind, "description": text}


ITEM = {"item": p(S, "Item id or exact name")}
SEARCH = {"search": p(S, "Part of the name")}
LOCKED = {"includeLocked": p(B, "Also list locked ones")}
PLAN_FILE = {"file": p(S, "Path of the plan file (YAML). A bare name is also looked up in this project's plans folder")}

# name: (description, required parameters, optional parameters, changes the game)
COMMANDS = {
    "status": ("Running action, health, food, enemy, money, bank space, guard, and the plan in short.", {}, {}, False),
    "skills": ("Every skill with level and XP.", {}, {}, False),
    "actions": ("Things the character can do, with costs, products and the id 'start' needs.", {},
                {"skill": p(S, "Only this skill, e.g. Woodcutting or Combat"), **SEARCH, **LOCKED}, False),
    "bank": ("Items in the bank with quantity and price.", {}, SEARCH, False),
    "item": ("One item: price, healing, what makes it and what uses it.", ITEM, {}, False),
    "shop": ("What the shop sells right now.", {}, {**SEARCH, **LOCKED}, False),
    "equipment": ("Worn items, loadouts, prayers and spells.", {}, {}, False),
    "farm": ("Farming plots, when they are ripe, and what can be planted.", {}, {}, False),
    "compost": ("Compost: how much is in the bank, what is on each farm plot, and what the compost bins make and when "
                "it is ready.", {}, {}, False),
    "quests": ("Quests in progress: what the current step wants handed in or done, and how far it is.", {},
               {"quest": p(S, "One quest id, e.g. MQ2"), "all": p(B, "Also locked and finished quests")}, False),
    "events": ("The game's own event log, newest first.", {}, {"limit": p(I, "How many (default 20)")}, False),
    "start": ("Direct control: start an action now. Replaces the running one, and a running plan pauses. "
              "For anything that should run over time, put it in the plan file instead.",
              {"action": p(S, "Id from 'actions', e.g. Woodcutting/OakTree")}, {}, True),
    "stop": ("Direct control: stop the running action now. A running plan pauses.", {}, {}, True),
    "eat": ("Eat the selected food once.", {}, {}, True),
    "select_food": ("Choose the food to eat.", ITEM, {"for": p(S, "Combat, Thieving or Agility (default: all)")}, True),
    "sell": ("Sell from the bank. Cannot be undone; use dryRun to see the price first.",
             {**ITEM, "quantity": QUANTITY}, {"dryRun": p(B, "Only show the price")}, True),
    "bury": ("Bury bones for prayer points.", {**ITEM, "quantity": QUANTITY}, {}, True),
    "open": ("Open containers such as nests.", {**ITEM, "quantity": QUANTITY}, {}, True),
    "buy": ("Buy from the shop. Use dryRun to see the cost first.", {"id": p(S, "Id from 'shop'")},
            {"quantity": p(I, "How many (default 1)"), "dryRun": p(B, "Only show the cost")}, True),
    "equip": ("Wear an item from the bank, or put a tool (gloves, an axe) on the toolbelt of its skill.", ITEM,
              {"slot": p(S, "Slot id from 'equipment'"), "quantity": p(I, "For ammo (default: all)")}, True),
    "unequip": ("Take off what is in a slot.", {"slot": p(S, "Slot id from 'equipment'")}, {}, True),
    "loadout": ("Switch loadout.", {"id": p(S, "Loadout id")}, {}, True),
    "prayer": ("Switch a prayer on or off.", {"id": p(S, "Prayer id")},
               {"enabled": p(B, "true for on, false for off (default: the other way than it is)")}, True),
    "spell": ("Select a spell.", {"id": p(S, "Spell id")}, {}, True),
    "imbue": ("Select an imbuement, which costs runes on every attack. It works only with a weapon of its own element. "
              "'equipment' lists them for the weapon in hand.", {"id": p(S, "Imbuement id, e.g. FractureI, or none")}, {}, True),
    "farm_do": ("Work on farm plots.",
                {"do": p(S, "harvest, water, compost, plant or buy"), "plot": p(S, 'Plot id, or "all"')},
                {"recipe": p(S, "For plant: recipe id from 'farm'")}, True),
    "ranch": ("Ranching land, pens and animals: what there is, what it costs, and how the animals are.", {}, {}, False),
    "ranch_do": ("Work on the ranch: buy land, build or upgrade a pen, add an animal, pet the animals, repair the pen.",
                 {"do": p(S, "buy_land, build, add, pet or repair"), "land": p(S, "Land id from 'ranch', e.g. Land1")},
                 {"with": p(S, "For build: the pen's id. For add: the animal's id.")}, True),
    "quest_do": ("Press what there is to press for a quest: start it, hand in what its step wants, claim its rewards.",
                 {"quest": p(S, "Quest id from 'quests', e.g. MQ2")}, {}, True),
    "select_stance": ("Choose the attack stance of the weapon in hand, and with it the skill that fighting trains. "
                      "'equipment' lists them.", {"stance": p(S, "Stance id, e.g. Block (Defence) or Crush (Strength)")}, {}, True),
    "select_bait": ("Choose the fishing bait to use.", {"item": p(S, "Item id or exact name")}, {}, True),
    "guard": ("Low-health guard for dangerous actions: eats, then stops the action. 0 turns it off. "
              "Resets when the game restarts.",
              {"minHpPercent": p(N, "Health percentage to keep, 0 to 95")},
              {"eat": p(B, "Eat before stopping (default true)")}, True),
    "plan_check": ("Check a plan file against the game: every problem, warnings, and how long it runs. Changes nothing.",
                   PLAN_FILE, {}, False),
    "plan_apply": ("Make a plan file the plan the game follows by itself. All or nothing: a file with a problem "
                   "changes nothing. Goes on in the step that is running when the file still has that step. "
                   "A paused plan stays paused until plan_resume.",
                   PLAN_FILE, {"restart": p(B, "Begin at the first step"),
                               "paused": p(B, "Do not start anything until the plan is resumed")}, True),
    "plan_status": ("The plan being followed: state, current step, time left, how each step ended.", {}, {}, False),
    "plan_pause": ("Stop following the plan. The game keeps doing what it is doing.", {}, {}, True),
    "plan_resume": ("Go on with a paused plan: starts the current step's action again, with the time it had left.",
                    {}, {}, True),
    "plan_skip": ("End the current step now and go on with the next.", {}, {}, True),
    "plan_clear": ("Forget the plan. The game keeps doing what it is doing.", {}, {}, True),
    "plan_log": ("What the plan did and when, newest first.", {}, {"limit": p(I, "How many (default 30)")}, False),
    "plan_show": ("The plan file as it was applied.", {}, {}, False),
    "wait": ("Watch until a goal is met, the action changes or time is up. Changes nothing.", {},
             {"skill": p(S, "With level"), "level": p(I, "Skill level to reach"), "item": p(S, "With quantity"),
              "quantity": p(I, "Amount in the bank to reach"),
              "hp_below": p(N, "Return when health falls below this percentage"),
              "max_seconds": p(N, "Default 60")}, False),
}


def run(client, name, args):
    if name == "wait":
        return client.wait(**args)
    if name in ("plan_check", "plan_apply"):
        from . import plans  # here, so that only plan files need PyYAML
        args = dict(args)
        data, text, path = plans.load(args.pop("file"))
        return client.call(name, plan=data, source=text, file=path, **args)
    return client.call(name, **args)
