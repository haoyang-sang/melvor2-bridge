using System.Text.Json;
using Godot;
using MelvorBridge.Plans;
using MelvorModLoader;

namespace MelvorBridge;

/// <summary>
/// The plan, shown in the game: where it is, how long the step has left and why it paused, with buttons to pause,
/// resume and skip. Opened from the loader's Mods menu. Built like the loader's ExampleMod: plain Godot nodes.
/// It reads the same status that the plan_status command gives.
/// </summary>
public sealed class PlanWindow
{
    const long RefreshEveryMs = 500;
    static readonly Color Gold = new(0.9f, 0.75f, 0.35f), Dim = new(0.62f, 0.64f, 0.68f), Plain = new(1, 1, 1);

    readonly ModContext _ctx;
    readonly PlanRunner _runner;
    readonly Func<PlanGame?> _live;
    readonly List<Label> _rows = [];
    CanvasLayer? _layer;
    Label? _head, _why;
    VBoxContainer? _steps;
    Button? _pause, _skip;
    long _refreshed;

    public PlanWindow(ModContext ctx, PlanRunner runner, Func<PlanGame?> live)
    {
        (_ctx, _runner, _live) = (ctx, runner, live);
        ctx.AddWindow("Plan (MelvorBridge)", Toggle);
    }

    /// <summary>Once per frame: keeps an open window up to date.</summary>
    public void OnFrame()
    {
        if (_layer is { Visible: true } && System.Environment.TickCount64 - _refreshed >= RefreshEveryMs) Refresh();
    }

    void Toggle()
    {
        if (_layer is { Visible: true })
        {
            _layer.Visible = false;
            return;
        }
        if (_layer == null) Build();
        Refresh();
        _layer!.Visible = true;
    }

    void Build()
    {
        _layer = new CanvasLayer { Layer = 100, Visible = false };
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var panel = new PanelContainer();
        var box = new StyleBoxFlat { BgColor = new Color(0.08f, 0.09f, 0.11f, 0.97f), BorderColor = Gold };
        box.SetBorderWidthAll(1);
        box.SetCornerRadiusAll(6);
        box.SetContentMarginAll(16);
        panel.AddThemeStyleboxOverride("panel", box);

        var column = new VBoxContainer { CustomMinimumSize = new Vector2(680, 0) };
        _head = new Label();
        _why = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, Modulate = Gold };
        _steps = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(680, 320), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        scroll.AddChild(_steps);

        var buttons = new HBoxContainer();
        _pause = new Button { Text = "Pause" };
        _skip = new Button { Text = "Skip this step" };
        var close = new Button { Text = "Close" };
        _pause.Pressed += () => Do(() =>
        {
            if (_pause.Text == "Resume") _runner.Resume();
            else _runner.PauseByHand("Paused in the game.");
        });
        _skip.Pressed += () => Do(() => _runner.Skip(_live()));
        close.Pressed += () => _layer.Visible = false;
        buttons.AddChild(_pause);
        buttons.AddChild(_skip);
        buttons.AddChild(close);

        column.AddChild(_head);
        column.AddChild(_why);
        column.AddChild(new HSeparator());
        column.AddChild(scroll);
        column.AddChild(new HSeparator());
        column.AddChild(buttons);
        panel.AddChild(column);
        center.AddChild(panel);
        _layer.AddChild(center);
        _ctx.Tree.Root.AddChild(_layer);
    }

    /// <summary>A button press. What the plan refuses is shown, not thrown into the game.</summary>
    void Do(Action act)
    {
        try
        {
            act();
            Refresh();
        }
        catch (CommandException e) { _why!.Text = e.Message; }
        catch (Exception e)
        {
            _ctx.Log("Plan window: " + e);
            _why!.Text = "That did not work: " + e.Message;
        }
    }

    // 'of' may be a JSON null: a finished plan has no current step.
    static string? Text(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double? Number(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    void Refresh()
    {
        _refreshed = System.Environment.TickCount64;
        JsonElement status = JsonSerializer.SerializeToElement(_runner.Status(_live()), HttpServer.Json);
        string state = Text(status, "state") ?? "none";
        bool steerable = state is "running" or "waiting" or "paused";
        _pause!.Disabled = _skip!.Disabled = !steerable;
        _pause.Text = state == "paused" ? "Resume" : "Pause";
        _why!.Text = Text(status, "why") ?? "";
        _why.Visible = _why.Text.Length > 0;

        var lines = new List<(string Text, Color Color)>();
        if (state == "none") _head!.Text = "No plan. Apply one with:  melvor2 plan apply FILE";
        else
        {
            double left = Number(status, "leftSeconds") ?? 0;
            string rounds = Text(status, "repeat") == "forever" ? $", round {Number(status, "round")}"
                : Number(status, "repeat") > 1 ? $", round {Number(status, "round")} of {Number(status, "repeat")}" : "";
            _head!.Text = $"{Path.GetFileName(Text(status, "file"))}  |  {state}{rounds}" + (state == "finished" ? "" : $"  |  {PlanText.Duration(left * 1000)} left in this round");
            JsonElement current = status.GetProperty("step");
            foreach (JsonElement step in status.GetProperty("steps").EnumerateArray())
            {
                string how = Text(step, "state") ?? "", line = $"{Number(step, "number")}. {Text(step, "what")}";
                if (how == "current")
                {
                    string time = Number(current, "leftSeconds") is { } stepLeft ? $"  ({PlanText.Duration(stepLeft * 1000)} left)" : "";
                    lines.Add(("> " + line + time, Gold));
                }
                else if (how == "waiting") lines.Add(("   " + line, Plain));
                else lines.Add(($"   {line}  [{how}{(Text(step, "note") is { } note ? ": " + note : "")}]", Dim));
            }
        }

        // The rows are kept and rewritten: a plan can have 200 steps, and this runs twice a second.
        while (_rows.Count > lines.Count)
        {
            _rows[^1].QueueFree();
            _rows.RemoveAt(_rows.Count - 1);
        }
        while (_rows.Count < lines.Count)
        {
            var row = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(660, 0) };
            _steps!.AddChild(row);
            _rows.Add(row);
        }
        for (int i = 0; i < lines.Count; i++) (_rows[i].Text, _rows[i].Modulate) = lines[i];
    }
}
