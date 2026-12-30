using System.Text.Json;
using MelvorBridge;
using MelvorBridge.Plans;

/// <summary>A game the tests script: what exists, what is running, and a clock that only moves when told.</summary>
sealed class FakeGame : IPlanGame
{
    sealed class Act
    {
        public string Id = "", Name = "";
        public bool Unlocked = true, Dangerous;
        public string? Caution;
        public Dictionary<string, long> Needs = new();
    }

    public DateTime Now = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public bool Open = true;
    readonly Dictionary<string, Act> _actions = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> _levels = new(StringComparer.OrdinalIgnoreCase) { ["Woodcutting"] = 10, ["Fishing"] = 5, ["Mining"] = 1, ["Cooking"] = 1 };
    readonly Dictionary<string, int> _caps = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, long> _items = new(StringComparer.OrdinalIgnoreCase) { ["Oak Logs"] = 0, ["Raw Shrimp"] = 0, ["Shrimp"] = 0, ["Copper Ore"] = 0 };
    readonly Dictionary<string, bool> _quests = new() { ["MQ1"] = false, ["MQ1/1"] = false, ["MQ1/2"] = false };
    readonly Dictionary<string, string> _failRun = new();
    readonly List<string> _calls = [];
    string? _running, _safetyStop, _broken, _lost, _held;
    bool _stunned, _full, _died, _exitOnRun;

    public FakeGame()
    {
        Add("Woodcutting/Oak", "Oak Tree");
        Add("Woodcutting/Magic", "Magic Tree").Unlocked = false;
        Add("Fishing/Shrimp", "Shrimp (Pond)");
        Add("Mining/Copper", "Copper Ore");
        Add("Cooking/Shrimp", "Shrimp").Needs["Raw Shrimp"] = 1;
        Add("Combat/Farm/Chicken", "Chicken (Farm)").Dangerous = true;
    }

    Act Add(string id, string name) => _actions[id] = new Act { Id = id, Name = name };

    public List<string> TakeCalls()
    {
        var calls = _calls.ToList();
        _calls.Clear();
        return calls;
    }

    public object Describe() => new { now = Now, open = Open, character = Character, running = _running };

    public void Set(JsonElement fields)
    {
        foreach (var f in fields.EnumerateObject())
            switch (f.Name)
            {
                case "open": Open = f.Value.GetBoolean(); break;
                case "character": Character = f.Value.GetString()!; break;
                case "now": Now = f.Value.GetDateTime().ToUniversalTime(); break;
                case "running": _running = f.Value.GetString() is { Length: > 0 } id ? id : null; break;
                case "stunned": _stunned = f.Value.GetBoolean(); break;
                case "held": _held = f.Value.GetString() is { Length: > 0 } holding ? holding : null; break;   // the game holds the running action still
                case "bankFull": _full = f.Value.GetBoolean(); break;
                case "died": _died = f.Value.GetBoolean(); break;
                case "lost": _lost = f.Value.GetString(); break;   // what the death cost
                case "safetyStop": _safetyStop = f.Value.GetString(); break;
                case "exitOnRun": _exitOnRun = f.Value.GetBoolean(); break;
                case "broken": _broken = f.Value.GetString() is { Length: > 0 } how ? how : null; break;   // the game throws when asked what is running
                case "maxAwayMs": MaxAwayMs = f.Value.GetDouble(); break;
                case "levels": foreach (var x in f.Value.EnumerateObject()) _levels[x.Name] = x.Value.GetInt32(); break;
                case "caps": foreach (var x in f.Value.EnumerateObject()) _caps[x.Name] = x.Value.GetInt32(); break;
                case "items": foreach (var x in f.Value.EnumerateObject()) _items[x.Name] = x.Value.GetInt64(); break;
                case "quests": foreach (var x in f.Value.EnumerateObject()) _quests[x.Name] = x.Value.GetBoolean(); break;
                case "failRun":   // command: why it fails, or "" for a command that works again
                    foreach (var x in f.Value.EnumerateObject())
                        if (x.Value.GetString() is { Length: > 0 } why) _failRun[x.Name] = why;
                        else _failRun.Remove(x.Name);
                    break;
                case "actions":
                    foreach (var x in f.Value.EnumerateObject())
                    {
                        Act act = _actions.TryGetValue(x.Name, out var known) ? known : Add(x.Name, x.Name);
                        foreach (var p in x.Value.EnumerateObject())
                            switch (p.Name)
                            {
                                case "name": act.Name = p.Value.GetString()!; break;
                                case "unlocked": act.Unlocked = p.Value.GetBoolean(); break;
                                case "dangerous": act.Dangerous = p.Value.GetBoolean(); break;
                                case "caution": act.Caution = p.Value.GetString(); break;
                                case "needs": act.Needs = p.Value.EnumerateObject().ToDictionary(n => n.Name, n => n.Value.GetInt64()); break;
                                default: throw new CommandException("bad_request", $"fake action: unknown field '{p.Name}'");
                            }
                    }
                    break;
                default: throw new CommandException("bad_request", $"fake: unknown field '{f.Name}'");
            }
    }

    // ---- IPlanGame ----

    public string Character { get; private set; } = "Hero";

    public ActionFacts? Find(string action) => !_actions.TryGetValue(action, out var a) ? null
        : new ActionFacts(a.Id, a.Name, a.Unlocked, a.Dangerous, a.Needs.FirstOrDefault(n => _items.GetValueOrDefault(n.Key) < n.Value).Key, a.Caution);

    public IReadOnlyList<string> Similar(string action) =>
        [.. _actions.Keys.Where(id => id.Split('/')[0].Equals(action.Split('/')[0], StringComparison.OrdinalIgnoreCase)).Take(5)];

    public bool IsRunning(string action) => _broken != null ? throw new InvalidOperationException(_broken)
        : string.Equals(_running, action, StringComparison.OrdinalIgnoreCase);

    public string? RunningName => _running == null ? null : _actions.TryGetValue(_running, out var a) ? a.Name : _running;

    public string? Held => _running == null ? null : _held;

    public Outcome Start(string action)
    {
        if (Find(action) is not { } facts) return Outcome.Refused($"Unknown action '{action}'");
        if (IsRunning(action)) return Outcome.Done;
        if (!facts.Unlocked) return Outcome.Refused($"{facts.Name} is locked");
        if (facts.Missing != null) return Outcome.Refused($"Not enough {facts.Missing} for {facts.Name}");
        if (_running != null && _stunned)
        {
            _calls.Add("stop refused");
            return Outcome.Busy("the character is stunned");
        }
        _running = facts.Id;
        _calls.Add("start " + facts.Id);
        return Outcome.Done;
    }

    public bool TryStop()
    {
        if (_running == null) return true;
        if (_stunned)
        {
            _calls.Add("stop refused");
            return false;
        }
        _calls.Add("stop");
        _running = null;
        return true;
    }

    public int? Level(string skill) => _levels.TryGetValue(skill, out int level) ? level : null;
    public int? LevelCap(string skill) => _levels.ContainsKey(skill) ? _caps.GetValueOrDefault(skill, 99) : null;
    public bool? QuestDone(string quest) => _quests.TryGetValue(quest, out bool done) ? done : null;
    public long? Have(string item) => _items.TryGetValue(item, out long n) ? n : null;

    public Problem? CheckCommand(string command, JsonElement args) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty("item", out var item) && !_items.ContainsKey(item.GetString() ?? "")
            ? new Problem("item", $"No single item is called '{item.GetString()}'.") : null;

    public Outcome Run(string command, JsonElement args)
    {
        _calls.Add($"run {command} {JsonSerializer.Serialize(args)}");
        if (_exitOnRun) Environment.Exit(3);
        return _failRun.TryGetValue(command, out string? why) ? Outcome.Refused(why) : Outcome.Done;
    }

    public void SetSafety(double minHealthPercent) => _calls.Add($"safety {minHealthPercent}");

    public string? TakeDeath()
    {
        string? death = _died ? _lost ?? "" : null;
        (_died, _lost) = (false, null);
        return death;
    }

    public string? TakeSafetyStop()
    {
        string? why = _safetyStop;
        _safetyStop = null;
        return why;
    }

    public bool BankFull => _full;
    public double MaxAwayMs { get; private set; } = 86_400_000;
}
