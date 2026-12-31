using System.Text.Json;

namespace MelvorBridge.Plans;

/// <summary>What to look after beside the steps. None of it needs the character, so it goes on whatever that is doing.</summary>
public sealed record Upkeep(FarmUpkeep? Farm, RanchUpkeep? Ranch, UpgradeUpkeep? Upgrades);

/// <summary>Buy: ids of upgrades and farm plots, the most important first. KeepGold: buying one never leaves less than this.</summary>
public sealed record UpgradeUpkeep(IReadOnlyList<string> Buy, long KeepGold);

/// <summary>Plant: crops by kind of plot, the best one first. Kinds that are not in it get the crop they had.</summary>
public sealed record FarmUpkeep(IReadOnlyDictionary<string, IReadOnlyList<string>> Plant, bool Water, string? Compost);

/// <summary>Animals: how many of each to have. KeepGold: buying an animal never leaves less than this.</summary>
public sealed record RanchUpkeep(bool Pet, bool Repair, IReadOnlyDictionary<string, int> Animals, long KeepGold);

public static partial class PlanParser
{
    static Upkeep? ParseUpkeep(JsonElement e, List<Problem> problems)
    {
        const string At = "upkeep";
        if (e.ValueKind != JsonValueKind.Object || !e.EnumerateObject().Any())
        {
            problems.Add(new(At, "Must be a mapping with farm, ranch or upgrades, like {farm: true}."));
            return null;
        }
        Unknown(e, At, ["farm", "ranch", "upgrades"], problems);
        FarmUpkeep? farm = null;
        if (Section(e, "farm", problems) is { } f)
        {
            Unknown(f, At + ".farm", ["plant", "water", "compost"], problems);
            var plant = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            if (f.TryGetProperty("plant", out var p))
            {
                if (p.ValueKind != JsonValueKind.Object) problems.Add(new(At + ".farm.plant", "Must be a mapping of plot kinds to crops, like {Allotments: [Onion, Potato]}."));
                else
                    foreach (var kind in p.EnumerateObject())
                    {
                        JsonElement[] crops = kind.Value.ValueKind == JsonValueKind.Array ? [.. kind.Value.EnumerateArray()] : [kind.Value];
                        if (crops.Length > 0 && crops.All(c => c.ValueKind == JsonValueKind.String && c.GetString()!.Length > 0)) plant[kind.Name] = [.. crops.Select(c => c.GetString()!)];
                        else problems.Add(new($"{At}.farm.plant.{kind.Name}", "Must be a crop, or a list of crops with the best one first."));
                    }
            }
            string? compost = null;
            if (f.TryGetProperty("compost", out var c2))
            {
                if (c2.ValueKind == JsonValueKind.String && c2.GetString()!.Length > 0) compost = c2.GetString();
                else problems.Add(new(At + ".farm.compost", "Must be the name of the compost to use."));
            }
            farm = new(plant, Flag(f, "water", At + ".farm", problems), compost);
        }
        RanchUpkeep? ranch = null;
        if (Section(e, "ranch", problems) is { } r)
        {
            Unknown(r, At + ".ranch", ["pet", "repair", "animals", "keep_gold"], problems);
            var animals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (r.TryGetProperty("animals", out var a))
            {
                if (a.ValueKind != JsonValueKind.Object) problems.Add(new(At + ".ranch.animals", "Must be a mapping of animals to how many to have, like {Sheep: 2}."));
                else
                    foreach (var animal in a.EnumerateObject())
                        if (animal.Value.ValueKind == JsonValueKind.Number && animal.Value.TryGetInt32(out int n) && n is >= 1 and <= 1000) animals[animal.Name] = n;
                        else problems.Add(new($"{At}.ranch.animals.{animal.Name}", "Must be how many to have, 1 or more."));
            }
            ranch = new(Flag(r, "pet", At + ".ranch", problems), Flag(r, "repair", At + ".ranch", problems), animals, KeepGold(r, At + ".ranch", problems));
        }
        UpgradeUpkeep? upgrades = null;
        if (e.TryGetProperty("upgrades", out var u))
        {
            if (u.ValueKind != JsonValueKind.Object || !u.EnumerateObject().Any()) problems.Add(new(At + ".upgrades", "Must be a mapping with a list to buy, like {buy: [SteelReel, Tree1]}."));
            else
            {
                Unknown(u, At + ".upgrades", ["buy", "keep_gold"], problems);
                JsonElement[] list = u.TryGetProperty("buy", out var b) && b.ValueKind == JsonValueKind.Array ? [.. b.EnumerateArray()] : [];
                if (list.Length == 0 || list.Any(i => i.ValueKind != JsonValueKind.String || i.GetString()!.Length == 0)) problems.Add(new(At + ".upgrades.buy", "Must be a list of ids from 'melvor2 shop' or 'melvor2 farm', the most important first."));
                else upgrades = new([.. list.Select(i => i.GetString()!).Distinct(StringComparer.OrdinalIgnoreCase)], KeepGold(u, At + ".upgrades", problems));
            }
        }
        return new(farm, ranch, upgrades);

        static long KeepGold(JsonElement e, string at, List<Problem> problems)
        {
            long keep = 0;
            if (e.TryGetProperty("keep_gold", out var k) && (k.ValueKind != JsonValueKind.Number || !k.TryGetInt64(out keep) || keep < 0))
                problems.Add(new(at + ".keep_gold", "Must be an amount of gold, 0 or more."));
            return keep;
        }

        // "true" is a section with nothing but the usual settings.
        static JsonElement? Section(JsonElement e, string name, List<Problem> problems)
        {
            if (!e.TryGetProperty(name, out var section) || section.ValueKind == JsonValueKind.False) return null;
            if (section.ValueKind == JsonValueKind.Object) return section;
            if (section.ValueKind != JsonValueKind.True) problems.Add(new($"{At}.{name}", "Must be true, or a mapping of settings."));
            return s_noArguments;
        }

        static void Unknown(JsonElement e, string at, string[] known, List<Problem> problems)
        {
            foreach (var p in e.EnumerateObject())
                if (!known.Contains(p.Name)) problems.Add(new($"{at}.{p.Name}", $"Unknown setting. It knows: {string.Join(", ", known)}."));
        }

        static bool Flag(JsonElement e, string name, string at, List<Problem> problems)
        {
            if (!e.TryGetProperty(name, out var flag) || flag.ValueKind == JsonValueKind.True) return true;
            if (flag.ValueKind != JsonValueKind.False) problems.Add(new($"{at}.{name}", "Must be true or false."));
            return false;
        }
    }
}

/// <summary>Does what farms, animals and the shopping list need at the moment. It knows no time and keeps nothing: it looks, and acts on what it sees.</summary>
public static class Caretaker
{
    /// <summary>A pen is repaired from here down. The game's animals only start to mind below 0.75.</summary>
    const double RepairAt = 0.9;

    /// <summary>What was done, what is missing to do more, and whether the game refused something (so do not ask again at once).</summary>
    public sealed record Report(List<string> Done, List<string> Needs, bool Refused);

    public static void Check(Upkeep upkeep, IPlanGame game, List<Problem> problems)
    {
        if (upkeep.Farm is { } farm)
        {
            foreach (var (kind, crops) in farm.Plant)
            {
                string at = $"upkeep.farm.plant.{kind}";
                if (!game.FarmCategories.Contains(kind, StringComparer.OrdinalIgnoreCase))
                {
                    problems.Add(new(at, $"There are no plots of this kind. There are: {string.Join(", ", game.FarmCategories)}."));
                    continue;
                }
                foreach (string crop in crops)
                    if (game.FindCrop(crop) is not { } facts) problems.Add(new(at, $"There is no crop '{crop}'. 'melvor2 farm' lists them."));
                    else if (!facts.Category.Equals(kind, StringComparison.OrdinalIgnoreCase)) problems.Add(new(at, $"{facts.Name} grows in {facts.Category}, not in {kind}."));
            }
            if (farm.Compost != null && game.Have(farm.Compost) == null) problems.Add(new("upkeep.farm.compost", $"No single item is called '{farm.Compost}'."));
        }
        foreach (string animal in upkeep.Ranch?.Animals.Keys ?? [])
            if (game.FindAnimal(animal) == null) problems.Add(new($"upkeep.ranch.animals.{animal}", $"There is no animal '{animal}'. 'melvor2 ranch' lists them."));
        foreach (string id in upkeep.Upgrades?.Buy ?? [])
            if (game.FindPurchase(id) is not { } p) problems.Add(new("upkeep.upgrades.buy", $"There is no upgrade or farm plot '{id}'. 'melvor2 shop' and 'melvor2 farm' list them."));
            else if (!p.Once) problems.Add(new("upkeep.upgrades.buy", $"{p.Name} can be bought again and again. Use a 'run: buy' step, which says how many."));
    }

    public static Report Tend(Upkeep upkeep, IPlanGame game)
    {
        var work = new Work(game);
        if (upkeep.Farm is { } farm) Farm(farm, game, work);
        if (upkeep.Ranch is { } ranch) Ranch(ranch, game, work);
        if (upkeep.Upgrades is { } upgrades) Upgrades(upgrades, game, work);
        return new([.. work.Done.Select(d => $"{d.What} ({string.Join(", ", d.Places)})")], work.Needs, work.Refused);
    }

    /// <summary>The compost the plan uses, how much is left, the plots that have some on, and the bins that make it. Null when the farm cannot be read now.</summary>
    public static object? Compost(Upkeep upkeep, IPlanGame? game)
    {
        if (upkeep.Farm is not { } farm || game == null) return null;
        try
        {
            var plots = game.Plots;
            return new
            {
                use = farm.Compost, left = farm.Compost == null ? null : game.Have(farm.Compost),
                on = plots.Where(p => p.Compost != null).ToDictionary(p => p.Id, p => p.Compost),
                bins = plots.Where(p => p.IsBin).Select(p => new
                {
                    id = p.Id, making = p.Empty || p.Crop == null ? null : game.FindCrop(p.Crop)?.Name ?? p.Crop, ready = p.Ripe, readyInMinutes = p.MinutesLeft,
                }).ToList(),
            };
        }
        catch (Exception) { return null; }   // the status is read to find out what is wrong: it must not fail with the farm
    }

    /// <summary>Does the work and keeps the account. The same work in several places is told once.</summary>
    sealed class Work(IPlanGame game)
    {
        public readonly List<(string What, List<string> Places)> Done = [];
        public readonly List<string> Needs = [];
        public bool Refused;

        public bool Do(string what, string place, string? with, string told)
        {
            Outcome outcome = game.Tend(what, place, with);
            if (outcome.Kind != OutcomeKind.Done)
            {
                Refused = true;
                Need($"{place}: could not {what}: {outcome.Note}");
                return false;
            }
            int same = Done.FindIndex(d => d.What == told);
            if (same >= 0) Done[same].Places.Add(place);
            else Done.Add((told, [place]));
            return true;
        }

        public void Need(string what)
        {
            if (!Needs.Contains(what)) Needs.Add(what);
        }
    }

    static void Farm(FarmUpkeep farm, IPlanGame game, Work work)
    {
        foreach (PlotFacts plot in game.Plots.Where(p => p.Ripe))
            work.Do("harvest", plot.Id, null, $"harvested {Name(plot.Crop)}");
        foreach (PlotFacts plot in game.Plots.Where(p => p.Empty))
        {
            string? kind = farm.Plant.Keys.FirstOrDefault(k => k.Equals(plot.Category, StringComparison.OrdinalIgnoreCase));
            IReadOnlyList<string> wanted = kind != null ? farm.Plant[kind] : plot.Crop != null ? [plot.Crop] : [];
            if (wanted.Count == 0) continue;
            // Asked again for every plot: the one before may have taken the last seed.
            var crops = wanted.Select(game.FindCrop).OfType<CropFacts>().ToList();
            if (crops.FirstOrDefault(c => c.Unlocked && c.Missing == null) is not { } crop)
            {
                work.Need($"{plot.Category}: nothing to plant. " + string.Join(", ", crops.Select(c => $"{c.Name}: {(c.Unlocked ? $"not enough {c.Missing}" : "locked")}")));
                continue;
            }
            if (farm.Compost != null && plot.CanCompost && game.Have(farm.Compost) > 0) work.Do("compost", plot.Id, farm.Compost, $"put {farm.Compost} on");
            work.Do("plant", plot.Id, crop.Id, $"planted {crop.Name}");
        }
        if (farm.Compost != null && game.Have(farm.Compost) == 0) work.Need($"Compost: no {farm.Compost} left in the bank");
        if (!farm.Water) return;
        foreach (PlotFacts plot in game.Plots.Where(p => p.CanWater)) work.Do("water", plot.Id, null, "watered");

        string Name(string? crop) => crop == null ? "a plot" : game.FindCrop(crop)?.Name ?? crop;
    }

    static void Upgrades(UpgradeUpkeep upgrades, IPlanGame game, Work work)
    {
        long keep = upgrades.KeepGold;
        foreach (PurchaseFacts p in upgrades.Buy.Select(game.FindPurchase).OfType<PurchaseFacts>())
        {
            if (WhyNot(p, game, ref keep) is not { } why) work.Do("buy", p.Id, null, $"bought {p.Name}");
            else if (p is { Owned: false, Unlocked: true }) work.Need($"{p.Name}: {why}");
        }
    }

    /// <summary>Why this is not to be bought now, or null. One that is only short of gold is saved for: what comes after it must leave its price.</summary>
    static string? WhyNot(PurchaseFacts p, IPlanGame game, ref long keep)
    {
        if (p.Owned) return "bought";
        if (!p.Unlocked) return "locked";
        if (p.Missing != null) return $"not enough {p.Missing}";
        if (game.Gold - p.Gold >= keep) return null;
        keep += p.Gold;
        return $"costs {p.Gold} gold";
    }

    /// <summary>The list of upgrades, and where each one stands. Null when it cannot be read now.</summary>
    public static object? Upgrades(Upkeep upkeep, IPlanGame? game)
    {
        if (upkeep.Upgrades is not { } upgrades || game == null) return null;
        try
        {
            long keep = upgrades.KeepGold;
            var list = new List<object>();
            foreach (PurchaseFacts p in upgrades.Buy.Select(game.FindPurchase).OfType<PurchaseFacts>()) list.Add(new { id = p.Id, name = p.Name, state = WhyNot(p, game, ref keep) ?? "ready" });
            return list;
        }
        catch (Exception) { return null; }
    }

    static void Ranch(RanchUpkeep ranch, IPlanGame game, Work work)
    {
        foreach (PenFacts pen in game.Pens)
        {
            if (ranch.Pet && pen.WantPets > 0) work.Do("pet", pen.Land, null, "petted the animals");
            if (ranch.Repair && pen.Maintenance <= RepairAt && pen.Animals.Values.Sum() > 0) work.Do("repair", pen.Land, null, "repaired the pen");
        }
        foreach (var (name, want) in ranch.Animals)
        {
            if (game.FindAnimal(name) is not { } animal) continue;
            for (int have = Count(); have < want; have++)
            {
                PenFacts? pen = game.Pens.FirstOrDefault(p => p.Room > 0 && p.Takes.Contains(animal.Id));
                string? need = !animal.Unlocked ? "locked" : pen == null ? "no pen with room for one"
                    : animal.Missing != null ? $"not enough {animal.Missing}"
                    : game.Gold - animal.Gold < ranch.KeepGold ? $"one costs {animal.Gold} gold" + (ranch.KeepGold > 0 ? $", and {ranch.KeepGold} is to be kept" : "") : null;
                if (need != null) work.Need($"{animal.Name} ({have} of {want}): {need}");
                if (need != null || !work.Do("add", pen!.Land, animal.Id, $"bought {animal.Name}")) break;
            }

            int Count() => game.Pens.Sum(p => p.Animals.GetValueOrDefault(animal.Id));
        }
    }
}
