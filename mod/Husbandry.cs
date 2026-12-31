using GamesByMalcs.Melvor2.Data.Recipes;
using GamesByMalcs.Melvor2.Data.Currencies;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities.Farming;
using GamesByMalcs.Melvor2.Entities.Ranching;
using MelvorBridge.Plans;

namespace MelvorBridge;

/// <summary>Farm plots, land, pens and animals: what the game's farming and ranching pages show, and their buttons.</summary>
static class Husbandry
{
    const StringComparison AnyCase = StringComparison.OrdinalIgnoreCase;
    public static readonly string[] RanchWork = ["buy_land", "build", "add", "pet", "repair"];

    static CommandException Refused(string why) => new("refused", why);

    static FarmingPassiveComponent Farm(World w) => w.Entity<FarmingEntity>().Passive;
    static RanchingPassiveComponent Ranch(World w) => w.Entity<RanchingEntity>().Passive;

    // ---- farm ----

    public static IReadOnlyList<string> FarmCategories(World w) => [.. Farm(w).ActiveCategories.Values.Select(c => $"{c.Data.DisplayName}")];

    static FarmingRecipe? Recipe(World w, string crop) => Farm(w).ActiveCategories.Values.SelectMany(c => c.Recipes) is var all
        ? all.FirstOrDefault(r => r.LocalId.Equals(crop, AnyCase)) ?? all.FirstOrDefault(r => $"{r.DisplayName}".Equals(crop, AnyCase)) : null;

    public static CropFacts? FindCrop(World w, string crop) => Recipe(w, crop) is not { } r ? null
        : new(r.LocalId, $"{r.DisplayName}", $"{r.Category.DisplayName}", World.Met(r.Requirements) && World.Met(r.DisplayRequirements), w.Short(r.Ingredients));

    public static IReadOnlyList<PlotFacts> Plots(World w) =>
        [.. from c in Farm(w).ActiveCategories.Values
            from p in c.Plots
            where p.IsPurchased
            select new PlotFacts(p.Plot.LocalId, $"{c.Data.DisplayName}", (p.PlantedRecipe ?? p.SelectedRecipe)?.Recipe.LocalId, p.CanHarvest, p.State.CanPlant, p.CanWater,
                p.State.CanCompost && p.Plot.Category.CanCompost && p.CurrentCompost == null, CompostOn(p), IsBin(p.Plot.Category), MinutesLeft(p))];

    static bool IsBin(FarmingCategory kind) => kind.LocalId == "CompostBins";

    public static string? CompostOn(ActiveFarmingPlot plot) => plot.CurrentCompost?.Item.DisplayName.ToString();

    /// <summary>Until what grows in the plot is ripe. Null when nothing is growing.</summary>
    public static double? MinutesLeft(ActiveFarmingPlot plot) =>
        !plot.CanHarvest && plot.State.Timer is { IsStopped: false } timer ? Math.Round(timer.WaitTime * (1 - timer.Progress) / 60000, 1) : null;

    /// <summary>All compost: in the bank, on the plots, and in the bins.</summary>
    public static object CompostInfo(World w)
    {
        var plots = Farm(w).ActivePlots.Values;
        return new
        {
            bank = w.Game.Data.GetDataRegistryOutput<Item>().GetAllObjects().Where(i => i.Capabilities.Contains<CompostCapability>())
                .Select(i => new { id = i.Id, name = $"{i.DisplayName}", have = (long)w.Bank.Inventory.GetQuantity(i) }).ToList(),
            plots = plots.Where(p => p.IsPurchased && p.Plot.Category.CanCompost)
                .Select(p => new { id = p.Plot.LocalId, planted = p.PlantedRecipe?.DisplayName.ToString(), compost = CompostOn(p), ready = p.CanHarvest, readyInMinutes = MinutesLeft(p) }).ToList(),
            bins = plots.Where(p => IsBin(p.Plot.Category)).Select(p => new
            {
                id = p.Plot.LocalId, owned = p.IsPurchased, canBuy = Commands.CanBuyPlot(p), making = p.PlantedRecipe?.DisplayName.ToString(),
                gives = p.PlantedRecipe?.Recipe.Product.Quantity, ready = p.CanHarvest, readyInMinutes = MinutesLeft(p),
            }).ToList(),
        };
    }

    // ---- ranch ----

    static ActiveRanchingLand Land(World w, string id) =>
        Ranch(w).ActiveLand.Values.FirstOrDefault(l => l.Land.LocalId.Equals(id, AnyCase) || $"{l.Land.DisplayName}".Equals(id, AnyCase))
        ?? throw new CommandException("not_found", $"There is no land '{id}'. 'ranch' lists them.");

    static IEnumerable<RanchingEnclosure> Pens(World w) => Ranch(w).ActiveLand.Values.SelectMany(l => l.DummyActiveEnclosures.Keys).Distinct();

    static RanchingEnclosure Pen(World w, string id) => Pens(w).FirstOrDefault(p => p.LocalId.Equals(id, AnyCase) || $"{p.DisplayName}".Equals(id, AnyCase))
        ?? throw new CommandException("not_found", $"There is no pen '{id}'. 'ranch' lists them.");

    static IEnumerable<RanchingAnimal> Animals(World w) => Pens(w).SelectMany(p => p.Animals).Distinct();

    static RanchingAnimal? Animal(World w, string id) =>
        Animals(w).FirstOrDefault(a => a.LocalId.Equals(id, AnyCase) || a.DisplayName.GetPluralText(1).Equals(id, AnyCase) || a.DisplayName.GetPluralText(2).Equals(id, AnyCase));

    static bool Unlocked(RanchingAnimal a) => World.Met(a.Requirements) && World.Met(a.DisplayRequirements);
    static bool Unlocked(RanchingEnclosure p) => World.Met(p.Requirements) && World.Met(p.DisplayRequirements);

    internal static long GoldIn(RecipeIngredients costs) => costs.Currencies.Where(c => c.Currency.Id == CurrencyIds.GoldPieces).Sum(c => c.Quantity);

    public static AnimalFacts? FindAnimal(World w, string animal)
    {
        if (Animal(w, animal) is not { } a) return null;
        string? missing = a.PurchaseCosts.Items.FirstOrDefault(i => w.Bank.Inventory.GetQuantity(i.Item) < i.Quantity)?.Item.DisplayName.ToString();
        return new(a.LocalId, a.DisplayName.GetPluralText(1), Unlocked(a), GoldIn(a.PurchaseCosts), missing);
    }

    public static IReadOnlyList<PenFacts> PenFacts(World w) =>
        [.. from l in Ranch(w).ActiveLand.Values
            where l.IsPurchased && l.ActiveEnclosure != null
            let p = l.ActiveEnclosure
            select new PenFacts(l.Land.LocalId, p.ActiveAnimals.GroupBy(a => a.Recipe.LocalId).ToDictionary(g => g.Key, g => g.Count()),
                [.. p.CurrentEnclosure.Animals.Select(a => a.LocalId)], p.CurrentEnclosure.AnimalLimit - p.ActiveAnimals.Count, p.Maintenance, p.AnimalsWantingPets)];

    public static long Gold(World w) => w.Bank.Wallet.Stacks.Where(s => s.Key.Id == CurrencyIds.GoldPieces).Sum(s => s.Value.Quantity);

    static object Cost(World w, RecipeIngredients costs) =>
        costs.Items.Select(i => new { id = i.Item.Id, quantity = (long)i.Quantity, have = (long)w.Bank.Inventory.GetQuantity(i.Item) })
            .Concat(costs.Currencies.Select(c => new { id = c.Currency.Id, quantity = (long)c.Quantity, have = (long)w.Bank.Wallet.GetQuantity(c.Currency) })).ToList();

    public static object RanchInfo(World w) => new
    {
        lands = Ranch(w).ActiveLand.Values.Select(l => new
        {
            id = l.Land.LocalId, owned = l.IsPurchased, unlocked = World.Met(l.Land.Requirements), cost = l.IsPurchased ? null : Cost(w, l.Land.Costs),
            pen = l.ActiveEnclosure is not { } p ? null : new
            {
                id = p.CurrentEnclosure.LocalId, name = $"{p.CurrentEnclosure.DisplayName}", limit = p.CurrentEnclosure.AnimalLimit, maintenance = Math.Round(p.Maintenance, 2), upgradesTo = p.NextEnclosure?.LocalId,
                animals = p.ActiveAnimals.Select(a => new
                {
                    id = a.Recipe.LocalId, variant = $"{a.CurrentVariant.Variant.DisplayName}", happiness = Math.Round(a.Happiness, 2), hunger = Math.Round(a.Hunger, 2), sick = a.IsSick, wantsPet = a.Recipe.RequiresPets && a.WantsPets,
                    diesInHours = Math.Round(a.LifespanTicks / 60, 1),
                }).ToList(),
            },
        }).ToList(),
        pens = Pens(w).Where(Unlocked).Select(p => new { id = p.LocalId, name = $"{p.DisplayName}", limit = p.AnimalLimit, animals = p.Animals.Select(a => a.LocalId).ToList(), cost = Cost(w, p.Costs) }).ToList(),
        animals = Animals(w).Select(a => new
        {
            id = a.LocalId, name = a.DisplayName.GetPluralText(1), unlocked = Unlocked(a), cost = Cost(w, a.PurchaseCosts),
            givesHourly = a.Products.Select(p => new { id = p.Item.Id, quantity = p.Quantity }).ToList(), eatsHourly = a.Eats.Select(p => new { id = p.Item.Id, quantity = p.Quantity }).ToList(),
        }).ToList(),
    };

    /// <summary>What is wrong with a ranch_do that a plan wants to run later: the argument at fault and why, or null.</summary>
    public static void CheckRanch(World w, string what, string land, string? with, Action<string> at)
    {
        at("do");
        if (!RanchWork.Contains(what)) throw new CommandException("bad_request", $"'do' must be one of: {string.Join(", ", RanchWork)}");
        at("land");
        Land(w, land);
        at("with");
        if (what is "build" or "add" && with == null) throw new CommandException("bad_request", what == "build" ? "'with' must name the pen to build" : "'with' must name the animal to add");
        if (what == "build") Pen(w, with!);
        if (what == "add" && Animal(w, with!) == null) throw new CommandException("not_found", $"There is no animal '{with}'. 'ranch' lists them.");
    }

    public static object RanchDo(World w, string what, string landId, string? with)
    {
        CheckRanch(w, what, landId, with, _ => { });
        ActiveRanchingLand land = Land(w, landId);
        string name = land.Land.LocalId;
        if (what == "buy_land")
        {
            if (land.IsPurchased) throw Refused($"{name} is yours already");
            if (!World.Met(land.Land.Requirements)) throw Refused($"{name} is locked");
            Afford(land.Land.Costs, name);
            land.PurchaseLand();
            return land.IsPurchased ? new { done = what, land = name } : throw Refused($"The game did not sell {name}");
        }
        if (!land.IsPurchased) throw Refused($"{name} is not yours yet");
        ActiveRanchingEnclosure? pen = land.ActiveEnclosure;
        if (what == "build")
        {
            RanchingEnclosure wanted = Pen(w, with!);
            if (pen?.CurrentEnclosure == wanted) throw Refused($"{name} has a {wanted.DisplayName} already");
            // Building something else would drive out the animals; that is left to the player.
            if (pen != null && !pen.IsUpgradeOfCurrent(wanted)) throw Refused($"{name} has a {pen.CurrentEnclosure.DisplayName}, and a {wanted.DisplayName} is not an upgrade of it");
            if (!Unlocked(wanted)) throw Refused($"{wanted.DisplayName} is locked");
            Afford(wanted.Costs, $"{wanted.DisplayName}");
            if (pen != null) pen.UpgradeTo(wanted);
            else land.BuildEnclosure(wanted);
            return land.ActiveEnclosure?.CurrentEnclosure == wanted ? new { done = what, land = name, pen = wanted.LocalId } : throw Refused($"The game did not build a {wanted.DisplayName}");
        }
        if (pen == null) throw Refused($"{name} has no pen");
        switch (what)
        {
            case "add":
                RanchingAnimal animal = Animal(w, with!)!;
                string one = animal.DisplayName.GetPluralText(1);
                if (!Unlocked(animal)) throw Refused($"{one} is locked");
                if (!pen.CurrentEnclosure.Animals.Contains(animal)) throw Refused($"A {pen.CurrentEnclosure.DisplayName} is not for {one}");
                if (!pen.CanAddNewAnimal(animal)) throw Refused($"The pen on {name} is full");
                if (!pen.AddNewAnimal(animal, isFree: false)) throw Refused($"There is not enough to buy a {one}");
                break;
            case "pet":
                if (pen.AnimalsWantingPets == 0) throw Refused($"No animal on {name} wants to be petted");
                pen.PetAllAnimals();
                break;
            case "repair":
                if (pen.Maintenance >= 1) throw Refused($"The pen on {name} needs no repair");
                pen.Repair();
                if (pen.Maintenance < 1) throw Refused($"There is not enough to repair the pen on {name}");
                break;
        }
        return new { done = what, land = name };

        void Afford(RecipeIngredients costs, string what)
        {
            if (w.Short(costs) is { } missing) throw Refused($"Not enough {missing} for {what}");
        }
    }

    // ---- upkeep ----

    /// <summary>One piece of work for a plan's upkeep. Throws when it did not happen.</summary>
    public static void Tend(World w, string what, string place, string? with)
    {
        if (RanchWork.Contains(what))
        {
            RanchDo(w, what, place, with);
            return;
        }
        ActiveFarmingPlot plot = Farm(w).ActivePlots.Values.First(p => p.Plot.LocalId == place);
        switch (what)
        {
            case "harvest":
                plot.Harvest();
                if (plot.CanHarvest) throw Refused("the bank is full");
                break;
            case "compost":
                plot.SelectCompost(Commands.FindItem(w, with!));
                if (!plot.CanCompost) throw Refused("the plot takes no compost now");
                plot.Compost();
                break;
            case "plant":
                plot.SelectRecipe(Recipe(w, with!)!);
                if (!plot.CanPlantSelectedRecipe()) throw Refused($"{with} cannot be planted now");
                plot.Plant();
                break;
            case "water": plot.Water(); break;
        }
    }
}
