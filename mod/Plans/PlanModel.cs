using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MelvorBridge.Plans;

/// <summary>Something wrong with a plan, and where: "steps[2].for".</summary>
public sealed record Problem(string Place, string Text);

/// <summary>Kind is "level" (Subject: a skill), "have" (Subject: an item in the bank) or "quest" (Subject: a quest, or "MQ2/3" for its third step).</summary>
public sealed record Goal(string Kind, string Subject, long Amount)
{
    public override string ToString() => Kind switch { "level" => $"{Subject} level {Amount}", "quest" => $"quest {Subject} done", _ => $"{Amount} {Subject}" };

    /// <summary>How far it is, to compare with Amount. Null when the game knows no such skill, item or quest.</summary>
    public long? Now(IPlanGame game) => Kind switch
    {
        "level" => game.Level(Subject),
        "quest" => game.QuestDone(Subject) is { } done ? done ? 1 : 0 : null,
        _ => game.Have(Subject),
    };
}

/// <summary>Number: the step's position in the file, from 1.</summary>
public abstract record Step(int Number, string Name, bool PauseIfFails);

/// <summary>An action that runs for at most ForMs, or until one of the goals is reached.</summary>
public sealed record DoStep(int Number, string Name, bool PauseIfFails, string Action, double ForMs, IReadOnlyList<Goal> Until)
    : Step(Number, Name, PauseIfFails);

/// <summary>A one-off command, run once.</summary>
public sealed record RunStep(int Number, string Name, bool PauseIfFails, string Command, JsonElement With)
    : Step(Number, Name, PauseIfFails);

/// <summary>Repeat: how many rounds, 0 for ever. MinHealth: null when the plan says nothing about safety.</summary>
public sealed record Plan(string Character, string? Goal, int Repeat, double? MinHealth, Upkeep? Upkeep, IReadOnlyList<Step> Steps);

/// <summary>Reads a plan from JSON (the client turns the YAML file into JSON) and reports everything wrong with it.</summary>
public static partial class PlanParser
{
    public const double MinStepMs = 10_000, MaxStepMs = 7 * 86_400_000.0;
    const int MaxSteps = 200;

    enum Arg { Text, Count, CountOrAll, Flag }

    /// <summary>The one-off commands a plan may run, with their arguments (name, kind, needed).</summary>
    static readonly Dictionary<string, (string Name, Arg Kind, bool Needed)[]> s_run = new()
    {
        ["select_food"] = [("item", Arg.Text, true), ("for", Arg.Text, false)],
        ["eat"] = [],
        ["sell"] = [("item", Arg.Text, true), ("quantity", Arg.CountOrAll, true)],
        ["bury"] = [("item", Arg.Text, true), ("quantity", Arg.CountOrAll, true)],
        ["open"] = [("item", Arg.Text, true), ("quantity", Arg.CountOrAll, true)],
        ["buy"] = [("id", Arg.Text, true), ("quantity", Arg.Count, false)],
        ["equip"] = [("item", Arg.Text, true), ("slot", Arg.Text, false), ("quantity", Arg.Count, false)],
        ["unequip"] = [("slot", Arg.Text, true)],
        ["loadout"] = [("id", Arg.Text, true)],
        ["prayer"] = [("id", Arg.Text, true), ("enabled", Arg.Flag, true)],
        ["spell"] = [("id", Arg.Text, true)],
        ["imbue"] = [("id", Arg.Text, true)],
        ["farm_do"] = [("do", Arg.Text, true), ("plot", Arg.Text, true), ("recipe", Arg.Text, false)],
        ["ranch_do"] = [("do", Arg.Text, true), ("land", Arg.Text, true), ("with", Arg.Text, false)],
        ["quest_do"] = [("quest", Arg.Text, true)],
        ["select_bait"] = [("item", Arg.Text, true)],
        ["select_stance"] = [("stance", Arg.Text, true)],
    };

    static readonly string[] s_top = ["character", "goal", "repeat", "safety", "upkeep", "steps"];
    static readonly string[] s_do = ["do", "for", "until", "name", "if_fails"], s_runKeys = ["run", "with", "name", "if_fails"];
    static readonly JsonElement s_noArguments = JsonDocument.Parse("{}").RootElement.Clone();

    [GeneratedRegex(@"^\s*(?:(\d{1,6})\s*d)?\s*(?:(\d{1,6})\s*h)?\s*(?:(\d{1,6})\s*m)?\s*(?:(\d{1,6})\s*s)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Duration();

    /// <summary>
    /// Always returns a plan, so that what could be read can still be checked against the game; it is only fit to run
    /// when nothing was added to <paramref name="problems"/>. Keep <paramref name="root"/> alive as long as the plan.
    /// </summary>
    public static Plan Parse(JsonElement root, List<Problem> problems)
    {
        var steps = new List<Step>();
        if (root.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new("plan", $"A plan is a mapping with character and steps, not {Kind(root)}."));
            return new Plan("", null, 1, null, null, steps);
        }
        foreach (var p in root.EnumerateObject())
            if (!s_top.Contains(p.Name)) problems.Add(new(p.Name, $"Unknown setting. A plan knows: {string.Join(", ", s_top)}."));

        string character = "";
        if (!root.TryGetProperty("character", out var c)) problems.Add(new("character", "A plan needs the name of the character it is for."));
        else if (c.ValueKind != JsonValueKind.String || c.GetString()!.Length == 0)
            problems.Add(new("character", "Must be the character's name as text. Put it in quotes if it looks like a number."));
        else character = c.GetString()!;

        string? goal = null;
        if (root.TryGetProperty("goal", out var g))
        {
            if (g.ValueKind == JsonValueKind.String) goal = g.GetString();
            else problems.Add(new("goal", "Must be text."));
        }

        int repeat = 1;
        if (root.TryGetProperty("repeat", out var r))
        {
            if (r.ValueKind == JsonValueKind.String && r.GetString() == "forever") repeat = 0;
            else if (r.ValueKind == JsonValueKind.Number && r.TryGetInt32(out int rounds) && rounds is >= 1 and <= 10_000) repeat = rounds;
            else problems.Add(new("repeat", "Must be a whole number of rounds, 1 or more, or forever."));
        }

        double? minHealth = null;
        if (root.TryGetProperty("safety", out var s))
        {
            if (s.ValueKind != JsonValueKind.Object) problems.Add(new("safety", "Must be a mapping, like {min_health: 50}."));
            else
            {
                foreach (var p in s.EnumerateObject())
                    if (p.Name != "min_health") problems.Add(new($"safety.{p.Name}", "Unknown setting. Safety knows: min_health."));
                if (s.TryGetProperty("min_health", out var m) && m.ValueKind == JsonValueKind.Number && m.GetDouble() is >= 0 and <= 95) minHealth = m.GetDouble();
                else problems.Add(new("safety.min_health", "Must be the health percentage to keep, from 0 to 95. 0 switches safety off."));
            }
        }

        Upkeep? upkeep = root.TryGetProperty("upkeep", out var u) ? ParseUpkeep(u, problems) : null;

        if (!root.TryGetProperty("steps", out var list)) problems.Add(new("steps", "A plan needs a list of steps."));
        else if (list.ValueKind != JsonValueKind.Array) problems.Add(new("steps", $"Must be a list of steps, not {Kind(list)}."));
        else if (list.GetArrayLength() is 0 or > MaxSteps) problems.Add(new("steps", $"A plan has 1 to {MaxSteps} steps."));
        else
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int index = 0;
            foreach (var e in list.EnumerateArray())
                if (ParseStep(e, index++, names, problems) is { } step) steps.Add(step);
        }
        return new Plan(character, goal, repeat, minHealth, upkeep, steps);
    }

    static Step? ParseStep(JsonElement e, int index, HashSet<string> names, List<Problem> problems)
    {
        string at = $"steps[{index}]";
        int before = problems.Count;
        if (e.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new(at, $"A step is a mapping with 'do' or 'run', not {Kind(e)}."));
            return null;
        }
        bool isDo = e.TryGetProperty("do", out var doing), isRun = e.TryGetProperty("run", out var running);
        if (isDo == isRun)
        {
            problems.Add(new(at, isDo ? "A step has 'do' or 'run', not both." : "A step needs 'do' (an action, for a time) or 'run' (a one-off command)."));
            return null;
        }
        string[] own = isDo ? s_do : s_runKeys, other = isDo ? s_runKeys : s_do;
        foreach (var p in e.EnumerateObject())
            if (!own.Contains(p.Name))
                problems.Add(new($"{at}.{p.Name}", other.Contains(p.Name)
                    ? $"'{p.Name}' belongs to a '{(isDo ? "run" : "do")}' step."
                    : $"Unknown setting. A '{(isDo ? "do" : "run")}' step knows: {string.Join(", ", own)}."));

        bool pause = isRun;
        if (e.TryGetProperty("if_fails", out var f))
        {
            if (f.ValueKind == JsonValueKind.String && f.GetString() is "skip" or "pause") pause = f.GetString() == "pause";
            else problems.Add(new($"{at}.if_fails", "Must be skip or pause."));
        }

        string? what = null;
        double forMs = 0;
        var goals = new List<Goal>();
        JsonElement given = s_noArguments;
        if (isDo)
        {
            if (doing.ValueKind == JsonValueKind.String && doing.GetString()!.Trim() is { Length: > 0 } action) what = action;
            else problems.Add(new($"{at}.do", "Must be an action id such as Woodcutting/Oak. 'melvor2 actions' lists them."));
            if (!e.TryGetProperty("for", out var time)) problems.Add(new($"{at}.for", "A 'do' step needs 'for': the longest it may take, such as 30m or 2h."));
            else forMs = ParseDuration(time, $"{at}.for", problems);
            if (e.TryGetProperty("until", out var until)) ParseGoals(until, $"{at}.until", goals, problems);
        }
        else
        {
            if (running.ValueKind == JsonValueKind.String && s_run.TryGetValue(running.GetString()!, out var arguments))
            {
                what = running.GetString();
                if (e.TryGetProperty("with", out var written)) given = written;
                if (given.ValueKind != JsonValueKind.Object) problems.Add(new($"{at}.with", "Must be a mapping of the command's arguments."));
                else ParseArguments(what!, given, arguments, $"{at}.with", problems);
            }
            else problems.Add(new($"{at}.run", $"Not a command a plan can run. It can run: {string.Join(", ", s_run.Keys)}."));
        }

        string? name = NameOf(e, at, what, names, problems);
        if (problems.Count > before || name == null || what == null) return null;
        return isDo ? new DoStep(index + 1, name, pause, what, forMs, goals) : new RunStep(index + 1, name, pause, what, given);
    }

    /// <summary>The name the step is given, or its action or command, numbered when that is taken ("Mining/Coal#2").</summary>
    static string? NameOf(JsonElement e, string at, string? what, HashSet<string> names, List<Problem> problems)
    {
        if (e.TryGetProperty("name", out var given))
        {
            string text = given.ValueKind == JsonValueKind.String ? given.GetString()!.Trim() : "";
            if (text.Length is 0 or > 60) problems.Add(new($"{at}.name", "Must be a short text, 1 to 60 characters."));
            else if (!names.Add(text)) problems.Add(new($"{at}.name", $"An earlier step is already called '{text}'."));
            else return text;
            return null;
        }
        if (what == null) return null;
        string name = what;
        for (int n = 2; !names.Add(name); n++) name = $"{what}#{n}";
        return name;
    }

    static double ParseDuration(JsonElement e, string at, List<Problem> problems)
    {
        const string How = "Write it like 45s, 30m, 2h or 1h30m";
        if (e.ValueKind == JsonValueKind.Number) problems.Add(new(at, $"{e.GetRawText()} needs a unit. {How}."));
        else if (e.ValueKind != JsonValueKind.String) problems.Add(new(at, $"Must be a length of time, not {Kind(e)}. {How}."));
        else
        {
            Match m = Duration().Match(e.GetString()!);
            double Part(int group) => m.Groups[group].Success ? double.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture) : 0;
            double ms = (Part(1) * 86_400 + Part(2) * 3_600 + Part(3) * 60 + Part(4)) * 1000;
            if (!m.Success || !Enumerable.Range(1, 4).Any(i => m.Groups[i].Success)) problems.Add(new(at, $"'{e.GetString()}' is not a length of time. {How}."));
            else if (ms is < MinStepMs or > MaxStepMs) problems.Add(new(at, $"'{e.GetString()}' is outside what a step may take: 10s to 7d."));
            else return ms;
        }
        return 0;
    }

    static void ParseGoals(JsonElement until, string at, List<Goal> goals, List<Problem> problems)
    {
        if (until.ValueKind != JsonValueKind.Object) problems.Add(new(at, "Must be a mapping with 'level', 'have' and/or 'quest'."));
        else if (!until.EnumerateObject().Any()) problems.Add(new(at, "Needs at least one goal. Leave 'until' out to run for the whole time."));
        else
            foreach (var kind in until.EnumerateObject())
            {
                string here = $"{at}.{kind.Name}";
                if (kind.Name == "quest")
                {
                    if (kind.Value.ValueKind == JsonValueKind.String && kind.Value.GetString()!.Trim() is { Length: > 0 } quest) goals.Add(new("quest", quest, 1));
                    else problems.Add(new(here, "Must be a quest id, or a quest id and a step, like MQ2/3. 'melvor2 quests' lists them."));
                }
                else if (kind.Name is not ("level" or "have")) problems.Add(new(here, "Unknown goal. Known: level (a skill level), have (items in the bank) and quest (a quest or quest step)."));
                else if (kind.Value.ValueKind != JsonValueKind.Object || !kind.Value.EnumerateObject().Any())
                    problems.Add(new(here, kind.Name == "level" ? "Must map a skill to a level, like {Woodcutting: 30}." : "Must map an item to a quantity, like {Oak Logs: 500}."));
                else
                    foreach (var g in kind.Value.EnumerateObject())
                        if (g.Value.ValueKind == JsonValueKind.Number && g.Value.TryGetInt64(out long amount) && amount >= 1) goals.Add(new(kind.Name, g.Name, amount));
                        else problems.Add(new($"{here}.{g.Name}", "Must be a whole number of at least 1."));
            }
    }

    static void ParseArguments(string command, JsonElement given, (string Name, Arg Kind, bool Needed)[] arguments, string at, List<Problem> problems)
    {
        static bool IsCount(JsonElement v) => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n >= 1;
        foreach (var (name, kind, needed) in arguments)
        {
            if (!given.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
            {
                if (needed) problems.Add(new($"{at}.{name}", $"'{command}' needs this."));
                continue;
            }
            string? wrong = kind switch
            {
                Arg.Text => v.ValueKind == JsonValueKind.String && v.GetString()!.Length > 0 ? null : "Must be text.",
                Arg.Count => IsCount(v) ? null : "Must be a whole number of at least 1.",
                Arg.CountOrAll => IsCount(v) || (v.ValueKind == JsonValueKind.String && v.GetString() == "all") ? null : "Must be a whole number of at least 1, or all.",
                _ => v.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : "Must be true or false.",
            };
            if (wrong != null) problems.Add(new($"{at}.{name}", wrong));
        }
        foreach (var p in given.EnumerateObject())
            if (!arguments.Any(a => a.Name == p.Name))
                problems.Add(new($"{at}.{p.Name}", arguments.Length == 0 ? $"'{command}' takes no arguments."
                    : $"'{command}' does not take this. It takes: {string.Join(", ", arguments.Select(a => a.Name))}."));
    }

    static string Kind(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => "text", JsonValueKind.Number => "a number", JsonValueKind.Array => "a list", JsonValueKind.Object => "a mapping",
        JsonValueKind.True or JsonValueKind.False => "true or false", _ => "nothing",
    };
}

/// <summary>Checks a plan against the game as it is now. Problems stop the plan; warnings may sort themselves out.</summary>
public static class PlanCheck
{
    public static void AgainstGame(Plan plan, IPlanGame game, List<Problem> problems, List<(int Step, string Text)> warnings)
    {
        if (plan.Character.Length > 0 && plan.Character != game.Character)
            problems.Add(new("character", $"This plan is for '{plan.Character}', but the open character is '{game.Character}'."));
        if (plan.Upkeep != null) Caretaker.Check(plan.Upkeep, game, problems);
        bool dangerous = false;
        foreach (Step step in plan.Steps)
        {
            string at = $"steps[{step.Number - 1}]";
            if (step is RunStep run)
            {
                if (game.CheckCommand(run.Command, run.With) is { } wrong)
                    problems.Add(new(wrong.Place.Length > 0 ? $"{at}.with.{wrong.Place}" : $"{at}.with", wrong.Text));
                continue;
            }
            var doing = (DoStep)step;
            if (game.Find(doing.Action) is not { } facts)
            {
                var near = game.Similar(doing.Action);
                problems.Add(new($"{at}.do", $"There is no action '{doing.Action}'. "
                    + (near.Count > 0 ? $"Did you mean: {string.Join(", ", near)}?" : "'melvor2 actions' lists them.")));
            }
            else
            {
                dangerous |= facts.Dangerous;
                if (!facts.Unlocked) warnings.Add((step.Number, $"{facts.Name} is locked right now."));
                if (facts.Missing != null) warnings.Add((step.Number, $"There is not enough {facts.Missing} for {facts.Name} right now."));
                if (facts.Caution != null) warnings.Add((step.Number, $"{facts.Name}: {facts.Caution}."));
            }
            foreach (Goal goal in doing.Until)
            {
                string here = goal.Kind == "quest" ? $"{at}.until.quest" : $"{at}.until.{goal.Kind}.{goal.Subject}";
                long? now = goal.Now(game);
                if (now == null) problems.Add(new(here, goal.Kind switch
                {
                    "level" => $"There is no skill '{goal.Subject}'.",
                    "quest" => $"There is no quest or quest step '{goal.Subject}'. 'melvor2 quests' lists them.",
                    _ => $"No single item is called '{goal.Subject}'.",
                }));
                else if (goal.Kind == "level" && game.LevelCap(goal.Subject) is { } cap && goal.Amount > cap) problems.Add(new(here, $"{goal.Subject} only goes up to level {cap}."));
                else if (now >= goal.Amount) warnings.Add((step.Number, $"{goal} is reached already, so this step would end at once."));
            }
        }
        if (dangerous && plan.MinHealth == null)
            problems.Add(new("safety", "This plan has Combat, Thieving or Agility steps, where the character can die. "
                + "Add 'safety: {min_health: 50}' to eat and stop below that health, or 0 to go without."));
    }

    /// <summary>The first goal of a step that is reached, or null.</summary>
    public static Goal? Reached(DoStep step, IPlanGame game) =>
        step.Until.FirstOrDefault(g => g.Now(game) >= g.Amount);
}

public static class PlanText
{
    /// <summary>"45s", "30m", "1h 30m", "2d 3h": the two largest parts.</summary>
    public static string Duration(double ms)
    {
        long s = (long)Math.Round(Math.Max(0, ms) / 1000);
        var parts = new List<string>();
        foreach (var (unit, size) in new[] { ("d", 86_400L), ("h", 3_600L), ("m", 60L), ("s", 1L) })
            if (s / size > 0 && parts.Count < 2) { parts.Add($"{s / size}{unit}"); s %= size; }
        return parts.Count == 0 ? "0s" : string.Join(" ", parts);
    }

    public static string Describe(Step step) => step switch
    {
        DoStep d => $"{d.Action} for {Duration(d.ForMs)}" + (d.Until.Count > 0 ? ", or until " + string.Join(" or ", d.Until) : ""),
        RunStep r => r.Command + string.Concat(r.With.EnumerateObject().Select(p => $" {p.Name}={(p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText())}")),
        _ => step.Name,
    };
}
