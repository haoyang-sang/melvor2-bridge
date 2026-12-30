"""melvor2 <command> [arguments]. Prints JSON; exit code 1 means the command failed."""
import argparse
import json
import sys

from .client import BridgeError, Client
from .commands import COMMANDS, run


def _quantity(text):
    return text if text == "all" else int(text)


def _boolean(text):
    if text.lower() not in ("true", "false"):
        raise argparse.ArgumentTypeError("use true or false")
    return text.lower() == "true"


def _type(spec):
    if isinstance(spec["type"], list):
        return _quantity
    return {"string": str, "integer": int, "number": float, "boolean": _boolean}[spec["type"]]


def build_parser():
    parser = argparse.ArgumentParser(prog="melvor2", description="Read and control Melvor Idle 2.")
    commands = parser.add_subparsers(dest="cmd", required=True)
    commands.add_parser("mcp", help="Run the MCP server on stdin/stdout")
    for name, (text, required, optional, _) in COMMANDS.items():
        sub = commands.add_parser(name, help=text, description=text)
        for key, spec in required.items():
            sub.add_argument(key, type=_type(spec), help=spec["description"])
        for key, spec in optional.items():
            extra = {"nargs": "?", "const": True} if spec["type"] == "boolean" else {}
            sub.add_argument("--" + key, type=_type(spec), help=spec["description"], **extra)
    return parser


def main(argv=None):
    args = vars(build_parser().parse_args(argv))
    cmd = args.pop("cmd")
    if cmd == "mcp":
        from .mcp import serve
        return serve()
    try:
        result = run(Client(), cmd, {k: v for k, v in args.items() if v is not None})
        print(json.dumps(result, indent=2, ensure_ascii=False))
        return 0
    except BridgeError as e:
        print(json.dumps({"error": e.code, "message": str(e)}, ensure_ascii=False), file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
