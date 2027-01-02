# Plan files

A plan is a YAML file that says what the character does and for how long. You apply it once; the mod inside the game
then follows it by itself, with the terminal, WSL and any AI agent closed.

```
edit the file  ->  melvor2 plan check FILE  ->  melvor2 plan apply FILE  ->  melvor2 plan status / plan log
```

Direct commands (`melvor2 start`, `stop`, `sell` ...) still work and act at once. They are for exceptions.

## The file

```yaml
character: Insubordinate        # required: the plan only runs while this character is open
goal: Woodcutting 30, then food for combat    # optional, free text, for people
repeat: 1                       # optional: a number of rounds (1 to 10000), or forever
safety:
  min_health: 50                # required when a step is Combat, Thieving or Agility; 0 to 95, 0 = off
upkeep:                         # optional: farms and animals, looked after beside the steps
  farm: true
  ranch: true
steps:                          # 1 to 200 steps, followed from the top
  - do: Woodcutting/OakTree     # an action id from `melvor2 actions`
    for: 2h                     # required: the longest the step may take
    until:                      # optional: the step ends early when ANY of these is reached
      level: {Woodcutting: 30}
      have: {Oak Logs: 2000}
  - run: sell                   # a one-off command, run once
    with: {item: Oak Logs, quantity: all}
  - do: Combat/GolbinForest/MindGolbin
    for: 45m
    name: golbins               # optional, 1 to 60 characters, unique in the file
    if_fails: pause             # optional: skip or pause
```

### `do` steps: an action, for a time

| Key | |
|---|---|
| `do` | Action id, as `melvor2 actions` lists them (`--skill Woodcutting`, `--search oak`, `--includeLocked`). |
| `for` | `45s`, `30m`, `2h`, `1h30m`, `2d 12h`. From 10 seconds to 7 days. A bare number is refused: write the unit. |
| `until` | `level: {Skill: level}`, `have: {Item: quantity}` and/or `quest: MQ2/3` (the third step of quest MQ2; `MQ2` alone is the whole quest). `have` counts what is in the bank. Any one that is reached ends the step. |
| `name` | What the step is called in the status and the log. Left out, it is the action id (`Mining/Copper`, then `Mining/Copper#2` for a second one). |
| `if_fails` | What to do when the step cannot start (locked, materials missing): `skip` (default) or `pause`. |

Hunting needs traps in the bank. When none is chosen for the animal, or the chosen kind has run out, the step takes the
best kind that is there.

### `run` steps: a command, once

| `run` | `with` |
|---|---|
| `select_food` | `item`, optional `for` (Combat, Thieving or Agility) |
| `eat` | nothing |
| `sell`, `bury`, `open` | `item`, `quantity` (a number or `all`) |
| `buy` | `id` (from `melvor2 shop`), optional `quantity` |
| `equip` | `item`, optional `slot`, optional `quantity`. Tools (gloves, axes) go on the toolbelt of their skill |
| `unequip` | `slot` |
| `loadout`, `spell` | `id` |
| `imbue` | `id`: an imbuement such as `FractureI`, or `none`. It works only with a weapon of its own element (Fracture: an Earth wand or staff) and costs runes on every attack |
| `prayer` | `id`, `enabled` (true or false) |
| `farm_do` | `do` (harvest, water, compost, plant or buy), `plot` (an id or `all`), `recipe` for plant |
| `ranch_do` | `do` (buy_land, build, add, pet or repair), `land` (an id from `melvor2 ranch`), `with`: the pen to build or upgrade to, or the animal to add |
| `quest_do` | `quest` (an id from `melvor2 quests`): starts it (and hands in what its first step wants), hands in what its step wants from the bank, or claims its rewards |
| `select_bait` | `item`: the fishing bait to use |
| `select_stance` | `stance`: of the weapon in hand, as `melvor2 equipment` lists them. Stab trains Attack, Slash Attack and Strength, Crush Strength, Block Defence |

`if_fails` for a `run` step is `pause` by default: a plan that could not sell or equip something stops and says so.
Write `if_fails: skip` when the command is allowed to fail. `sell`, `bury`, `open` and `buy` cannot be undone, and a
bank stack you locked in the game is never touched.

### Safety

With `safety: {min_health: 50}` the mod watches the character's health during Combat, Thieving and Agility: below 50%
it eats the selected food, and when that is not enough it stops the action, which pauses the plan. Select food first
(`run: select_food`), or safety can only stop. The setting holds while the plan is running or paused, and is given back
as soon as the game is started again. A plan with a dangerous step and no `safety` is refused; `min_health: 0` says you
want none. Safety does not act while the game is working out offline progress.

### Upkeep: farms, animals and upgrades

Crops, animals and the shop do not need the character, so they are looked after beside the steps, every few seconds:

```yaml
upkeep:
  farm:                         # or just `farm: true` for the defaults
    plant:                      # by kind of plot: a crop, or a list with the best one first
      Allotments: [Strawberry, Onion, Potato]
    water: true                 # default true
    compost: Compost            # optional: put this (or Fertiliser ...) on an empty plot before planting, while there is any
  ranch:                        # or just `ranch: true`
    pet: true                   # default true
    repair: true                # default true: repairs a pen that is down to 90%
    animals: {Sheep: 2}         # optional: have this many; buys what is missing, also when one dies of old age
    keep_gold: 5000             # optional: buying an animal never leaves less than this
  upgrades:
    buy: [Tree1, SteelReel]     # ids of shop upgrades and farm plots, the most important first
    keep_gold: 1000             # optional: buying one never leaves less than this
```

- **Farm:** a ripe plot is harvested, then planted again with the first crop of its list that is unlocked and has
  seeds. A kind of plot that is not listed gets the crop it had. An empty plot with neither is left alone.
- **Compost bins** are plots too: `Compost Bins: Compost` under `plant` empties a bin when it is ready (24 hours) and
  fills it again (200 Onions for 15 Compost). A bin that is not listed gets what it had. `plan status` shows under
  `upkeep.compost` what is left of the compost in use, which plots have some on, and when each bin is ready; the
  `compost` command shows the same without a plan, with all compost in the bank.
- **Ranch:** products come by themselves, once an hour. Land and pens are not bought by upkeep: use `ranch_do` steps.
- **Upgrades:** each one is bought once, as soon as it is unlocked and there is enough for it. One that is only short of
  gold is saved for: what comes after it in the list must leave its price. One that is locked or lacks materials holds
  nothing up; let the steps make the materials. `plan status` shows under `upkeep.upgrades` where each one stands.
- **When:** while the game is open and the plan is applied: also during a pause the plan made itself, and after its
  last step. `plan pause` (or Pause in the game) rests upkeep too, until `plan resume`. `plan clear` ends it. What
  ripened while the game was closed is harvested once the game is open again and has caught up.
- **What it did** is in `plan log` (`upkeep`), and what it lacks (seeds, gold, bank space) in `plan status` under
  `upkeep.needs`. It never stops the steps. When the game refuses something, it tries again after 5 minutes.

## How a plan runs

| What happens | What the plan does |
|---|---|
| The step's time is up, or a goal is reached | Stops the action and starts the next step |
| A crafting step stops because the materials ran out | The step ends; next step |
| A `do` step cannot start | Skipped, and noted in the log (`if_fails: pause` pauses instead) |
| A `run` command fails | The plan pauses (`if_fails: skip` goes on) |
| Another action is started, in the game or with `melvor2 start` | The plan pauses |
| The game's own Auto Slayer moves the fight to a new enemy after a finished slayer task | The plan goes back to its step's enemy, and notes it in the log |
| The action stops for another reason: death, safety, a full bank, Stop pressed | The plan pauses and says why |
| The character is stunned and cannot stop | Tried again until it can; never forced. After 5 minutes the plan pauses |
| The fight is paused in the game | The plan waits. The step's clock stops until the fight goes on |
| The game is closed, on its menu, or the PC is asleep | The time away counts for the step that was running, up to what the game makes up for (24 hours). Steps change only when the game is open again |
| Another character is open | The plan waits and touches nothing |
| The last step is done | The action is stopped. The plan is finished, or the next round starts |

Things to know:

- **Pause** leaves the game alone: the action keeps running and the step's clock stops. **Resume** starts the step's
  action again with the time it had left. **Skip** ends the current step now.
- **A finished plan leaves the character idle.** End with a long, safe step (up to `7d`), or use `repeat: forever`.
- **After time away the plan waits about ten seconds** before it does anything, so that the game can first add the
  progress for the missed time to the action that was running.
- **After the PC wakes from sleep** the game itself waits until its window has the focus before it goes on, and so
  does the plan.
- **`repeat`**: a round in which no step took any time ends the plan, so a plan with nothing left to do cannot spin.
- **Characters are told apart by name.** Two characters with the same name look the same to a plan.

## Changing a plan that is running

Edit the file, then `melvor2 plan apply FILE` again. Nothing changes before that.

- **All or nothing.** A file with a problem is refused with every problem listed, and the running plan carries on.
- **The running step goes on** when the new file still has a step with the same name and the same action: its clock is
  kept and its action is not interrupted. Steps before it count as skipped. Otherwise the plan begins at the top.
  Give a `name` to steps that use the same action more than once, so that an edit cannot mix them up.
- **A paused plan stays paused**, whatever is applied over it, also with `--restart`. Only `melvor2 plan resume` or the
  Resume button in the game starts it again, so a new file never takes the game back from someone who is playing.
- `--restart` begins at the top whatever is running. `--paused` applies the file without starting anything.

## Commands

| | |
|---|---|
| `melvor2 plan check FILE` | Every problem, warnings, and how long the plan takes. Changes nothing. Needs the game running with the character open, because ids are checked against the game. |
| `melvor2 plan apply FILE [--restart] [--paused]` | Check, then follow this plan. |
| `melvor2 plan status` | State (`running`, `paused`, `waiting`, `finished`, `none`), the current step with its time left, how each step ended. |
| `melvor2 plan pause` / `resume` / `skip` | |
| `melvor2 plan clear` | Forget the plan. The game keeps doing what it is doing. |
| `melvor2 plan log [--limit N]` | What the plan did and when, newest first. |
| `melvor2 plan show` | The file as it was applied. |

`FILE` is a path, or the name of a file in this project's `plans/` folder. `melvor2 status` shows the plan in short.
In the game, **Mods (F1) > Plan (MelvorBridge)** shows the same and has Pause, Resume and Skip buttons.

## Writing the YAML

- Text that YAML would read as something else needs quotes: a name that is a number (`"007"`), or `yes`, `no`, `on`,
  `off`, `null`. A key given twice, a key that is not text, and references (`&name`, `*name`) are refused.
- A file is at most 64 KB.

## What the mod keeps

In `%APPDATA%\MelvorBridge`: `plan.json` (the plan and where it is, so that a restarted game goes on with it),
`plan-log.jsonl` (the log) and `plans\` (the last 50 files that were applied). Nothing is written to the game's saves.
