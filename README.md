# melvor2-bridge

Plan what a **Melvor Idle 2** character does in a YAML file, and have the game follow it by itself. Read the game and
give it single commands from the command line or an AI agent.

> **Status: early, and run in the real game** (version 0.11.9-alpha.7) for reading and for plans with crafting steps.
> Combat, thieving and agility steps and most single commands have only been tested without the game.
> Back up your save first.

```
plan.yaml --melvor2 plan apply--+
AI agent ---------MCP-----------+-- melvor2 (Python) --HTTP, 127.0.0.1 + token--> MelvorBridge mod --> game
terminal ---------CLI-----------+                                                  (follows the plan)
```

The mod runs inside the game and calls the game's own functions, so there are no screenshots or simulated clicks, and the
game window can stay in the background. The plan is followed by the mod, so nothing else has to stay open.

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
ends when its time is up or a goal is reached. A paused plan stays paused until you resume it. The plan pauses when you start something else in the game, when the
character dies, and when a command in it fails. It survives a game restart, and time away counts for the step that was
running. The whole format and every rule: [docs/plan-format.md](docs/plan-format.md). In the game, the plan has a window
under **Mods (F1)**.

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

`melvor2 --help` lists every command. Output is JSON; a failed command exits with 1.

For Claude Code: `claude mcp add melvor2 -- melvor2 mcp`. The server tells the agent to work through the plan file and
to keep single commands for exceptions.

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
