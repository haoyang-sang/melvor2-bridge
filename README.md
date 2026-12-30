# melvor2-bridge

Read and control **Melvor Idle 2** from the command line or an AI agent.

> **Status: not yet tested inside the running game.** The mod compiles against game version 0.11.9-alpha.7, and its
> server, queue, client, CLI and MCP server are tested. The game commands themselves are untested. Back up your save first.

```
AI agent --MCP--+
                +-- melvor2 (Python) --HTTP, 127.0.0.1 + token--> MelvorBridge mod --> game
terminal --CLI--+
```

The mod runs inside the game and calls the game's own functions, so there are no screenshots or simulated clicks, and the
game window can stay in the background.

## Install

1. Install [Melvor Mod Loader](https://www.nexusmods.com/melvoridle2/mods/2).
2. With the .NET 10 SDK, build the mod: `dotnet build mod -c Release -p:GameDir="<game folder>"`
3. Close the game and copy `mod/bin/Release/net10.0/MelvorBridge.dll` to `<game folder>/mods/MelvorBridge/`.
4. Start the game and open a character.
5. `pip install .`, or run `python3 -m melvor2` from this folder. Python 3.10+, no other packages.

It works from Windows and from WSL2, where it goes through Windows' `curl.exe`.

## Use

```bash
melvor2 status
melvor2 actions --skill Woodcutting
melvor2 start Woodcutting/Oak
melvor2 select_food "Shrimp"
melvor2 guard 40                          # eat below 40% health, stop the action if that is not enough
melvor2 sell "Normal Log" all --dryRun    # show the price, sell nothing
melvor2 wait --skill Mining --level 50 --max_seconds 600
```

`melvor2 --help` lists every command. Output is JSON; a failed command exits with 1.

For Claude Code: `claude mcp add melvor2 -- melvor2 mcp`

## How it behaves

- **Main thread only.** Commands run between frames. One that times out is dropped and never runs later.
- **No blind retries.** The client sends each command once.
- **The game's rules apply.** Locked actions are refused, and a stun has to run out before an action can stop.
- **Locked bank stacks** are never sold, buried, opened or equipped.
- **The guard** covers Combat, Thieving and Agility while the game runs, not the offline calculation. It is off by default.
- **Local only.** The server listens on 127.0.0.1, needs a random token and refuses browser pages. The token is in
  `%APPDATA%\MelvorBridge\connection.json`; any program running as you can read it.

Automation may be against the game's rules, especially for online features. Check before you use it.

## Tests

`python3 -m unittest discover -s tests -t .` needs no game. The server tests need the .NET 10 SDK.

## Licence

MIT, see [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Not affiliated with Games by Malcs or Jagex.
