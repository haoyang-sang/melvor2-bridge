using GamesByMalcs.Melvor2.Entities.Quests;

namespace MelvorBridge;

/// <summary>Quests: what they ask for, and the buttons of the quest page (start, give, confirm, claim). Goals are only ever met by playing.</summary>
static class Quests
{
    static QuestsComponent Component(World w) => w.Entity<QuestsEntity>().Quests;

    public static ActiveQuest Find(World w, string id) =>
        Component(w).ActiveQuests.Values.FirstOrDefault(q => q.Data.LocalId.Equals(id, StringComparison.OrdinalIgnoreCase) || $"{q.DisplayName}".Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new CommandException("not_found", $"There is no quest '{id}'. 'quests' lists them.");

    /// <summary>"MQ2": the quest is completed. "MQ2/3": its third step is. Null when there is no such quest or step.</summary>
    public static bool? Done(World w, string what)
    {
        string[] parts = what.Split('/', 2);
        ActiveQuest quest;
        try { quest = Find(w, parts[0].Trim()); }
        catch (CommandException) { return null; }
        bool all = quest.State is QuestState.Completed or QuestState.Claimed;
        if (parts.Length == 1) return all;
        return int.TryParse(parts[1], out int n) && n >= 1 && n <= quest.ActiveSteps.Count ? all || quest.ActiveSteps[n - 1].State == QuestStepState.Complete : null;
    }

    /// <summary>The game's text without its markup: "[b]Kill[/b] 5" is "Kill 5".</summary>
    static string Plain(string text) => System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(text, @"\[img[^\]]*\].*?\[/img\]", ""), @"\[/?[a-z_]+[^\]]*\]", "").Trim();

    static object Task(World w, ActiveQuestTask t) => new
    {
        state = $"{t.State}",
        give = t.Costs == null ? null : new
        {
            given = t.CostsMet,
            items = t.Costs.Items.Select(i => new { id = i.Item.Id, quantity = i.Quantity, have = w.Bank.Inventory.GetQuantity(i.Item) }),
            currencies = t.Costs.Currencies.Select(c => new { id = c.Currency.Id, quantity = c.Quantity, have = w.Bank.Wallet.GetQuantity(c.Currency) }),
        },
        goals = t.ActiveGoals.Select(g => new { goal = Plain(g.GetBaseDescription()), progress = g.CurrentProgress, want = g.MaxProgress, done = g.IsComplete }),
    };

    public static object List(World w, string? only, bool all) =>
        (only != null ? [Find(w, only)] : Component(w).ActiveQuests.Values.Where(q => all || q.State is QuestState.InProgress or QuestState.Completed || (q.State == QuestState.Unstarted && q.IsUnlocked)))
        .Select(q => new
        {
            id = q.Data.LocalId, name = $"{q.DisplayName}", act = $"{q.Category.DisplayName}", state = $"{q.State}", unlocked = q.IsUnlocked,
            // The steps after the current one are hidden in the game until they are reached, so they are not told here either.
            steps = q.ActiveSteps.Select((s, i) => (Step: s, Number: i + 1)).Where(s => s.Step.State != QuestStepState.Inactive)
                .Select(s => new { step = s.Number, of = q.ActiveSteps.Count, state = $"{s.Step.State}", tasks = s.Step.ActiveTasks.Select(t => Task(w, t)).ToList() }).ToList(),
        }).ToList();

    /// <summary>Presses what there is to press for one quest: starts it, hands in what the current step asks for, claims the rewards.</summary>
    public static object Do(World w, string id)
    {
        ActiveQuest quest = Find(w, id);
        var did = new List<string>();
        if (quest.State == QuestState.Unstarted)
        {
            if (!quest.IsUnlocked) throw new CommandException("refused", $"{quest.DisplayName} is locked");
            quest.Start();
            did.Add("started");
        }
        // One hand-in can open the next, so look again after each.
        while (quest.State == QuestState.InProgress && Open(quest) is { } task && Press(w, quest, task) is { } done) did.Add(done);
        if (quest.State == QuestState.Completed && Component(w).ClaimRewards(quest)) did.Add("claimed the rewards");
        if (did.Count == 0 && quest.State != QuestState.Claimed) throw new CommandException("refused", $"{quest.DisplayName}: {Waiting(w, quest)}");
        return new { quest = quest.Data.LocalId, name = $"{quest.DisplayName}", did, state = $"{quest.State}" };
    }

    static ActiveQuestTask? Open(ActiveQuest quest) =>
        quest.ActiveSteps.Where(s => s.State == QuestStepState.Active).SelectMany(s => s.ActiveTasks).FirstOrDefault(t => t.State == QuestStepState.Active);

    static string? Press(World w, ActiveQuest quest, ActiveQuestTask task)
    {
        if (task.Costs is { } costs && !task.CostsMet && Component(w).ExecuteTaskCosts(task))
            return "gave " + string.Join(", ", costs.Items.Select(i => $"{i.Quantity} {i.Item.DisplayName}").Concat(costs.Currencies.Select(c => $"{c.Quantity} {c.Currency.DisplayName}")));
        if (task.ConditionGoals == null || task.ConditionGoalsConfirmed) return null;
        task.ConfirmConditionGoals();
        return task.ConditionGoalsConfirmed ? "confirmed a goal" : null;
    }

    static string Waiting(World w, ActiveQuest quest)
    {
        if (quest.State == QuestState.Completed) return "the rewards do not fit in the bank";
        if (Open(quest) is not { } task) return "nothing to do right now";
        var lacks = task.Costs == null || task.CostsMet ? [] : task.Costs.Items.Where(i => w.Bank.Inventory.GetQuantity(i.Item) < i.Quantity)
            .Select(i => $"{w.Bank.Inventory.GetQuantity(i.Item)} of {i.Quantity} {i.Item.DisplayName}").ToList();
        var goals = task.ActiveGoals.Where(g => !g.IsComplete).Select(g => $"{g.GetBaseDescription()} ({g.CurrentProgress:0}/{g.MaxProgress:0})");
        return Plain("still needs " + string.Join(", ", lacks.Concat(goals)));
    }
}
