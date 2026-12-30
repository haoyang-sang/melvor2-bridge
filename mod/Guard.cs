using GamesByMalcs.Melvor2;

namespace MelvorBridge;

/// <summary>
/// Optional low-health protection, checked every frame: eat the selected food, and stop the current action when that
/// is not enough. Off until switched on. It does not run during the game's own offline calculation.
/// </summary>
public sealed class Guard(Action<string> log)
{
    public double MinHpPercent { get; private set; }
    public bool Eat { get; private set; } = true;
    public string? LastTrigger { get; private set; }
    string? _stop;

    /// <summary>What the guard stopped and at what health, told once: for a plan that wants to know why its action ended.</summary>
    public string? TakeStop()
    {
        string? stop = _stop;
        _stop = null;
        return stop;
    }

    public void Set(double minHpPercent, bool eat) { MinHpPercent = minHpPercent; Eat = eat; LastTrigger = null; }

    public void Check(Game? game)
    {
        if (MinHpPercent <= 0 || game is not { IsSaveLoaded: true } || !game.ActionManager.HasActiveAction) return;
        var world = new World(game);
        if (!world.ActionIsDangerous) return;
        var hp = world.Combat.Player.Health;
        if (hp.Max <= 0 || Percent(hp.Current, hp.Max) >= MinHpPercent) return;
        if (Eat && world.ActiveFood is { } food)
            for (int i = 0; i < 100 && Percent(hp.Current, hp.Max) < MinHpPercent; i++)
            {
                int before = hp.Current;
                food.ManualEat();
                if (hp.Current <= before) break;
            }
        if (Percent(hp.Current, hp.Max) >= MinHpPercent) return;
        string what = world.RunningName ?? "action";
        // Not forced: a stunned character may only stop when the stun ends, so this is tried again next frame.
        if (!game.ActionManager.TryStopActive()) return;
        LastTrigger = $"{DateTime.Now:HH:mm:ss} stopped {what} at {hp.Current}/{hp.Max} HP";
        _stop = $"{what} at {hp.Current}/{hp.Max} health";
        log("Guard: " + LastTrigger);
    }

    static double Percent(int current, int max) => 100.0 * current / max;
}
