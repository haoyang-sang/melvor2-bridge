using System.Text.Json;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.CombatFood;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Components.SlayerTasks;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Bank;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Slayer;
using GamesByMalcs.Melvor2.Entities.Thieving;
using MelvorBridge.Plans;

namespace MelvorBridge;

/// <summary>One loaded game, as a plan sees it. A new one is made for every game that is loaded.</summary>
public sealed class PlanGame : IPlanGame, IDisposable
{
    const StringComparison AnyCase = StringComparison.OrdinalIgnoreCase;

    readonly World _w;
    readonly Commands _commands;
    readonly Guard _guard;
    readonly BankEntity _bank;
    readonly Dictionary<string, GameAction> _actions = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Item?> _items = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Action> _unhook = [];
    // Set by the game, on its own thread while it makes up for time away. What the last death cost, s_nothing for a
    // death that cost nothing, null for no death.
    static readonly object s_nothing = new();
    object? _death;
    // The slayer master whose task was just finished with Auto Slayer on. The game may then go to the new task's enemy.
    ActiveSlayerMaster? _slayerMoves;
    readonly Dictionary<string, ExperienceComponent?> _skills = new(StringComparer.OrdinalIgnoreCase);

    public PlanGame(Game game, Commands commands, Guard guard)
    {
        (_w, _commands, _guard) = (new World(game), commands, guard);
        _bank = _w.Bank;
        // What there is to do is fixed for a loaded game; whether it is unlocked or running is asked each time.
        foreach (GameAction action in _w.Actions()) _actions.TryAdd(action.Id, action);

        EventHandler<PlayerDiedEventArgs> died = (_, e) => Volatile.Write(ref _death, (object?)e.LostItem ?? s_nothing);
        var combat = _w.Combat.Action;
        combat.PlayerDied += died;
        _unhook.Add(() => combat.PlayerDied -= died);
        if (_w.Find<ThievingEntity>()?.Action is { } thieving)
        {
            thieving.Died += died;
            _unhook.Add(() => thieving.Died -= died);
        }
        if (_w.Find<AgilityEntity>()?.Action is { } agility)
        {
            agility.Died += died;
            _unhook.Add(() => agility.Died -= died);
        }
        foreach (ActiveSlayerMaster master in _w.Find<SlayerEntity>()?.Tasks.ActiveMasters.Values ?? [])
        {
            EventHandler<TaskCompletedEventArgs> completed = (_, _) => { if (master.AutoSlayerEnabled) Volatile.Write(ref _slayerMoves, master); };
            master.TaskCompleted += completed;
            _unhook.Add(() => master.TaskCompleted -= completed);
        }
    }

    public Game Game => _w.Game;

    public void Dispose()
    {
        foreach (Action unhook in _unhook) unhook();
        _unhook.Clear();
    }

    public string Character => _w.Game.CharacterName;

    static string? Caution(GameAction x) => x.Component.Entity is not IFoodEntity eater ? null
        : eater.Food.SelectedFood is not { } food ? "no food is selected for it, so safety can only stop it"
        : eater.Food.Inventory.GetQuantity(food.Item) <= 0 ? "its food has run out, so safety can only stop it" : null;

    public ActionFacts? Find(string action) => !_actions.TryGetValue(action, out var x) ? null
        : new ActionFacts(x.Id, x.Name, x.Unlocked(), x.Component.Entity is IFoodEntity, _w.Missing(x), Caution(x));

    public IReadOnlyList<string> Similar(string action)
    {
        string[] parts = action.Split('/', 2);
        string rest = parts.Length > 1 ? parts[1] : "";
        var skill = _actions.Values.Where(x => x.Skill.Equals(parts[0], AnyCase)).ToList();
        var near = skill.Where(x => rest.Length > 0 && (x.LocalId.Contains(rest, AnyCase) || x.Name.Contains(rest, AnyCase))).ToList();
        if (near.Count == 0) near = skill.Count > 0 ? skill : [.. _actions.Values.Where(x => x.Id.Contains(action, AnyCase) || x.Name.Contains(action, AnyCase))];
        return [.. near.Take(6).Select(x => x.Id)];
    }

    public bool IsRunning(string action) => _actions.TryGetValue(action, out var x) && x.Running;

    public string? RunningName => _w.RunningName;

    public string? Held => _w.Held;

    /// <summary>A refusal by the bridge or the game is an answer; so is an error in the game's own code, which must not be tried again and again.</summary>
    static Outcome Try(Action act)
    {
        try
        {
            act();
            return Outcome.Done;
        }
        catch (RetryException e) { return Outcome.Busy(e.Message.TrimEnd('.')); }
        catch (CommandException e) { return Outcome.Refused(e.Message.TrimEnd('.')); }
        catch (Exception e) { return Outcome.Refused($"the game raised an error ({e.GetType().Name}: {e.Message.TrimEnd('.')})"); }
    }

    public Outcome Start(string action) => Try(() => Commands.Start(_w, action));

    public bool TryStop() => _w.TryStop();

    ExperienceComponent? Skill(string name)
    {
        if (!_skills.TryGetValue(name, out var skill))
            _skills[name] = skill = _w.Game.LeveledEntities.FirstOrDefault(e => $"{e.DisplayName}".Equals(name, AnyCase) || e.LocalId.Equals(name, AnyCase))?.Experience;
        return skill;
    }

    public int? Level(string skill) => Skill(skill)?.Level;
    public int? LevelCap(string skill) => Skill(skill)?.LevelCap;

    public long? Have(string item)
    {
        if (!_items.TryGetValue(item, out Item? found))
        {
            try { found = Commands.FindItem(_w, item); }
            catch (CommandException) { found = null; }
            _items[item] = found;
        }
        return found == null ? null : _bank.Inventory.GetQuantity(found);
    }

    public bool? QuestDone(string quest) => Quests.Done(_w, quest);

    public Problem? CheckCommand(string command, JsonElement args) =>
        Commands.Check(_w, command, args) is { } wrong ? new Problem(wrong.Arg, wrong.Text.TrimEnd('.') + ".") : null;

    public Outcome Run(string command, JsonElement args) => Try(() => _commands.Execute(command, args));

    public IReadOnlyList<string> FarmCategories => Husbandry.FarmCategories(_w);
    public CropFacts? FindCrop(string crop) => Husbandry.FindCrop(_w, crop);
    public IReadOnlyList<PlotFacts> Plots => Husbandry.Plots(_w);
    public AnimalFacts? FindAnimal(string animal) => Husbandry.FindAnimal(_w, animal);
    public IReadOnlyList<PenFacts> Pens => Husbandry.PenFacts(_w);
    public long Gold => Husbandry.Gold(_w);
    public PurchaseFacts? FindPurchase(string id) => Commands.PurchaseFacts(_w, id);
    public Outcome Tend(string what, string place, string? with) => Try(() =>
    {
        if (what == "buy") Commands.BuyOnce(_w, place);
        else Husbandry.Tend(_w, what, place, with);
    });

    public void SetSafety(double minHealthPercent) => _guard.Set(minHealthPercent, eat: true);

    public string? TakeDeath() => Interlocked.Exchange(ref _death, null) switch
    {
        null => null,
        ItemQuantity lost => $"{lost.Quantity} {lost.Item.DisplayName}",
        _ => "",
    };

    public string? TakeSafetyStop() => _guard.TakeStop();

    public bool TakeSlayerSwitch() => Interlocked.Exchange(ref _slayerMoves, null) is { CurrentTask: { } next }
        && _w.Combat.Action.IsStarted && ReferenceEquals(_w.Combat.Enemy.Enemy, next);

    public bool BankFull => _bank.Inventory.StackCount >= _bank.Inventory.MaxStacks;

    public double MaxAwayMs => _w.Game.OfflineProgress.Component.MaxOfflineTime;
}
