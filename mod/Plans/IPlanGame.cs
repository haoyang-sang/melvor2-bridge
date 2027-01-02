using System.Text.Json;

namespace MelvorBridge.Plans;

/// <summary>What one action looks like right now. Missing: the first material the bank is short of. Caution: something
/// worth a warning before the action runs unattended (no food selected, for example).</summary>
public sealed record ActionFacts(string Id, string Name, bool Unlocked, bool Dangerous, string? Missing, string? Caution);

public enum OutcomeKind { Done, Refused, Busy }

/// <summary>Busy: the game cannot do it at this moment (the character is stunned); ask again shortly.</summary>
public readonly record struct Outcome(OutcomeKind Kind, string? Note = null)
{
    public static readonly Outcome Done = new(OutcomeKind.Done);
    public static Outcome Refused(string why) => new(OutcomeKind.Refused, why);
    public static Outcome Busy(string why) => new(OutcomeKind.Busy, why);
}

/// <summary>Something that can be planted. Missing: the first thing the bank is short of for one planting.</summary>
public sealed record CropFacts(string Id, string Name, string Category, bool Unlocked, string? Missing);

/// <summary>
/// A farm plot the player owns; a compost bin is one too. Crop: the id of what grows in it, or grew in it last.
/// CanCompost: an empty plot that takes compost and has none. Compost: the name of what is on it. MinutesLeft: until it is ripe.
/// </summary>
public sealed record PlotFacts(string Id, string Category, string? Crop, bool Ripe, bool Empty, bool CanWater, bool CanCompost, string? Compost, bool IsBin, double? MinutesLeft);

/// <summary>An animal to buy. Missing: the first item, not gold, the bank is short of for one.</summary>
public sealed record AnimalFacts(string Id, string Name, bool Unlocked, long Gold, string? Missing);

/// <summary>
/// Something bought once and for good: an upgrade in the shop, or a farm plot. Missing: the first thing, other than gold,
/// there is not enough of. Once: false for goods that the shop sells again and again.
/// </summary>
public sealed record PurchaseFacts(string Id, string Name, bool Owned, bool Unlocked, long Gold, string? Missing, bool Once);

/// <summary>A pen on the player's land. Animals: how many of each it holds, by id. Takes: the ids it is for. Maintenance: 1 is as new.</summary>
public sealed record PenFacts(string Land, IReadOnlyDictionary<string, int> Animals, IReadOnlyList<string> Takes, int Room, double Maintenance, int WantPets);

/// <summary>
/// Everything the plan runner needs from the game with a character open. The mod answers from the live game, the
/// tests from a script. Only ever used on the game's main thread.
/// </summary>
public interface IPlanGame
{
    string Character { get; }

    /// <summary>Null when the game has no action with this id.</summary>
    ActionFacts? Find(string action);
    /// <summary>Ids that resemble one that was not found.</summary>
    IReadOnlyList<string> Similar(string action);
    bool IsRunning(string action);
    /// <summary>What is running, as the game calls it, or null when the character is idle.</summary>
    string? RunningName { get; }
    /// <summary>Why the running action stands still although it is running ("The fight is paused in the game"), or null.</summary>
    string? Held { get; }
    /// <summary>Stops whatever is running and starts this instead. Done also when it was running already.</summary>
    Outcome Start(string action);
    /// <summary>False when the game will not stop right now. Never forces.</summary>
    bool TryStop();

    /// <summary>Null when there is no such skill.</summary>
    int? Level(string skill);
    int? LevelCap(string skill);
    /// <summary>How many are in the bank. Null when no single item has that name.</summary>
    long? Have(string item);
    /// <summary>Whether a quest ("MQ2"), or one of its steps ("MQ2/3"), is done. Null when there is no such quest or step.</summary>
    bool? QuestDone(string quest);

    /// <summary>What is wrong with a one-off command, found without running it, or null. Place: the argument.</summary>
    Problem? CheckCommand(string command, JsonElement args);
    Outcome Run(string command, JsonElement args);

    /// <summary>The kinds of farm plot: "Allotments", "Herbs".</summary>
    IReadOnlyList<string> FarmCategories { get; }
    /// <summary>By id or name. Null when there is no such crop.</summary>
    CropFacts? FindCrop(string crop);
    IReadOnlyList<PlotFacts> Plots { get; }
    /// <summary>By id or name. Null when there is no such animal.</summary>
    AnimalFacts? FindAnimal(string animal);
    IReadOnlyList<PenFacts> Pens { get; }
    long Gold { get; }
    /// <summary>An upgrade in the shop or a farm plot, by id. Null when there is no such thing.</summary>
    PurchaseFacts? FindPurchase(string id);
    /// <summary>
    /// One piece of work on a plot (harvest, compost with an item, plant a crop, water) or on the pen of a land (pet,
    /// repair, add an animal), or buy, for an upgrade or a plot. Leaves alone what the character is doing.
    /// </summary>
    Outcome Tend(string what, string place, string? with);

    /// <summary>Low-health protection for dangerous actions; 0 switches it off.</summary>
    void SetSafety(double minHealthPercent);
    /// <summary>Once after the character died: what the death cost ("1 Bronze Sword"), or "" when it cost nothing. Null otherwise.</summary>
    string? TakeDeath();
    /// <summary>Why the low-health protection stopped an action, once, or null.</summary>
    string? TakeSafetyStop();
    /// <summary>Once after the game itself, and not the player, moved the fight to another enemy: Auto Slayer, after a finished task.</summary>
    bool TakeSlayerSwitch();
    bool BankFull { get; }
    /// <summary>The most time away from the game that the game itself makes up for.</summary>
    double MaxAwayMs { get; }
}
