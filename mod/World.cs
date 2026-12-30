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

/// <summary>One thing the character can be told to do: a tree, a recipe, a monster, a dungeon...</summary>
public sealed record GameAction(string Skill, string LocalId, string Name, ActionComponent Component,
    Func<bool> Unlocked, Func<bool> Selected, Action Select)
{
    public string Id => $"{Skill}/{LocalId}";
    public RecipeIngredients? Costs { get; init; }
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

    public ActionComponent? ActiveComponent => Game.ActionManager.ActiveActions.FirstOrDefault();
    public string? RunningName => ActiveComponent is { } a ? $"{a.Entity.DisplayName}: {a.CurrentDescription?.DisplayName}" : null;
    /// <summary>Combat, Thieving and Agility can hurt; the game gives exactly those a food slot.</summary>
    public bool ActionIsDangerous => ActiveComponent?.Entity is IFoodEntity;
    public FoodComponent? ActiveFood => (ActiveComponent?.Entity as IFoodEntity)?.Food;

    static bool Met(ConditionGroup? group) => group == null || group.AreMet;

    public IEnumerable<GameAction> Actions()
    {
        if (Find<WoodcuttingEntity>() is { } wc)
            foreach (var t in wc.Action.Trees.Values)
                yield return new("Woodcutting", t.Recipe.LocalId, $"{t.Recipe.DisplayName}", wc.Action,
                    () => t.Recipe.Requirements.AreMet && t.Recipe.ShowInMilestones,
                    () => ReferenceEquals(wc.Action.CuttingTree, t), () => wc.Action.SelectTree(t)) { Products = [t.Recipe.Product] };

        if (Find<MiningEntity>() is { } mn)
            foreach (var r in mn.Action.Rocks.Values)
                yield return new("Mining", r.Recipe.LocalId, $"{r.Recipe.DisplayName}", mn.Action,
                    () => r.Recipe.Requirements.AreMet && r.Recipe.ShowInMilestones,
                    () => ReferenceEquals(mn.Action.CurrentRock, r), () => mn.Action.SelectRock(r)) { Products = [r.Recipe.Product] };

        if (Find<FishingEntity>() is { } fs)
            foreach (var (recipe, active) in fs.Action.Recipes)
                yield return new("Fishing", recipe.LocalId, $"{recipe.DisplayName} ({recipe.Location.DisplayName})", fs.Action,
                    () => recipe.Requirements.AreMet && recipe.ShowInMilestones,
                    () => ReferenceEquals(fs.Action.CurrentRecipe, active),
                    () => { fs.Action.SetCurrentLocation(active.ActiveLocation); fs.Action.SelectRecipe(active); });

        if (Find<ThievingEntity>() is { } th)
            foreach (var (recipe, active) in th.Action.ActiveRecipes)
                yield return new("Thieving", recipe.LocalId, $"{recipe.DisplayName} ({recipe.Category.DisplayName})", th.Action,
                    () => th.Action.CanThieveRecipe(active) && recipe.ShowInMilestones,
                    () => ReferenceEquals(th.Action.CurrentRecipe, active),
                    () =>
                    {
                        if (th.Action.ActiveLocations.TryGetValue(recipe.Category, out var place)) th.Action.SelectCategory(place);
                        th.Action.TryStartActiveRecipe(active);
                    }) { Details = new { successChance = th.Action.GetSuccessChance(active) } };

        if (Find<HuntingEntity>() is { } hu)
            foreach (var (animal, active) in hu.Action.Animals)
                yield return new("Hunting", animal.LocalId, $"{animal.DisplayName} ({active.Location.Location.DisplayName})", hu.Action,
                    () => HuntingActionComponent.AreAnimalRequirementsMet(active) && HuntingActionComponent.AreLocationRequirementsMet(active.Location),
                    () => ReferenceEquals(hu.Action.CurrentAnimal, active),
                    () => { hu.Action.SelectLocation(active.Location); hu.Action.SelectAnimal(active); })
                    { Details = new { trap = active.SelectedTrap?.Id, trapless = active.TraplessEnabled, canTrack = hu.Action.CanTrackAnimal(active) } };

        if (Find<AgilityEntity>() is { } ag)
            foreach (var (course, active) in ag.Action.Courses)
                yield return new("Agility", course.LocalId, $"{course.DisplayName}", ag.Action,
                    () => active.SelectedPath != null && course.Requirements.AreMet && Met(course.DisplayRequirements),
                    () => ReferenceEquals(ag.Action.CurrentCourse, active), () => ag.Action.SelectCourse(active));

        if (Find<AstrologyEntity>() is { } astro)
            foreach (var (stars, active) in astro.Action.ActiveConstellations)
                yield return new("Astrology", stars.LocalId, $"{stars.DisplayName}", astro.Action,
                    () => AstrologyActionComponent.AreConstellationRequirementsMet(active) && stars.ShowInMilestones,
                    () => ReferenceEquals(astro.Action.StudiedConstellation, active),
                    () => { astro.Action.SelectedConstellation = active; astro.Action.StudyConstellation(active); });

        if (Find<FiremakingEntity>() is { } fm)
            foreach (var a in Recipes("Firemaking", fm.Action, r => (r.Requirements.AreMet && r.ShowInMilestones, r.Ingredients, r.Products))) yield return a;
        if (Find<CookingEntity>() is { } ck)
            foreach (var a in Recipes("Cooking", ck.Action, r => (r.Requirements.AreMet && r.ShowInMilestones, r.Ingredients, r.Products))) yield return a;
        if (Find<HerbloreEntity>() is { } hb)
            foreach (var a in Recipes("Herblore", hb.Action, r => (r.Requirements.AreMet && r.ShowInMilestones, r.Ingredients, r.Products))) yield return a;
        foreach (var (skill, component) in new[]
                 {
                     ("Smithing", Find<SmithingEntity>()?.Action), ("Crafting", Find<CraftingEntity>()?.Action), ("Fletching", Find<FletchingEntity>()?.Action),
                     ("Runecrafting", Find<RunecraftingEntity>()?.Action), ("Beastcrafting", Find<BeastcraftingEntity>()?.Action),
                 })
            if (component != null)
                foreach (var a in Recipes(skill, component, r => (r.Requirements.AreMet && r.ShowInMilestones, r.Ingredients, r.Products))) yield return a;

        CombatEntity cb = Combat;
        foreach (var active in cb.Areas.ActiveAreas.Values)
            if (active.Area is CombatArea area)
                foreach (var enemy in area.Enemies)
                    yield return new("Combat", $"{area.LocalId}/{enemy.LocalId}", $"{enemy.DisplayName} ({area.DisplayName})", cb.Action,
                        () => active.UnlockRequirements.AreMet && enemy.Requirements.AreMet,
                        () => ReferenceEquals(cb.Areas.CurrentArea?.Area, area) && ReferenceEquals(cb.Areas.SelectedEnemy, enemy),
                        () => cb.Areas.SelectEnemy(area, enemy)) { Details = new { combatLevel = enemy.CombatLevel } };
            else if (active.Area is Dungeon dungeon)
                yield return new("Combat", "dungeon/" + dungeon.LocalId, $"Dungeon: {dungeon.DisplayName}", cb.Action,
                    () => active.UnlockRequirements.AreMet, () => ReferenceEquals(cb.Areas.CurrentArea?.Area, dungeon), () => cb.Areas.SelectDungeon(dungeon));
    }

    static IEnumerable<GameAction> Recipes<TRecipe, TActive>(string skill, CraftingActionComponent<TRecipe, TActive> component,
        Func<TRecipe, (bool Unlocked, RecipeIngredients Costs, IEnumerable<ItemQuantity> Products)> read)
        where TRecipe : class, ICraftingRecipe, INamespacedDataClass<TRecipe> where TActive : class, IActiveCraftingRecipe
    {
        foreach (var (recipe, active) in component.ActiveRecipes)
        {
            var info = read(recipe);
            yield return new(skill, recipe.LocalId, $"{recipe.DisplayName}", component, () => read(recipe).Unlocked,
                () => ReferenceEquals(component.CreatingRecipe ?? component.SelectedRecipe, active), () => component.SelectRecipe(active))
                { Costs = info.Costs, Products = [.. info.Products] };
        }
    }
}
