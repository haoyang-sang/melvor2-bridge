using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MelvorBridge.Plans;

/// <summary>The plan engine's files: the plan being followed and how far it is, a log, and every file that was applied.</summary>
public sealed class PlanStore(string directory)
{
    const int KeptFiles = 50;
    const long LogLimit = 1024 * 1024;
    static readonly JsonSerializerOptions s_line = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    string State => Path.Combine(directory, "plan.json");
    string Log => Path.Combine(directory, "plan-log.jsonl");
    string OlderLog => Path.Combine(directory, "plan-log.1.jsonl");
    string Kept => Path.Combine(directory, "plans");

    public string? Load() => File.Exists(State) ? File.ReadAllText(State) : null;

    /// <summary>Written beside the file and moved over it: a crash leaves the old state or the new one, never half of one.</summary>
    public void Save(string json)
    {
        Directory.CreateDirectory(directory);
        string temp = State + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, State, overwrite: true);
    }

    public void Forget() => File.Delete(State);

    /// <summary>Moves a state file that cannot be used out of the way, and keeps it for a person to look at.</summary>
    public string SetAside()
    {
        string aside = $"{State}.unreadable-{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";
        File.Move(State, aside, overwrite: true);
        return aside;
    }

    public void Append(object entry)
    {
        Directory.CreateDirectory(directory);
        if (File.Exists(Log) && new FileInfo(Log).Length > LogLimit) File.Move(Log, OlderLog, overwrite: true);
        File.AppendAllText(Log, JsonSerializer.Serialize(entry, s_line) + "\n");
    }

    /// <summary>The newest log entries, newest first.</summary>
    public List<JsonElement> Tail(int limit)
    {
        var lines = new List<string>();
        foreach (string file in new[] { OlderLog, Log })
            if (File.Exists(file)) lines.AddRange(File.ReadLines(file));
        var entries = new List<JsonElement>();
        for (int i = lines.Count - 1; i >= 0 && entries.Count < limit; i--)
            try { entries.Add(JsonDocument.Parse(lines[i]).RootElement.Clone()); }
            catch (JsonException) { }   // a line cut short when the game was killed
        return entries;
    }

    static long Number(string path) => long.TryParse(Path.GetFileName(path).Split('-')[0], out long n) ? n : 0;

    /// <summary>
    /// Keeps a copy of an applied file, and of the 50 newest only. The copies are numbered in the order they were
    /// applied: a clock can repeat itself or go back, a count cannot.
    /// </summary>
    public void Keep(string source, DateTime at)
    {
        Directory.CreateDirectory(Kept);
        var kept = Directory.GetFiles(Kept, "*.yaml").Where(f => Number(f) > 0).OrderBy(Number).ToList();
        long next = kept.Count == 0 ? 1 : Number(kept[^1]) + 1;
        File.WriteAllText(Path.Combine(Kept, $"{next:000000}-{at.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.yaml"), source);
        foreach (string old in kept.Take(kept.Count + 1 - KeptFiles)) File.Delete(old);
    }
}
