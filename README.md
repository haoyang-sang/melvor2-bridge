# melvor2-bridge

Plan what a **Melvor Idle 2** character does in a YAML file, and have the game follow it by itself. Read the game and
give it single commands from the command line or an AI agent.

> **Status: early.** It runs in the real game (version 0.11.9-alpha.7): reading, and plans that gather, craft, fight, do
> quests, farm, ranch and buy upgrades. Thieving and Agility steps, buying land and pens, and the in-game plan window have
> only been tested without the game. Back up your save first.

## How it works

```
 you: "get Firemaking to 15"
   |
   v
 coding agent ----writes----> plan.yaml
   |                             |
   | MCP or command line         | melvor2 plan apply
   v                             v
 melvor2 (Python) ---- HTTP, 127.0.0.1 + token ----> MelvorBridge (a mod, inside the game) ----> the game's own functions
                                                       follows the plan, also when no agent is connected
```

The agent plans, and the mod plays. The agent is needed only to write or change the plan.

### The mod

1. [Melvor Mod Loader](https://github.com/falorfrozen-cmd/MelvorModLoader) puts an `override.cfg` next to the game, a
   standard feature of the Godot engine. It makes the game start the loader first. The loader loads the game's own code
   unchanged, and then every DLL in the `mods` folder.
2. `MelvorBridge.dll` is one of those mods. It opens a small web server that only this computer can reach, and writes the
   port and a random token, made on the first start, to `%APPDATA%\MelvorBridge\connection.json`.
3. A command waits in a queue and runs between two frames of the game. The mod then calls the function that the game's own
   button calls, checks that the game did it, and answers with the result or the reason it was refused.
4. About four times a second the mod compares the running step with the plan: is its time up, is a goal reached, did the
   action stop? If so, it starts the next step.
5. The applied plan, its progress and its log are kept in the same folder, so a plan survives a restart of the game.

There are no screenshots or simulated clicks, and the game window can stay in the background. The mod adds no items or
experience and does not edit the save file.

### The coding agent

`melvor2 mcp` is an [MCP](https://modelcontextprotocol.io) server over standard input and output. In Claude Code:

```bash
claude mcp add melvor2 -- melvor2 mcp
```

In any other agent that takes MCP servers, the command is `melvor2` with the argument `mcp`. An agent without MCP can run
the same commands in a shell: both are made from one table, [melvor2/commands.py](melvor2/commands.py), the output is
JSON, and a failed command exits with 1.

When it connects, the agent is told to work on the plan and not on the game. A session goes like this:

1. You name a goal, such as "100 bait, then Firemaking 15".
2. The agent reads what it needs: `status`, `skills`, `actions`, `bank`, `shop`, `quests`.
3. It writes a plan file with its own file tools. [docs/plan-format.md](docs/plan-format.md) is the reference.
4. `plan_check` lists every problem and warning, and changes nothing. The agent corrects the file.
5. `plan_apply` hands the plan to the mod. One problem rejects the whole file, and the old plan goes on.
6. The agent can disconnect. Later, `plan_status` and `plan_log` tell what happened, and why a plan paused.

| Tools | For | Effect |
|---|---|---|
| `status`, `skills`, `actions`, `bank`, `item`, `shop`, `equipment`, `farm`, `compost`, `ranch`, `quests`, `events` | Finding out | None. Marked read-only, so an agent can be allowed to use them freely |
| `plan_check`, `plan_apply`, `plan_status`, `plan_log`, `plan_pause`, `plan_resume`, ... | The normal way to play | The game follows the file. `plan_apply` is marked destructive, because a plan can sell and buy |
| `start`, `stop`, `sell`, `buy`, `equip`, `quest_do`, ... | Exceptions | At once. What cannot be undone, such as `sell`, is marked destructive, so an agent can be made to ask first |

- **The game does not call the agent.** An agent that wants to know when a step is done has to ask, with `plan_status` or
  `wait`.
- **You come first.** When you start something else in the game, the plan pauses, and the agent is told to ask you before
  it resumes.

## Install

1. Install [Melvor Mod Loader](https://www.nexusmods.com/melvoridle2/mods/2).
2. With the .NET 10 SDK, build the mod: `dotnet build mod -c Release -p:GameDir="<game folder>"`
3. Close the game and copy `mod/bin/Release/net10.0/MelvorBridge.dll` to `<game folder>/mods/MelvorBridge/`.
4. Start the game and open a character.
5. `pip install .`, or run `python3 -m melvor2` from this folder. Python 3.10+. Plan files need PyYAML; nothing else
   needs any package.

It works from Windows and from WSL2, where it goes through Windows' `curl.exe`.

## Plans

```yaml
character: Insubordinate
steps:
  - do: Woodcutting/OakTree
    for: 2h
    until:
      level: {Woodcutting: 20}
  - run: sell
    with: {item: Oak Logs, quantity: all}
  - do: Fishing/ShallowPools
    for: 7d
```

```bash
melvor2 plan check plans/example.yaml    # every problem and warning; changes nothing
melvor2 plan apply plans/example.yaml    # the game follows it from now on
melvor2 plan status                      # where it is, and why it paused if it did
```

To change what the game does, edit the file and apply it again: the running step goes on, with its time kept. A step
ends when its time is up or a goal is reached. The plan pauses when you start something else in the game, when the
character dies, and when a command in it fails, and stays paused until you resume it. Time away counts for the step that
was running. The whole format and every rule: [docs/plan-format.md](docs/plan-format.md). In the game, the plan has a
window under **Mods (F1)**.

## Single commands

```bash
melvor2 status
melvor2 actions --skill Woodcutting
melvor2 start Woodcutting/OakTree
melvor2 select_food "Shrimp"
melvor2 guard 40                          # eat below 40% health, stop the action if that is not enough
melvor2 sell "Normal Log" all --dryRun    # show the price, sell nothing
melvor2 wait --skill Mining --level 50 --max_seconds 600
```

`melvor2 --help` lists every command.

## How it behaves

- **Main thread only.** Commands run between frames. One that times out is dropped and never runs later.
- **No blind retries.** The client sends each command once.
- **The game's rules apply.** Locked actions are refused, and a stun has to run out before an action can stop.
- **Locked bank stacks** are never sold, buried, opened or equipped.
- **The guard** covers Combat, Thieving and Agility while the game runs, not the offline calculation. It is off by
  default; a plan with `safety` switches it on.
- **Farm and ranch:** a plan with `upkeep` harvests, replants and waters by itself, and pets animals, repairs pens and
  replaces animals that die, whatever the character is doing.
- **Upgrades:** the same `upkeep` buys a list of shop upgrades and farm plots, each as soon as it is unlocked and
  affordable, and saves its gold for the first of the list.
- **Plans never run during the offline calculation.** After time away the game first adds the missed progress; the plan
  goes on a few seconds later.
- **One error does not stop the bridge.** An error in the game's code pauses the plan and is written to the loader's log.
- **Local only.** The server listens on 127.0.0.1, needs a random token and refuses browser pages. The token is in
  `%APPDATA%\MelvorBridge\connection.json`; any program running as you can read it.

Automation may be against the game's rules, especially for online features. Check before you use it.

## Tests

`python3 -m unittest discover -s tests -t .` needs no game. The server and plan tests need the .NET 10 SDK: they run
the mod's real server and plan engine against a scripted game. PyYAML is needed for the plan file tests.

## Licence

MIT, see [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Not affiliated with Games by Malcs or Jagex.
