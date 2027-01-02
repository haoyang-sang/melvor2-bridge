"""Reads a plan file (YAML) into plain data. The mod checks that data against the game and follows it."""
import math
import os

from .client import BridgeError

MAX_BYTES = 64 * 1024
# Plans kept with this project. A file that is not found as given is also looked up here.
FOLDER = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "plans")


def _refuse(text):
    return BridgeError("invalid_plan", text)


def _yaml():
    """PyYAML and a loader for plans. Imported here, so that only plan files need the library."""
    try:
        import yaml
    except ImportError as e:
        raise BridgeError("missing_dependency", "Reading a plan file needs PyYAML: pip install pyyaml") from e

    def wrong(text, node):
        return yaml.constructor.ConstructorError(None, None, text, node.start_mark)

    class PlanLoader(yaml.SafeLoader):
        """SafeLoader without what makes a plan say something other than it shows."""

        def compose_node(self, parent, index):
            if self.check_event(yaml.events.AliasEvent):
                raise wrong("references (&name and *name) are not used in plans: write the step out", self.peek_event())
            return super().compose_node(parent, index)

        def construct_mapping(self, node, deep=False):
            seen = set()
            for key_node, _ in node.value:
                if key_node.tag == "tag:yaml.org,2002:merge":
                    raise wrong("merge keys (<<) are not used in plans", key_node)
                key = self.construct_object(key_node, deep=True)
                if not isinstance(key, str):
                    raise wrong(f"the key {key_node.value!r} is read as {type(key).__name__} {key!r}, not as text: put it in quotes", key_node)
                if key in seen:
                    # YAML would keep the last one without a word: a step meant for 1h could run for 9h.
                    raise wrong(f"'{key}' is given twice", key_node)
                seen.add(key)
            return super().construct_mapping(node, deep)

    # A date in a plan is part of a sentence, such as a goal: leave it as the text it is.
    PlanLoader.yaml_implicit_resolvers = {
        first: [(tag, pattern) for tag, pattern in resolvers if tag != "tag:yaml.org,2002:timestamp"]
        for first, resolvers in yaml.SafeLoader.yaml_implicit_resolvers.items()}
    return yaml, PlanLoader


def _plain(value, place, path):
    """Refuses what cannot be sent to the mod as JSON."""
    if isinstance(value, dict):
        for key, inner in value.items():
            _plain(inner, f"{place}.{key}" if place else key, path)
    elif isinstance(value, list):
        for index, inner in enumerate(value):
            _plain(inner, f"{place}[{index}]", path)
    elif isinstance(value, float) and not math.isfinite(value):
        raise _refuse(f"{path}: {place}: {value} is not a number a plan can hold")
    elif not (value is None or isinstance(value, (str, bool, int, float))):
        raise _refuse(f"{path}: {place}: read as {type(value).__name__}, which a plan cannot hold. Write it as plain text.")


def find(path):
    """The full path of the file meant: as given, or else in this project's plans folder."""
    tries = [path] if os.path.isabs(path) else [path, os.path.join(FOLDER, path)]
    for candidate in tries:
        if os.path.isfile(candidate):
            return os.path.abspath(candidate)
    raise BridgeError("not_found", "There is no plan file " + " or ".join(os.path.abspath(t) for t in tries))


def load(path):
    """(the plan as plain data, the file's text, its full path). BridgeError when the file cannot be a plan."""
    path = find(path)
    try:
        with open(path, "rb") as f:
            raw = f.read(MAX_BYTES + 4)
    except OSError as e:
        raise BridgeError("not_found", f"Cannot read {path}: {e}") from e
    try:
        text = raw.decode("utf-8-sig")
    except UnicodeDecodeError as e:
        raise _refuse(f"{path} is not UTF-8 text ({e})") from e
    if len(text.encode()) > MAX_BYTES:
        raise _refuse(f"{path} is larger than {MAX_BYTES // 1024} KB, which no plan needs to be")
    yaml, loader = _yaml()
    try:
        data = yaml.load(text, Loader=loader)
    except yaml.YAMLError as e:
        mark = getattr(e, "problem_mark", None)
        where = f"line {mark.line + 1}, column {mark.column + 1}: " if mark else ""
        raise _refuse(f"{path}: {where}{getattr(e, 'problem', None) or e}") from e
    if not isinstance(data, dict):
        raise _refuse(f"{path}: a plan is a mapping with 'character' and 'steps' (see docs/plan-format.md)")
    _plain(data, "", path)
    return data, text, path
