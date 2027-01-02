using GamesByMalcs.Melvor2.Data.Currencies;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.CombatFood;
using GamesByMalcs.Melvor2.Components.CraftingAction;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Data.Recipes;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Astrology;
using GamesByMalcs.Melvor2.Entities.Bank;
using GamesByMalcs.Melvor2.Entities.Beastcrafting;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Cooking;
using GamesByMalcs.Melvor2.Entities.Crafting;
using GamesByMalcs.Melvor2.Entities.Firemaking;
using GamesByMalcs.Melvor2.Entities.Fishing;
using GamesByMalcs.Melvor2.Entities.Fletching;
using GamesByMalcs.Melvor2.Entities.Herblore;
using GamesByMalcs.Melvor2.Entities.Hunting;
using GamesByMalcs.Melvor2.Entities.Mining;
using GamesByMalcs.Melvor2.Entities.Runecrafting;
using GamesByMalcs.Melvor2.Entities.Smithing;
using GamesByMalcs.Melvor2.Entities.Thieving;
using GamesByMalcs.Melvor2.Entities.Woodcutting;

namespace MelvorBridge;

/// <summary>
/// One thing the character can be told to do: a tree, a recipe, a monster, a dungeon...
/// Unlocked: what the game's own screen asks before it shows the target and lets it be clicked.
/// Begin: selects the target and starts it, the way a click does. It never starts anything else.
/// </summary>
public sealed record GameAction(string Skill, string LocalId, string Name, ActionComponent Component,
    Func<bool> Unlocked, Func<bool> Selected, Action Begin)
{
    public string Id => $"{Skill}/{LocalId}";
    /// <summary>What one run uses up, as the game's data gives it.</summary>
    public RecipeIngredients? Costs { get; init; }
    /// <summary>Asks the game itself what the action is short of, where it has a say beyond <see cref="Costs"/>. Null: nothing.</summary>
    public Func<string?>? Lacks { get; init; }
    public IReadOnlyList<ItemQuantity> Products { get; init; } = [];
    public object? Details { get; init; }
    public bool Running => Component.IsStarted && Selected();
}

/// <summary>
/// Typed access to the parts of the running game the bridge uses. How each skill selects and starts its target was
/// learned from Task Queue in NelDaSi/melvor-mods (MIT, see THIRD-PARTY-NOTICES.md).
/// </summary>
public sealed class World(Game game)
{
    public Game Game { get; } = game;
    public T Entity<T>() => Game.Entities.GetAllObjects().OfType<T>().First();
    public T? Find<T>() where T : class => Game.Entities.GetAllObjects().OfType<T>().FirstOrDefault();
    public BankEntity Bank => Entity<BankEntity>();
    public CombatEntity Combat => Entity<CombatEntity>();

    /// <summary>The best trap for this animal that is in the bank. The game lists them from basic to best.</summary>
    static Item? TrapInBank(HuntingActionComponent hunting, ActiveHuntingAnimal animal) =>
        animal.CompatibleTraps.LastOrDefault(t => hunting.Inventory.GetQuantity(t) > 0);

    /// <summary>The game can list an action that stopped itself while it was starting, so only one that runs counts.</summary>
    public ActionComponent? ActiveComponent => Game.ActionManager.ActiveActions.FirstOrDefault(a => a.IsStarted);
    public string? RunningName => ActiveComponent is { } a ? $"{a.Entity.DisplayName}: {a.CurrentDescription?.DisplayName}" : null;
    /// <summary>Combat, Thieving and Agility can hurt; the game gives exactly those a food slot.</summary>
    public bool ActionIsDangerous => ActiveComponent?.Entity is IFoodEntity;
    public FoodComponent? ActiveFood => (ActiveComponent?.Entity as IFoodEntity)?.Food;

    /// <summary>A thieving stun: the game's own Start and Stop buttons are disabled until it is over.</summary>
    public bool Stunned => ActiveComponent is ThievingActionComponent { StunState: ThievingStunState.Stunned };

    /// <summary>
    /// Stops what is running. False when it may not stop right now: during a stun, which a stop would cut short.
    /// Never forced.
    /// </summary>
    public bool TryStop() => !Stunned && Game.ActionManager.TryStopActive();

    /// <summary>Why the running action stands still: a fight paused by the player, or by the game when certain enemies appear.</summary>
    public string? Held => ActiveComponent is CombatActionComponent { IsPaused: true } ? "The fight is paused in the game" : null;

    /// <summary>The first thing the action is short of, by name, or null when it has what it needs.</summary>
    public string? Missing(GameAction x) => x.Lacks != null ? x.Lacks() : Short(x.Costs);

    public string? Short(RecipeIngredients? costs) => costs == null ? null
        : costs.Items.FirstOrDefault(i => Bank.Inventory.GetQuantity(i.Item) < i.Quantity) is { } item ? $"{item.Item.DisplayName}"
        : costs.Currencies.FirstOrDefault(c => Bank.Wallet.GetQuantity(c.Currency) < c.Quantity) is { } money ? $"{money.Currency.DisplayName}" : null;

    public string? ShortBesidesGold(RecipeIngredients costs) =>
        costs.Items.FirstOrDefault(i => Bank.Inventory.GetQuantity(i.Item) < i.Quantity) is { } item ? $"{item.Item.DisplayName}"
        : costs.Currencies.FirstOrDefault(c => c.Currency.Id != CurrencyIds.GoldPieces && Bank.Wallet.GetQuantity(c.Currency) < c.Quantity) is { } money ? $"{money.Currency.DisplayName}" : null;

    public static bool Met(ConditionGroup? group) => group == null || group.AreMet;

    public IEnumerable<GameAction> Actions()
    {
        if (Find<WoodcuttingEntity>() is { } wc)
            foreach (var t in wc.Action.Trees.Values)
                yield return new("Woodcutting", t.Recipe.LocalId, $"{t.Recipe.DisplayName}", wc.Action,
                    () => t.Recipe.Requirements.AreMet && Met(t.Recipe.DisplayRequirements),
                    () => ReferenceEquals(wc.Action.CuttingTree, t), () => wc.Action.SelectTree(t)) { Products = [t.Recipe.Product] };

        if (Find<MiningEntity>() is { } mn)
            foreach (var r in mn.Action.Rocks.Values)
                yield return new("Mining", r.Recipe.LocalId, $"{r.Recipe.DisplayName}", mn.Action,
                    () => r.Recipe.Requirements.AreMet && Met(r.Recipe.DisplayRequirements),
                    () => ReferenceEquals(mn.Action.CurrentRock, r), () => mn.Action.SelectRock(r)) { Products = [r.Recipe.Product] };

        if (Find<FishingEntity>() is { } fs)
            foreach (var (recipe, active) in fs.Action.Recipes)
                yield return new("Fishing", recipe.LocalId, $"{recipe.DisplayName} ({recipe.Location.DisplayName})", fs.Action,
                    () => recipe.Requirements.AreMet && Met(recipe.DisplayRequirements) && Met(recipe.Location.Requirements) && Met(recipe.Location.DisplayRequirements),
                    () => ReferenceEquals(fs.Action.CurrentRecipe, active),
                    () => { fs.Action.SetCurrentLocation(active.ActiveLocation); fs.Action.SelectRecipe(active); });

        if (Find<ThievingEntity>() is { } th)
            foreach (var (recipe, active) in th.Action.ActiveRecipes)
                yield return new("Thieving", recipe.LocalId, $"{recipe.DisplayName} ({recipe.Category.DisplayName})", th.Action,
                    () => th.Action.CanThieveRecipe(active) && Met(recipe.DisplayRequirements) && Met(recipe.Category.DisplayRequirements),
                    () => ReferenceEquals(th.Action.CurrentRecipe, active),
                    () =>
                    {
                        if (th.Action.ActiveLocations.TryGetValue(recipe.Category, out var place)) th.Action.SelectCategory(place);
                        th.Action.TryStartActiveRecipe(active);
                    }) { Details = new { successChance = th.Action.GetSuccessChance(active) } };

        if (Find<HuntingEntity>() is { } hu)
            foreach (var (animal, active) in hu.Action.Animals)
                yield return new("Hunting", animal.LocalId, $"{animal.DisplayName} ({active.Location.Location.DisplayName})", hu.Action,
                    () => HuntingActionComponent.AreAnimalRequirementsMet(active),
                    () => ReferenceEquals(hu.Action.CurrentAnimal, active),
                    () =>
                    {
                        hu.Action.SelectLocation(active.Location);
                        hu.Action.SelectAnimal(active);
                        // The game keeps its old choice when it refuses this one, and would then track that.
                        if (!ReferenceEquals(hu.Action.SelectedAnimal, active)) return;
                        // No trap chosen yet, or none left of it: take the best kind in the bank, as the game's own swap does.
                        if (!hu.Action.CanTrackAnimal(active) && TrapInBank(hu.Action, active) is { } trap) active.SelectTrap(trap);
                        hu.Action.StartTracking();
                    })
                    {
                        Lacks = () => hu.Action.CanTrackAnimal(active) || TrapInBank(hu.Action, active) != null ? null
                            : active.CompatibleTraps.Count > 0 ? $"{(active.SelectedTrap ?? active.CompatibleTraps[0]).DisplayName}" : "a trap for it",
                        Details = new { trap = active.SelectedTrap?.Id, trapless = active.TraplessEnabled, canTrack = hu.Action.CanTrackAnimal(active) },
                    };

        if (Find<AgilityEntity>() is { } ag)
            foreach (var (course, active) in ag.Action.Courses)
                yield return new("Agility", course.LocalId, $"{course.DisplayName}", ag.Action,
                    () => active.ActivePaths.Count > 0 && course.Requirements.AreMet && Met(course.DisplayRequirements)
                        && Met(course.Location.Requirements) && Met(course.Location.DisplayRequirements),
                    () => ReferenceEquals(ag.Action.CurrentCourse, active), () =>
                    {
                        // A course that was never opened has no route yet; the game asks for one first. Take its first one.
                        if (active.SelectedPath == null) active.SelectPath(active.ActivePaths.Values.First());
                        ag.Action.SelectCourse(active);
                    })
                    { Costs = course.EntryCost, Details = new { pathChosen = active.SelectedPath != null } };

        if (Find<AstrologyEntity>() is { } astro)
            foreach (var (stars, active) in astro.Action.ActiveConstellations)
                yield return new("Astrology", stars.LocalId, $"{stars.DisplayName}", astro.Action,
                    () => AstrologyActionComponent.AreConstellationRequirementsMet(active),
                    () => ReferenceEquals(astro.Action.StudiedConstellation, active),
                    () => { astro.Action.SelectedConstellation = active; astro.Action.StudyConstellation(active); });

        if (Find<FiremakingEntity>() is { } fm)
            foreach (var a in Recipes("Firemaking", fm.Action, r => (r.Ingredients, r.Products))) yield return a;
        if (Find<CookingEntity>() is { } ck)
            foreach (var a in Recipes("Cooking", ck.Action, r => (r.Ingredients, r.Products))) yield return a;
        if (Find<HerbloreEntity>() is { } hb)
            foreach (var a in Recipes("Herblore", hb.Action, r => (r.Ingredients, r.Products))) yield return a;
        foreach (var (skill, component) in new[]
                 {
                     ("Smithing", Find<SmithingEntity>()?.Action), ("Crafting", Find<CraftingEntity>()?.Action), ("Fletching", Find<FletchingEntity>()?.Action),
                     ("Runecrafting", Find<RunecraftingEntity>()?.Action), ("Beastcrafting", Find<BeastcraftingEntity>()?.Action),
                 })
            if (component != null)
                foreach (var a in Recipes(skill, component, r => (r.Ingredients, r.Products))) yield return a;

        CombatEntity cb = Combat;
        foreach (var active in cb.Areas.ActiveAreas.Values)
            if (active.Area is CombatArea area)
                foreach (var enemy in area.Enemies)
                    yield return new("Combat", $"{area.LocalId}/{enemy.LocalId}", $"{enemy.DisplayName} ({area.DisplayName})", cb.Action,
                        () => active.UnlockRequirements.AreMet && active.DisplayRequirements.AreMet && enemy.Requirements.AreMet && Met(enemy.DisplayRequirements),
                        () => ReferenceEquals(cb.Areas.CurrentArea?.Area, area) && ReferenceEquals(cb.Areas.SelectedEnemy, enemy),
                        () => cb.Areas.SelectEnemy(area, enemy)) { Details = new { combatLevel = enemy.CombatLevel } };
            else if (active.Area is Dungeon dungeon)
                yield return new("Combat", "dungeon/" + dungeon.LocalId, $"Dungeon: {dungeon.DisplayName}", cb.Action,
                    () => active.UnlockRequirements.AreMet && active.DisplayRequirements.AreMet,
                    () => ReferenceEquals(cb.Areas.CurrentArea?.Area, dungeon), () => cb.Areas.SelectDungeon(dungeon));
    }

    IEnumerable<GameAction> Recipes<TRecipe, TActive>(string skill, CraftingActionComponent<TRecipe, TActive> component,
        Func<TRecipe, (RecipeIngredients Costs, IEnumerable<ItemQuantity> Products)> read)
        where TRecipe : class, ICraftingRecipe, INamespacedDataClass<TRecipe> where TActive : class, IActiveCraftingRecipe
    {
        foreach (var (recipe, active) in component.ActiveRecipes)
        {
            var info = read(recipe);
            // The game's own test: the recipe's requirements and, where recipes are sorted into categories, the category's.
            yield return new(skill, recipe.LocalId, $"{recipe.DisplayName}", component, () => component.AreRecipeRequirementsMet(active),
                () => ReferenceEquals(component.CreatingRecipe ?? component.SelectedRecipe, active),
                () =>
                {
                    component.SelectRecipe(active);
                    // The game keeps its old choice when it refuses this one, and would then make that.
                    if (ReferenceEquals(component.SelectedRecipe, active)) component.StartCreating();
                })
                {
                    Costs = info.Costs, Products = [.. info.Products],
                    // The game counts what a run really costs, after bonuses, and whether the product fits in the bank.
                    Lacks = () => component.CanCreateRecipe(active) ? null : Short(info.Costs) ?? "bank space",
                };
        }
    }
}
