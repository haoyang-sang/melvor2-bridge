"""The one list of commands. The CLI and the MCP server are both generated from it."""

S, I, N, B = "string", "integer", "number", "boolean"
QUANTITY = {"type": ["integer", "string"], "description": 'How many, or "all"'}


def p(kind, text):
    return {"type": kind, "description": text}


ITEM = {"item": p(S, "Item id or exact name")}
SEARCH = {"search": p(S, "Part of the name")}
LOCKED = {"includeLocked": p(B, "Also list locked ones")}

# name: (description, required parameters, optional parameters, changes the game)
COMMANDS = {
    "status": ("Running action, health, food, enemy, money, bank space and guard.", {}, {}, False),
    "skills": ("Every skill with level and XP.", {}, {}, False),
    "actions": ("Things the character can do, with costs, products and the id 'start' needs.", {},
                {"skill": p(S, "Only this skill, e.g. Woodcutting or Combat"), **SEARCH, **LOCKED}, False),
    "bank": ("Items in the bank with quantity and price.", {}, SEARCH, False),
    "item": ("One item: price, healing, what makes it and what uses it.", ITEM, {}, False),
    "shop": ("What the shop sells right now.", {}, {**SEARCH, **LOCKED}, False),
    "equipment": ("Worn items, loadouts, prayers and spells.", {}, {}, False),
    "farm": ("Farming plots and what can be planted.", {}, {}, False),
    "events": ("The game's own event log, newest first.", {}, {"limit": p(I, "How many (default 20)")}, False),
    "start": ("Start an action. Replaces the running one.",
              {"action": p(S, "Id from 'actions', e.g. Woodcutting/Oak")}, {}, True),
    "stop": ("Stop the running action.", {}, {}, True),
    "eat": ("Eat the selected food once.", {}, {}, True),
    "select_food": ("Choose the food to eat.", ITEM, {"for": p(S, "Combat, Thieving or Agility (default: all)")}, True),
    "sell": ("Sell from the bank. Cannot be undone; use dryRun to see the price first.",
             {**ITEM, "quantity": QUANTITY}, {"dryRun": p(B, "Only show the price")}, True),
    "bury": ("Bury bones for prayer points.", {**ITEM, "quantity": QUANTITY}, {}, True),
    "open": ("Open containers such as nests.", {**ITEM, "quantity": QUANTITY}, {}, True),
    "buy": ("Buy from the shop. Use dryRun to see the cost first.", {"id": p(S, "Id from 'shop'")},
            {"quantity": p(I, "How many (default 1)"), "dryRun": p(B, "Only show the cost")}, True),
    "equip": ("Wear an item from the bank.", ITEM,
              {"slot": p(S, "Slot id from 'equipment'"), "quantity": p(I, "For ammo (default: all)")}, True),
    "unequip": ("Take off what is in a slot.", {"slot": p(S, "Slot id from 'equipment'")}, {}, True),
    "loadout": ("Switch loadout.", {"id": p(S, "Loadout id")}, {}, True),
    "prayer": ("Switch a prayer on or off.", {"id": p(S, "Prayer id")}, {}, True),
    "spell": ("Select a spell.", {"id": p(S, "Spell id")}, {}, True),
    "farm_do": ("Work on farm plots.",
                {"do": p(S, "harvest, water, compost, plant or buy"), "plot": p(S, 'Plot id, or "all"')},
                {"recipe": p(S, "For plant: recipe id from 'farm'")}, True),
    "guard": ("Low-health guard for dangerous actions: eats, then stops the action. 0 turns it off. "
              "Resets when the game restarts.",
              {"minHpPercent": p(N, "Health percentage to keep, 0 to 95")},
              {"eat": p(B, "Eat before stopping (default true)")}, True),
    "wait": ("Watch until a goal is met, the action changes or time is up. Changes nothing.", {},
             {"skill": p(S, "With level"), "level": p(I, "Skill level to reach"), "item": p(S, "With quantity"),
              "quantity": p(I, "Amount in the bank to reach"),
              "hp_below": p(N, "Return when health falls below this percentage"),
              "max_seconds": p(N, "Default 60")}, False),
}


def run(client, name, args):
    return client.wait(**args) if name == "wait" else client.call(name, **args)
