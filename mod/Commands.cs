using System.Text.Json;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.CombatFood;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Components.ItemBurying;
using GamesByMalcs.Melvor2.Components.Toolbelt;
using GamesByMalcs.Melvor2.Components.ToolbeltEquipping;
using GamesByMalcs.Melvor2.Core.InventoryWalletTransactions;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Components.MagicSpells;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Farming;
using GamesByMalcs.Melvor2.Entities.Fishing;
using GamesByMalcs.Melvor2.Entities.Shop;
using GamesByMalcs.Melvor2.Entities.Slayer;
using MelvorBridge.Plans;
using MelvorModLoader;

namespace MelvorBridge;

/// <summary>Everything a client can ask for. Runs on the game's main thread. live: the open game as plans see it, or null.</summary>
public sealed class Commands(Guard guard, PlanRunner runner, Func<PlanGame?> live)
{
    readonly PlanCommands _plans = new(runner);

    sealed class Args(JsonElement json)
    {
        bool Get(string key, out JsonElement value)
        {
            value = default;
            return json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out value) && value.ValueKind != JsonValueKind.Null;
        }
        static CommandException Bad(string key, string want) => new("bad_request", $"'{key}' must be {want}");
        public string? Text(string key) => !Get(key, out var v) ? null : v.ValueKind == JsonValueKind.String ? v.GetString() : throw Bad(key, "text");
        public string Need(string key) => Text(key) is { Length: > 0 } s ? s : throw Bad(key, "given");
        public bool? Maybe(string key) => !Get(key, out var v) ? null
            : v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw Bad(key, "true or false");
        public bool Flag(string key, bool otherwise = false) => Maybe(key) ?? otherwise;
        public int? Int(string key, int min) => !Get(key, out var v) ? null
            : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n >= min ? n : throw Bad(key, $"a whole number of at least {min}");
        public double Number(string key, double min, double max) => Get(key, out var v) && v.ValueKind == JsonValueKind.Number
            && v.GetDouble() is var d && d >= min && d <= max ? d : throw Bad(key, $"a number from {min} to {max}");
        /// <summary>A quantity: a number, or "all".</summary>
        public int Quantity(int all) => Get("quantity", out var v) && v.ValueKind == JsonValueKind.String && v.GetString() == "all" ? all
            : Int("quantity", 1) ?? throw Bad("quantity", "a number or \"all\"");
    }

    static CommandException Refused(string why) => new("refused", why);
    static CommandException NotFound(string what) => new("not_found", what);

    public object? Execute(string name, JsonElement json)
    {
        // A plan answers for itself, also while it waits for its character to be opened.
        if (PlanCommands.Handles(name)) return _plans.Execute(name, json, live());
        if (GameAccess.CurrentGame is not { IsSaveLoaded: true } game) throw new CommandException("not_ready", "No character is open. Load one in the game first.");
        var w = new World(game);
        var a = new Args(json);
        return name switch
        {
            "status" => Status(w),
            "skills" => Skills(w),
            "actions" => Actions(w, a),
            "bank" => BankList(w, a),
            "item" => ItemInfo(w, FindItem(w, a.Need("item"))),
            "shop" => ShopList(w, a),
            "equipment" => EquipmentList(w),
            "farm" => FarmInfo(w),
            "compost" => Husbandry.CompostInfo(w),
            "ranch" => Husbandry.RanchInfo(w),
            "quests" => Quests.List(w, a.Text("quest"), a.Flag("all")),
            "events" => Events(w, a.Int("limit", 1) ?? 20),
            "start" => Start(w, a.Need("action")),
            "stop" => Stop(w),
            "eat" => EatOnce(w),
            "select_food" => SelectFood(w, a),
            "sell" => Sell(w, a),
            "bury" => Bury(w, a),
            "open" => Open(w, a),
            "buy" => Buy(w, a),
            "equip" => Equip(w, a),
            "unequip" => Unequip(w, a),
            "loadout" => Loadout(w, a.Need("id")),
            "prayer" => Prayer(w, a.Need("id"), a.Maybe("enabled")),
            "spell" => Spell(w, a.Need("id")),
            "imbue" => Imbue(w, a.Need("id")),
            "farm_do" => FarmDo(w, a),
            "ranch_do" => Husbandry.RanchDo(w, a.Need("do"), a.Need("land"), a.Text("with")),
            "quest_do" => Quests.Do(w, a.Need("quest")),
            "select_bait" => SelectBait(w, a),
            "select_stance" => SelectStance(w, a),
            "guard" => SetGuard(a),
            _ => throw NotFound($"Unknown command '{name}'"),
        };
    }

    // ---- reading ----

    object Status(World w)
    {
        var cb = w.Combat; var hp = cb.Player.Health; var bank = w.Bank; var action = w.ActiveComponent;
        var timer = action?.ActionTimer;
        return new
        {
            character = w.Game.CharacterName,
            action = action == null ? null : new
            {
                skill = $"{action.Entity.DisplayName}", name = action.CurrentDescription?.DisplayName.ToString(),
                id = w.Actions().FirstOrDefault(x => ReferenceEquals(x.Component, action) && x.Running)?.Id,
                dangerous = w.ActionIsDangerous, held = w.Held,
                progress = timer is { IsRunning: true } ? timer.Progress : (double?)null, intervalMs = timer is { IsRunning: true } ? timer.WaitTime : (double?)null,
            },
            hp = new { current = hp.Current, max = hp.Max, percent = hp.Max > 0 ? Math.Round(100.0 * hp.Current / hp.Max, 1) : 0 },
            food = Foods(w).Select(f => new { usedFor = $"{f.DisplayName}", item = f.Food.SelectedFood?.Item.Id, quantity = f.Food.SelectedFood is { } s ? f.Food.Inventory.GetQuantity(s.Item) : 0 }),
            enemy = cb.Action.IsStarted && cb.Enemy.Enemy is { } e ? new { name = $"{e.DisplayName}", hp = cb.Enemy.Health.Current, max = cb.Enemy.Health.Max } : null,
            currencies = Currencies(w),
            bank = new { used = bank.Inventory.StackCount, max = bank.Inventory.MaxStacks },
            slayer = SlayerInfo(w),
            guard = GuardInfo(),
            plan = runner.Brief(live()),
        };
    }

    /// <summary>The slayer task in hand. autoSlayer: the game goes to the next task's enemy by itself.</summary>
    static object? SlayerInfo(World w) => w.Find<SlayerEntity>()?.Tasks is { } t && (t.RecentMaster ?? t.SelectedMaster) is { } m
        ? new { master = m.Data.LocalId, task = m.CurrentTask is { } e ? $"{e.DisplayName}" : null, done = m.TaskProgress, of = m.TaskLength, autoSlayer = m.AutoSlayerEnabled } : null;

    object GuardInfo() => new { enabled = guard.MinHpPercent > 0, minHpPercent = guard.MinHpPercent, eat = guard.Eat, lastTrigger = guard.LastTrigger };

    static object Currencies(World w) => w.Bank.Wallet.Stacks.Where(s => s.Value.Quantity > 0).ToDictionary(s => s.Key.Id, s => s.Value.Quantity);

    static object Skills(World w) => w.Game.LeveledEntities.Select(e => new
    {
        skill = $"{e.DisplayName}", level = e.Experience.Level, cap = e.Experience.LevelCap, xp = Math.Floor(e.Experience.Xp), xpToNext = Math.Ceiling(e.Experience.XpToNextLevel),
    });

    static object Describe(World w, GameAction x) => new
    {
        id = x.Id, name = x.Name, unlocked = x.Unlocked(), running = x.Running, missing = w.Missing(x),
        costs = x.Costs == null ? null : new
        {
            items = x.Costs.Items.Select(i => new { id = i.Item.Id, quantity = i.Quantity, have = w.Bank.Inventory.GetQuantity(i.Item) }),
            currencies = x.Costs.Currencies.Select(c => new { id = c.Currency.Id, quantity = c.Quantity }),
        },
        products = x.Products.Select(i => new { id = i.Item.Id, quantity = i.Quantity }), details = x.Details,
    };

    static object Actions(World w, Args a)
    {
        string? skill = a.Text("skill"), search = a.Text("search"); bool locked = a.Flag("includeLocked");
        return w.Actions().Where(x => (skill == null || x.Skill.Equals(skill, StringComparison.OrdinalIgnoreCase))
            && (search == null || x.Name.Contains(search, StringComparison.OrdinalIgnoreCase)) && (locked || x.Unlocked())).Select(x => Describe(w, x)).ToList();
    }

    static long Price(World w, Item item)
    {
        var stats = w.Bank.ItemSales.GetItemStats(item);
        try { return stats.PricePerItem.Value; }
        finally { stats.Destroy(); }
    }

    static object BankList(World w, Args a)
    {
        string? search = a.Text("search");
        return w.Bank.Inventory.Stacks.Where(s => !s.IsPlaceholder && s.Quantity > 0 && (search == null || $"{s.Item.DisplayName}".Contains(search, StringComparison.OrdinalIgnoreCase)))
            .Select(s => new { id = s.Item.Id, name = $"{s.Item.DisplayName}", quantity = s.Quantity, sellsForEach = Price(w, s.Item), locked = s.IsLocked, kinds = Kinds(s.Item) }).ToList();
    }

    static List<string> Kinds(Item item)
    {
        var kinds = new List<string>();
        if (item.Capabilities.TryGet<FoodCapability>(out _)) kinds.Add("food");
        if (item.Capabilities.TryGet<EquipmentCapability>(out _)) kinds.Add("equipment");
        if (item.Capabilities.TryGet<BuryCapability>(out _)) kinds.Add("buryable");
        if (item.Capabilities.TryGet<OpenableCapability>(out _)) kinds.Add("openable");
        return kinds;
    }

    static object ItemInfo(World w, Item item) => new
    {
        id = item.Id, name = $"{item.DisplayName}", description = item.Description?.ToString(), have = w.Bank.Inventory.GetQuantity(item),
        sellsForEach = Price(w, item), currency = item.SellsFor.Currency.Id, kinds = Kinds(item),
        baseHealing = item.Capabilities.TryGet<FoodCapability>(out var f) ? f.BaseHealing : (int?)null,
        madeBy = w.Actions().Where(x => x.Products.Any(p => p.Item == item)).Select(x => x.Id).ToList(),
        usedBy = w.Actions().Where(x => x.Costs?.Items.Any(p => p.Item == item) == true).Select(x => x.Id).ToList(),
    };

    static object ShopList(World w, Args a)
    {
        var shop = w.Entity<ShopEntity>().Shop; string? search = a.Text("search"); bool locked = a.Flag("includeLocked");
        return shop.Purchases.Where(p => !shop.IsPurchased(p) && (locked || (p.Requirements.AreMet && p.DisplayRequirements.AreMet))
                && (search == null || $"{p.DisplayName}".Contains(search, StringComparison.OrdinalIgnoreCase)))
            .Select(p => new
            {
                id = p.Id, name = $"{p.DisplayName}", description = p.Description?.ToString(), category = $"{p.Category.DisplayName}",
                unlocked = p.Requirements.AreMet && p.DisplayRequirements.AreMet, bought = shop.GetUpgradesPurchased(p), limit = p.DefaultBuyLimit,
                costs = new { items = p.Costs.Items.Select(i => new { id = i.Item.Id, quantity = i.Quantity }), currencies = p.Costs.Currencies.Select(c => new { id = c.Currency.Id, quantity = c.Quantity }) },
                gives = p.Provides.Items.Select(i => new { id = i.Item.Id, quantity = i.Quantity }),
            }).ToList();
    }

    static object EquipmentList(World w)
    {
        var cb = w.Combat;
        return new
        {
            // A slot can also be taken up by something worn in another slot, as the off hand is by a two-handed weapon.
            slots = cb.Equipment.Config.EquipmentSlots.Select(s => !cb.Equipment.TryGetActiveSlot(s, out var x) || x.IsEmpty
                ? new { slot = s.LocalId, item = (string?)null, quantity = 0, takenUpBy = (string?)null }
                : x.IsOccupied ? new { slot = s.LocalId, item = (string?)null, quantity = 0, takenUpBy = (string?)x.Equipped.Item.Id }
                : new { slot = s.LocalId, item = (string?)x.Equipped.Item.Id, quantity = x.Quantity, takenUpBy = (string?)null }),
            stance = cb.Player.GetSelectedStance(cb.Equipment.CurrentWeapon.Weapon.Type).LocalId,
            stances = cb.Equipment.CurrentWeapon.Weapon.Type.Stances.Select(s => new { id = s.LocalId, trains = s.ExperienceGain.Select(g => $"{g.Component.Entity.LocalId} {g.ExperiencePerDamage}") }),
            loadouts = cb.Loadouts.ActiveLoadouts.Values.Select(l => new { id = l.Data.LocalId, name = $"{l.Name}", unlocked = l.IsUnlocked, current = ReferenceEquals(l, cb.Loadouts.CurrentLoadout) }),
            prayers = cb.Prayer.ActivePrayers.Values.Where(p => p.UnlockRequirements.AreMet).Select(p => new { id = p.Data.LocalId, name = $"{p.DisplayName}", on = cb.Prayer.IsPrayerSelected(p.Data) }),
            spells = cb.MagicSpells.ActiveSpells.Values.Where(s => s.IsAvailable).Select(s => new { id = s.Data.LocalId, name = $"{s.Data.DisplayName}", on = s.IsSelected }),
            // Only those of the element of the weapon in hand: the game takes no other.
            imbuements = cb.MagicSpells.ActiveImbuements.Values.Where(i => i.IsAvailable).Select(i => new { id = i.Data.LocalId, name = $"{i.Data.DisplayName}", unlocked = i.Data.UnlockRequirements.AreMet, on = i.IsSelected }),
        };
    }

    static object Events(World w, int limit) => w.Game.EventLog.Entries.OrderByDescending(e => e.EventTime).Take(Math.Min(limit, 200))
        .Select(e => new { time = e.EventTime, kind = $"{e.Category}", title = e.EventTitle, text = e.GetPlainDescription() }).ToList();

    // ---- finding ----

    internal static Item FindItem(World w, string text)
    {
        if (w.Game.Data.TryGetObject<Item>(text, out var exact)) return exact;
        var all = w.Game.Data.GetDataRegistryOutput<Item>().GetAllObjects();
        var hits = all.Where(i => i.LocalId.Equals(text, StringComparison.OrdinalIgnoreCase) || $"{i.DisplayName}".Equals(text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count == 1) return hits[0];
        var near = (hits.Count > 1 ? hits : all.Where(i => $"{i.DisplayName}".Contains(text, StringComparison.OrdinalIgnoreCase))).Select(i => i.Id).Take(8).ToList();
        throw NotFound($"No single item is called '{text}'." + (near.Count > 0 ? " Did you mean: " + string.Join(", ", near) : ""));
    }

    static T Named<T>(IEnumerable<T> all, Func<T, string> id, string wanted, string kind) where T : class =>
        all.FirstOrDefault(x => id(x).Equals(wanted, StringComparison.OrdinalIgnoreCase)) ?? throw NotFound($"Unknown {kind} '{wanted}'");

    static Item FoodItem(World w, Args a)
    {
        var item = FindItem(w, a.Need("item"));
        return item.Capabilities.TryGet<FoodCapability>(out _) ? item : throw Refused($"{item.DisplayName} is not food");
    }

    static Item Buryable(World w, Args a)
    {
        var item = FindItem(w, a.Need("item"));
        return item.Capabilities.TryGet<BuryCapability>(out _) ? item : throw Refused($"{item.DisplayName} cannot be buried");
    }

    static Item Openable(World w, Args a)
    {
        var item = FindItem(w, a.Need("item"));
        return item.Capabilities.TryGet<OpenableCapability>(out _) ? item : throw Refused($"{item.DisplayName} cannot be opened");
    }

    static (Item Item, EquipmentCapability Kind) Wearable(World w, Args a)
    {
        var item = FindItem(w, a.Need("item"));
        return item.Capabilities.TryGet<EquipmentCapability>(out var kind) ? (item, kind) : throw Refused($"{item.DisplayName} is not equipment");
    }

    /// <summary>Gloves, axes and the like go on the toolbelt of a skill. Null for anything else, so for what is worn too.</summary>
    static (Item Item, ToolbeltCapability Kind, IToolbeltEntity Skill, List<IActiveToolbeltSlot> Slots)? Tool(World w, Args a)
    {
        var item = FindItem(w, a.Need("item"));
        if (item.Capabilities.TryGet<EquipmentCapability>(out _) || !item.Capabilities.TryGet<ToolbeltCapability>(out var kind)) return null;
        foreach (var skill in w.Game.Entities.GetAllObjects().OfType<IToolbeltEntity>())
            if (skill.Toolbelt.GetAvailableSlotsForItem(item) is { Count: > 0 } slots) return (item, kind, skill, slots);
        throw Refused($"No skill has a toolbelt slot for {item.DisplayName}");
    }

    static IActiveToolbeltSlot ToolSlot(List<IActiveToolbeltSlot> slots, string? name) => name != null
        ? Named(slots, s => s.Slot.LocalId, name, "slot")
        : slots.FirstOrDefault(s => s.Equipped == null && s.Slot.UnlockRequirements.AreMet) ?? slots.FirstOrDefault(s => s.Slot.UnlockRequirements.AreMet) ?? slots[0];

    static object EquipTool(World w, Args a, Item item, ToolbeltCapability cap, IToolbeltEntity skill, IActiveToolbeltSlot slot)
    {
        var belt = skill.Toolbelt; bool on = belt.IsItemEquipped(item);
        if (on && !cap.CanEquipQuantity) return new { equipped = item.Id, slot = slot.Slot.LocalId, skill = skill.LocalId, quantity = 1, already = true };
        int have = Spendable(w, item), n = cap.CanEquipQuantity ? a.Int("quantity", 1) ?? have : 1, before = belt.GetEquippedQuantity(item);
        if (have < 1 || n > have) throw Refused($"Only {have} {item.DisplayName} in the bank");
        if (!cap.Requirements.AreMet || !slot.Slot.UnlockRequirements.AreMet) throw Refused($"{item.DisplayName} cannot go on the {skill.LocalId} toolbelt yet (requirements or slot)");
        skill.ToolbeltEquipping.EquipItem(item, n, slot.Slot);
        return belt.GetEquippedQuantity(item) > before ? new { equipped = item.Id, slot = slot.Slot.LocalId, skill = skill.LocalId, quantity = n, already = false }
            : throw Refused($"The game did not equip {item.DisplayName} (bank full?)");
    }

    static List<IFoodEntity> FoodsFor(World w, string? only)
    {
        var foods = Foods(w).Where(f => only == null || $"{f.DisplayName}".Equals(only, StringComparison.OrdinalIgnoreCase) || f.LocalId.Equals(only, StringComparison.OrdinalIgnoreCase)).ToList();
        return foods.Count > 0 ? foods : throw NotFound($"'{only}' does not use food. Use one of: " + string.Join(", ", Foods(w).Select(f => f.LocalId)));
    }

    static EquipmentSlot FindSlot(World w, string name) => Named(w.Combat.Equipment.Config.EquipmentSlots, s => s.LocalId, name, "slot");

    static ShopPurchase FindPurchase(World w, string id) => w.Entity<ShopEntity>().Shop.Purchases
        .FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || x.LocalId.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? throw NotFound($"Unknown purchase '{id}'. List them with 'shop'.");

    static ActiveFarmingPlot? Plot(World w, string id) => w.Entity<FarmingEntity>().Passive.ActivePlots.Values.FirstOrDefault(p => p.Plot.LocalId.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The game sells a plot to whoever has the gold: that its level is reached, and its kind unlocked, is for the caller to check.</summary>
    internal static bool CanBuyPlot(ActiveFarmingPlot p) => !p.IsPurchased && p.State.CanPurchase && World.Met(p.Plot.Requirements) && World.Met(p.Plot.DisplayRequirements)
        && World.Met(p.Plot.Category.Requirements) && World.Met(p.Plot.Category.DisplayRequirements);   // a mill farm needs the mill

    /// <summary>An upgrade in the shop or a farm plot, by id, for a plan's upkeep. Null when there is no such thing.</summary>
    internal static PurchaseFacts? PurchaseFacts(World w, string id)
    {
        if (Plot(w, id) is { } plot) return new(plot.Plot.LocalId, $"{plot.Plot.DisplayName}", plot.IsPurchased, plot.IsPurchased || CanBuyPlot(plot), Husbandry.GoldIn(plot.Plot.Costs), w.ShortBesidesGold(plot.Plot.Costs), true);
        var shop = w.Entity<ShopEntity>().Shop;
        ShopPurchase p;
        try { p = FindPurchase(w, id); }
        catch (CommandException) { return null; }
        return new(p.LocalId, $"{p.DisplayName}", shop.IsPurchased(p), p.Requirements.AreMet && p.DisplayRequirements.AreMet, Husbandry.GoldIn(p.Costs), w.ShortBesidesGold(p.Costs), p.DefaultBuyLimit > 0);
    }

    internal static void BuyOnce(World w, string id)
    {
        if (Plot(w, id) is { } plot)
        {
            if (!CanBuyPlot(plot)) throw Refused($"{plot.Plot.DisplayName} is locked or yours already");
            plot.Purchase();
            if (!plot.IsPurchased) throw Refused($"The game did not sell {plot.Plot.DisplayName}");
        }
        else Buy(w, new Args(JsonSerializer.SerializeToElement(new { id, quantity = 1 })));
    }

    static readonly string[] s_farmWork = ["harvest", "water", "compost", "plant", "buy"];

    /// <summary>
    /// What is wrong with a command that a plan wants to run later, as far as that can be told now: whether the
    /// things it names exist and are of the right kind. Whether there is enough of them is for the moment it runs.
    /// Returns the argument at fault and why, or null.
    /// </summary>
    internal static (string Arg, string Text)? Check(World w, string name, JsonElement json)
    {
        var a = new Args(json);
        string arg = "";
        try
        {
            switch (name)
            {
                case "select_food":
                    arg = "item"; FoodItem(w, a);
                    arg = "for"; FoodsFor(w, a.Text("for"));
                    break;
                case "sell": arg = "item"; FindItem(w, a.Need("item")); break;
                case "bury": arg = "item"; Buryable(w, a); break;
                case "open": arg = "item"; Openable(w, a); break;
                case "equip":
                    arg = "item"; var tool = Tool(w, a); if (tool == null) Wearable(w, a);
                    arg = "slot"; if (a.Text("slot") is { } slot) { if (tool is { } t) ToolSlot(t.Slots, slot); else FindSlot(w, slot); }
                    break;
                case "unequip": arg = "slot"; FindSlot(w, a.Need("slot")); break;
                case "buy": arg = "id"; FindPurchase(w, a.Need("id")); break;
                case "loadout": arg = "id"; Named(w.Combat.Loadouts.ActiveLoadouts.Values, x => x.Data.LocalId, a.Need("id"), "loadout"); break;
                case "prayer": arg = "id"; Named(w.Combat.Prayer.ActivePrayers.Values, x => x.Data.LocalId, a.Need("id"), "prayer"); break;
                case "spell": arg = "id"; Named(w.Combat.MagicSpells.ActiveSpells.Values, x => x.Data.LocalId, a.Need("id"), "spell"); break;
                case "imbue": arg = "id"; if (!IsNone(a.Need("id"))) FindImbuement(w, a.Need("id")); break;
                case "quest_do": arg = "quest"; Quests.Find(w, a.Need("quest")); break;
                case "select_bait": arg = "item"; BaitItem(w, a); break;
                case "select_stance": arg = "stance"; FindStance(w, a.Need("stance"), anyWeapon: true); break;
                case "ranch_do": Husbandry.CheckRanch(w, a.Need("do"), a.Need("land"), a.Text("with"), at => arg = at); break;
                case "farm_do":
                    var farm = w.Entity<FarmingEntity>().Passive;
                    arg = "do";
                    string what = a.Need("do");
                    if (!s_farmWork.Contains(what)) throw new CommandException("bad_request", "'do' must be harvest, water, compost, plant or buy");
                    arg = "plot";
                    string plot = a.Need("plot");
                    if (what == "buy" && plot == "all") throw new CommandException("bad_request", "Buy one plot at a time");
                    if (plot != "all") Named(farm.ActivePlots.Values, x => x.Plot.LocalId, plot, "plot");
                    arg = "recipe";
                    if (what == "plant") Named(farm.ActiveCategories.Values.SelectMany(c => c.Recipes), r => r.LocalId, a.Need("recipe"), "recipe");
                    break;
            }
            return null;
        }
        catch (CommandException e) { return (arg, e.Message); }
    }

    /// <summary>The bank stack a command wants to use up. A stack the player locked is never touched.</summary>
    static int Spendable(World w, Item item)
    {
        var stack = w.Bank.Inventory.Stacks.FirstOrDefault(s => s.Item == item && !s.IsPlaceholder);
        if (stack == null || stack.Quantity <= 0) throw Refused($"There is no {item.DisplayName} in the bank");
        if (stack.IsLocked) throw Refused($"{item.DisplayName} is locked in the bank");
        return stack.Quantity;
    }

    static int Amount(Args a, int have, Item item)
    {
        int n = a.Quantity(have);
        return n <= have ? n : throw Refused($"Only {have} {item.DisplayName} in the bank");
    }

    // ---- acting ----

    static void StopCurrent(World w)
    {
        // Never forced, and not during a thieving stun: the game's own Stop button is disabled until the stun is over.
        if (!w.TryStop()) throw new RetryException($"{w.RunningName} cannot be stopped right now" + (w.Stunned ? ": the character is stunned" : ""));
    }

    internal static object Start(World w, string id)
    {
        var x = w.Actions().FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? throw NotFound($"Unknown action '{id}'. List them with 'actions'.");
        if (x.Running) return new { started = x.Id, alreadyRunning = true };
        if (!x.Unlocked()) throw Refused($"{x.Name} is locked");
        if (w.Missing(x) is { } missing) throw Refused($"Not enough {missing} for {x.Name}");
        // Selecting the running target again means "stop" in several skills, so always start from a standstill.
        StopCurrent(w);
        x.Begin();
        if (x.Running) return new { started = x.Id, alreadyRunning = false };
        // Whatever the game may have begun instead is not what was asked for.
        w.Game.ActionManager.TryStopActive();
        throw Refused($"The game did not start {x.Name}. Nothing is running now.");
    }

    static object Stop(World w)
    {
        string? was = w.RunningName;
        StopCurrent(w);
        return new { stopped = was };
    }

    static IEnumerable<IFoodEntity> Foods(World w) => w.Game.Entities.GetAllObjects().OfType<IFoodEntity>();

    static object EatOnce(World w)
    {
        var food = w.ActiveFood ?? w.Combat.Food; var hp = w.Combat.Player.Health; int before = hp.Current;
        if (food.SelectedFood == null) throw Refused("No food is selected");
        if (hp.IsFull) throw Refused("Health is already full");
        food.ManualEat();
        return hp.Current > before ? new { healed = hp.Current - before, hp = hp.Current } : throw Refused("Nothing was eaten (out of food?)");
    }

    static object SelectFood(World w, Args a)
    {
        var item = FoodItem(w, a);
        if (w.Bank.Inventory.GetQuantity(item) <= 0) throw Refused($"There is no {item.DisplayName} in the bank");
        var foods = FoodsFor(w, a.Text("for"));
        foreach (var f in foods) if (f.Food.SelectedFood?.Item != item) f.Food.SelectFood(item);
        return new { food = item.Id, selectedFor = foods.Select(f => f.LocalId) };
    }

    static object Sell(World w, Args a)
    {
        var item = FindItem(w, a.Need("item")); int n = Amount(a, Spendable(w, item), item); long each = Price(w, item);
        if (!a.Flag("dryRun"))
        {
            var stats = w.Bank.ItemSales.GetItemStats(item);
            try { w.Bank.ItemSales.SellItem(item, stats, n); }
            finally { stats.Destroy(); }
        }
        return new { item = item.Id, quantity = n, total = each * n, currency = item.SellsFor.Currency.Id, dryRun = a.Flag("dryRun"), left = w.Bank.Inventory.GetQuantity(item) };
    }

    static object Bury(World w, Args a)
    {
        var item = Buryable(w, a);
        int n = Amount(a, Spendable(w, item), item);
        var stats = w.Bank.ItemBurying.GetItemStats(item);
        try { w.Bank.ItemBurying.BuryItem(item, stats, n); }
        finally { stats.Destroy(); }
        return new { buried = item.Id, quantity = n, left = w.Bank.Inventory.GetQuantity(item) };
    }

    static object Open(World w, Args a)
    {
        var item = Openable(w, a);
        int have = Spendable(w, item), n = Math.Min(Amount(a, have, item), 10_000);
        w.Bank.ItemOpening.OpenItem(item, n);
        int left = w.Bank.Inventory.GetQuantity(item);
        return left < have ? new { opened = item.Id, quantity = have - left, left } : throw Refused("Nothing was opened (requirements not met or bank full)");
    }

    static object Buy(World w, Args a)
    {
        var shop = w.Entity<ShopEntity>().Shop; int n = a.Int("quantity", 1) ?? 1;
        var p = FindPurchase(w, a.Need("id"));
        if (shop.IsPurchased(p)) throw Refused($"{p.DisplayName} is already bought");
        if (!p.Requirements.AreMet || !p.DisplayRequirements.AreMet) throw Refused($"{p.DisplayName} is locked");
        n = shop.CapPurchaseQuantity(p, n);
        // The game multiplies without an overflow check; refuse before it can.
        if (p.Costs.Items.Concat(p.Provides.Items).Any(i => (long)i.Quantity * n > int.MaxValue) || p.Costs.Currencies.Any(c => (decimal)c.Quantity * n > long.MaxValue)) throw Refused("Quantity is too large");
        var cost = p.Costs.Currencies.Select(c => new { id = c.Currency.Id, quantity = c.Quantity * n }).ToList();
        if (a.Flag("dryRun")) return new { purchase = p.Id, quantity = n, cost, dryRun = true };
        var result = shop.ProcessPurchase(p, n);
        return result == InventoryWalletTransactionResult.Success ? new { purchase = p.Id, quantity = n, cost, dryRun = false } : throw Refused($"The shop refused: {result}");
    }

    static object Equip(World w, Args a)
    {
        if (Tool(w, a) is { } t) return EquipTool(w, a, t.Item, t.Kind, t.Skill, ToolSlot(t.Slots, a.Text("slot")));
        var (item, cap) = Wearable(w, a); var worn = w.Combat.Equipment;
        int have = Spendable(w, item), n = cap.CanEquipQuantity ? a.Int("quantity", 1) ?? have : 1;
        if (n > have) throw Refused($"Only {have} {item.DisplayName} in the bank");
        var slots = worn.GetAvailableSlotsForItem(item); string? want = a.Text("slot");
        var slot = slots.FirstOrDefault(s => want == null || s.Slot.Slot.LocalId.Equals(want, StringComparison.OrdinalIgnoreCase)) ?? throw Refused($"{item.DisplayName} cannot be worn there (requirements or slot)");
        (w.Bank.ItemEquipping ?? throw Refused("Equipment is not available")).EquipItem(item, n, slot.Slot.Slot);
        return w.Bank.Inventory.GetQuantity(item) < have ? new { equipped = item.Id, slot = slot.Slot.Slot.LocalId, quantity = n } : throw Refused($"The game did not equip {item.DisplayName}");
    }

    static object Unequip(World w, Args a)
    {
        var eq = w.Combat.Equipment; var slot = FindSlot(w, a.Need("slot"));
        if (!eq.TryGetActiveSlot(slot, out var active) || active.IsEmpty) throw Refused("That slot is empty");
        // For a slot taken up by something worn elsewhere, the game takes that thing off.
        string item = active.Equipped.Item.Id;
        w.Combat.ItemEquipping.UnequipSlot(slot);
        return active.IsEmpty ? new { unequipped = item } : throw Refused("The game did not take it off (bank full?)");
    }

    static object Loadout(World w, string id)
    {
        var l = Named(w.Combat.Loadouts.ActiveLoadouts.Values, x => x.Data.LocalId, id, "loadout");
        if (!l.IsUnlocked) throw Refused("That loadout is locked");
        w.Combat.Loadouts.SwapToLoadout(l.Data);
        return new { loadout = l.Data.LocalId };
    }

    /// <summary>enabled: on or off; left out, the prayer is switched over.</summary>
    static object Prayer(World w, string id, bool? enabled)
    {
        var p = Named(w.Combat.Prayer.ActivePrayers.Values, x => x.Data.LocalId, id, "prayer");
        if (!p.UnlockRequirements.AreMet) throw Refused("That prayer is locked");
        if (enabled != w.Combat.Prayer.IsPrayerSelected(p.Data)) w.Combat.Prayer.TogglePrayer(p.Data);
        bool on = w.Combat.Prayer.IsPrayerSelected(p.Data);
        return enabled == null || enabled == on ? new { prayer = p.Data.LocalId, on } : throw Refused($"The game did not switch that prayer {(on ? "off" : "on")}");
    }

    static object Spell(World w, string id)
    {
        var s = Named(w.Combat.MagicSpells.ActiveSpells.Values, x => x.Data.LocalId, id, "spell");
        if (!s.IsAvailable) throw Refused("That spell is not available");
        // The game ignores a spell whose level is not reached, without a word. It has to be seen to take it.
        w.Combat.MagicSpells.SelectSpell(s.Data);
        return w.Combat.MagicSpells.SelectedSpell?.Data == s.Data ? new { spell = s.Data.LocalId } : throw Refused($"The game did not take {s.Data.LocalId}: its Magic level is not reached yet");
    }

    static bool IsNone(string id) => id.Equals("none", StringComparison.OrdinalIgnoreCase);

    static ActiveImbuement FindImbuement(World w, string id) => Named(w.Combat.MagicSpells.ActiveImbuements.Values, x => x.Data.LocalId, id, "imbuement");

    /// <summary>An imbuement gives every attack a chance of an effect and costs runes each time. 'none' takes it off.</summary>
    static object Imbue(World w, string id)
    {
        var magic = w.Combat.MagicSpells;
        if (IsNone(id))
        {
            magic.DeselectImbuement();
            return new { imbuement = (string?)null };
        }
        var i = FindImbuement(w, id);
        if (!i.IsAvailable) throw Refused($"{i.Data.LocalId} needs a weapon of the element {i.Data.Element.LocalId}");
        // Like a spell, the game ignores one that is still locked, without a word.
        magic.SelectImbuement(i.Data);
        return magic.SelectedImbuement == i ? new { imbuement = (string?)i.Data.LocalId } : throw Refused($"The game did not take {i.Data.LocalId}: its Magic level is not reached yet");
    }

    static Item BaitItem(World w, Args a) => FindItem(w, a.Need("item")) is var item && w.Entity<FishingEntity>().BaitComponent.BaitItems.Contains(item)
        ? item : throw Refused($"{item.DisplayName} is not fishing bait");

    static object SelectBait(World w, Args a)
    {
        Item item = BaitItem(w, a);
        if (w.Bank.Inventory.GetQuantity(item) < 1) throw Refused($"There is no {item.DisplayName} in the bank");
        var bait = w.Entity<FishingEntity>().BaitComponent;
        bait.SelectBait(item);
        return bait.SelectedBait == item ? new { bait = item.Id, have = w.Bank.Inventory.GetQuantity(item) } : throw Refused("The game did not take the bait");
    }

    /// <summary>An attack stance by id or name: of the weapon in hand, or, for a plan that changes the weapon first, of any.</summary>
    static AttackStance FindStance(World w, string text, bool anyWeapon = false)
    {
        IEnumerable<AttackStance> all = anyWeapon ? w.Game.Data.GetDataRegistryOutput<AttackStance>().GetAllObjects() : w.Combat.Equipment.CurrentWeapon.Weapon.Type.Stances;
        return all.FirstOrDefault(s => s.LocalId.Equals(text, StringComparison.OrdinalIgnoreCase) || $"{s.DisplayName}".Equals(text, StringComparison.OrdinalIgnoreCase))
            ?? throw Refused($"{(anyWeapon ? "There is" : "The weapon in hand has")} no stance '{text}'. It can be: {string.Join(", ", all.Select(s => s.LocalId))}");
    }

    static object SelectStance(World w, Args a)
    {
        AttackStance stance = FindStance(w, a.Need("stance"));
        var type = w.Combat.Equipment.CurrentWeapon.Weapon.Type;
        w.Combat.Player.SetSelectedStance(type, stance);
        return w.Combat.Player.GetSelectedStance(type) == stance ? new { stance = stance.LocalId, weapon = type.LocalId } : throw Refused("The game did not take the stance");
    }

    static object FarmInfo(World w)
    {
        var farm = w.Entity<FarmingEntity>().Passive;
        return farm.ActiveCategories.Values.Select(c => new
        {
            category = $"{c.Data.DisplayName}",
            plots = c.Plots.Select(p => new { id = p.Plot.LocalId, owned = p.IsPurchased, canBuy = CanBuyPlot(p), planted = p.PlantedRecipe?.DisplayName.ToString(), ready = p.CanHarvest, readyInMinutes = Husbandry.MinutesLeft(p), canPlant = p.CanPlant, compost = Husbandry.CompostOn(p), watered = p.IsWatered, canWater = p.CanWater, canCompost = p.CanCompost }),
            recipes = c.Recipes.Select(r => new { id = r.LocalId, name = $"{r.DisplayName}", product = r.Product.Item.Id }),
        }).ToList();
    }

    static object FarmDo(World w, Args a)
    {
        var farm = w.Entity<FarmingEntity>().Passive; string what = a.Need("do"), plot = a.Need("plot");
        var plots = farm.ActivePlots.Values.Where(p => plot == "all" || p.Plot.LocalId.Equals(plot, StringComparison.OrdinalIgnoreCase)).ToList();
        if (plots.Count == 0) throw NotFound($"Unknown plot '{plot}'");
        if (what == "buy" && plot == "all") throw new CommandException("bad_request", "Buy one plot at a time");
        var recipe = what != "plant" ? null : farm.ActiveCategories.Values.SelectMany(c => c.Recipes).FirstOrDefault(r => r.LocalId.Equals(a.Need("recipe"), StringComparison.OrdinalIgnoreCase)) ?? throw NotFound("Unknown recipe");
        var done = new List<string>();
        foreach (var p in plots)
        {
            bool did = false;
            switch (what)
            {
                case "harvest": if (did = p.IsPurchased && p.CanHarvest) p.Harvest(); break;
                case "water": if (did = p.IsPurchased && p.CanWater) p.Water(); break;
                case "compost": if (did = p.IsPurchased && p.CanCompost) p.Compost(); break;
                case "buy": if (CanBuyPlot(p)) { p.Purchase(); did = p.IsPurchased; } break;
                case "plant":
                    if (!p.IsPurchased || !p.CanPlant || !farm.ActiveCategories.Values.Any(c => c.Plots.Contains(p) && c.Recipes.Contains(recipe!))) break;
                    p.SelectRecipe(recipe!);
                    if (did = p.CanPlantSelectedRecipe()) p.Plant();
                    break;
                default: throw new CommandException("bad_request", "'do' must be harvest, water, compost, plant or buy");
            }
            if (did) done.Add(p.Plot.LocalId);
        }
        return done.Count > 0 ? new { done = what, plots = done } : throw Refused($"Nothing to {what}");
    }

    object SetGuard(Args a)
    {
        guard.Set(a.Number("minHpPercent", 0, 95), a.Flag("eat", true));
        return GuardInfo();
    }
}
