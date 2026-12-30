"""A minimal MCP server (JSON-RPC, one message per line on stdin/stdout)."""
import json
import sys

from . import __version__
from .client import BridgeError, Client
from .commands import COMMANDS, run

PROTOCOLS = ("2025-06-18", "2025-03-26", "2024-11-05")
IRREVERSIBLE = ("sell", "bury", "open", "buy")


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
                           "serverInfo": {"name": "melvor2-bridge", "version": __version__}}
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
