"""A minimal MCP server (JSON-RPC, one message per line on stdin/stdout)."""
import json
import os
import sys

from . import __version__, plans
from .client import BridgeError, Client
from .commands import COMMANDS, run

PROTOCOLS = ("2025-06-18", "2025-03-26", "2024-11-05")
IRREVERSIBLE = ("sell", "bury", "open", "buy", "plan_apply")   # a plan may sell, bury, open and buy

INSTRUCTIONS = """\
This server plays Melvor Idle 2 through a plan: a YAML file that lists what the character does and for how long. \
The game follows the applied plan by itself, also when nobody is connected, so work on the plan and not on the game.

Write or edit the plan file with your file tools, check it with plan_check, apply it with plan_apply, and read \
plan_status and plan_log to see how it went. plan_show returns the file in use. To change what the game does, edit \
the file and apply it again: the running step goes on. A paused plan stays paused until plan_resume. When it paused \
because the player started something else in the game, ask the player before you resume it.

Use the reading tools (status, skills, actions, bank, item, shop, equipment, farm, events) freely: they are how to \
find the ids a plan needs. The other tools (start, stop, sell, buy, equip and so on) act on the game at once: keep \
them for exceptions. start and stop pause a running plan.

A plan in short:

character: <name from status>
steps:
  - do: Woodcutting/OakTree    # an id from actions
    for: 2h                    # required; 10s to 7d
    until:                     # optional, any one ends the step
      level: {Woodcutting: 30}
      have: {Oak Logs: 2000}
      quest: MQ2/3             # or a quest step, see quests
  - run: sell                  # a one-off command
    with: {item: Oak Logs, quantity: all}

A plan with Combat, Thieving or Agility steps also needs safety: {min_health: 50}. Farms and \
animals are looked after, and upgrades bought, beside the steps with upkeep: {farm: true, ranch: true, \
upgrades: {buy: [SteelReel, Tree1]}}; docs/plan-format.md has its settings. A finished plan leaves the \
character idle, so end with a long step or use repeat: forever. plan_check lists everything that is wrong."""


def instructions():
    """The above, and where this project keeps its plans and describes their format, if it is there to be read."""
    guide = os.path.join(os.path.dirname(plans.FOLDER), "docs", "plan-format.md")
    where = [f"The whole format and every rule: {guide}"] if os.path.isfile(guide) else []
    if os.path.isdir(plans.FOLDER):
        where.append(f"Plans are kept in {plans.FOLDER}; a file there can be given by its name alone.")
    return "\n\n".join([INSTRUCTIONS, *where])


def tools():
    return [{
        "name": name,
        "description": text,
        "inputSchema": {"type": "object", "properties": {**required, **optional},
                        "required": list(required), "additionalProperties": False},
        "annotations": {"readOnlyHint": not changes, "destructiveHint": name in IRREVERSIBLE},
    } for name, (text, required, optional, changes) in COMMANDS.items()]


def _failed(text):
    return {"isError": True, "content": [{"type": "text", "text": text}]}


def call_tool(client, params):
    name, args = params.get("name"), params.get("arguments") or {}
    if name not in COMMANDS:
        return _failed(f"Unknown tool: {name}")
    _, required, optional, _ = COMMANDS[name]
    wrong = [k for k in required if k not in args] + [k for k in args if k not in required and k not in optional]
    if wrong:
        return _failed("Missing or unknown arguments: " + ", ".join(wrong))
    try:
        return {"content": [{"type": "text", "text": json.dumps(run(client, name, args), ensure_ascii=False)}]}
    except BridgeError as e:
        return _failed(f"{e.code}: {e}")


def handle(client, message):
    """The reply to one message, or None for a notification."""
    if not isinstance(message, dict):
        return {"jsonrpc": "2.0", "id": None, "error": {"code": -32600, "message": "Invalid request"}}
    if "id" not in message:
        return None
    method, params = message.get("method"), message.get("params") or {}
    reply = {"jsonrpc": "2.0", "id": message["id"]}
    if method == "initialize":
        wanted = params.get("protocolVersion")
        reply["result"] = {"protocolVersion": wanted if wanted in PROTOCOLS else PROTOCOLS[0],
                           "capabilities": {"tools": {}},
                           "serverInfo": {"name": "melvor2-bridge", "version": __version__},
                           "instructions": instructions()}
    elif method == "ping":
        reply["result"] = {}
    elif method == "tools/list":
        reply["result"] = {"tools": tools()}
    elif method == "tools/call":
        reply["result"] = call_tool(client, params)
    else:
        reply["error"] = {"code": -32601, "message": f"Unknown method: {method}"}
    return reply


def serve():
    client = Client()
    for line in sys.stdin:
        if not line.strip():
            continue
        try:
            reply = handle(client, json.loads(line))
        except ValueError:
            reply = {"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": "Invalid JSON"}}
        except Exception as e:  # one bad call must not end the session
            reply = {"jsonrpc": "2.0", "id": None, "error": {"code": -32603, "message": f"{type(e).__name__}: {e}"}}
        if reply is not None:
            print(json.dumps(reply), flush=True)
    return 0
