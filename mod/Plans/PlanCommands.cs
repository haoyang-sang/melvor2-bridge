using System.Text.Json;

namespace MelvorBridge.Plans;

/// <summary>The plan_* commands. game is null while no character is open.</summary>
public sealed class PlanCommands(PlanRunner runner)
{
    public static bool Handles(string name) => name.StartsWith("plan_", StringComparison.Ordinal);

    static IPlanGame Open(IPlanGame? game) => game ?? throw new CommandException("not_ready", "No character is open. Load one in the game first.");

    static JsonElement PlanIn(JsonElement args) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty("plan", out var plan) ? plan
        : throw new CommandException("bad_request", "Send the plan as 'plan'");

    static string Text(JsonElement args, string key) => args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!
        : throw new CommandException("bad_request", $"Send '{key}' as text");

    static bool Flag(JsonElement args, string key) => args.TryGetProperty(key, out var v) && v.ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False or JsonValueKind.Null => false,
        _ => throw new CommandException("bad_request", $"'{key}' must be true or false"),
    };

    public object? Execute(string name, JsonElement args, IPlanGame? game)
    {
        switch (name)
        {
            case "plan_check": return runner.Check(PlanIn(args), Open(game));
            case "plan_apply": return runner.Apply(PlanIn(args), Text(args, "source"), Text(args, "file"), Flag(args, "restart"), Flag(args, "paused"), Open(game));
            case "plan_show": return runner.Show();
            case "plan_log": return runner.Log(args.ValueKind == JsonValueKind.Object && args.TryGetProperty("limit", out var limit)
                ? limit.ValueKind == JsonValueKind.Number && limit.TryGetInt32(out int n) ? n : throw new CommandException("bad_request", "'limit' must be a whole number") : 30);
            case "plan_status": break;
            case "plan_pause": runner.PauseByHand("Paused by command."); break;
            case "plan_resume": runner.Resume(); break;
            case "plan_skip": runner.Skip(game); break;
            case "plan_clear": runner.Clear(); break;
            default: throw new CommandException("not_found", $"Unknown command '{name}'");
        }
        return runner.Status(game);
    }
}
