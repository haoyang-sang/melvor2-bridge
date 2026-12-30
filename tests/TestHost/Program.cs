// Runs the mod's real server and main-thread queue with made-up commands, so they can be tested without the game.
using System.Text.Json;
using MelvorBridge;

var jobs = new MainThreadQueue();
int mainThread = Environment.CurrentManagedThreadId, tries = 0, late = 0;
bool paused = false;

object? Execute(string cmd, JsonElement args)
{
    if (Environment.CurrentManagedThreadId != mainThread) throw new Exception("not on the main thread");
    switch (cmd)
    {
        case "echo": return args.ValueKind == JsonValueKind.Undefined ? null : args.Clone();
        case "refuse": throw new CommandException("refused", "no");
        case "crash": throw new InvalidOperationException("boom");
        case "retry": return ++tries < 5 ? throw new RetryException("stunned") : new { tries };
        case "never": throw new RetryException("stunned");
        case "pause": paused = true; return null;
        case "late": return ++late;
        case "late_count": return late;
        default: throw new CommandException("not_found", $"Unknown command '{cmd}'");
    }
}

var server = new HttpServer("secret", (cmd, args) => jobs.Run(() => Execute(cmd, args), TimeSpan.FromSeconds(1)));
Console.WriteLine(server.Start(48800));
var resume = DateTime.MaxValue;
while (true)
{
    if (paused && resume == DateTime.MaxValue) resume = DateTime.UtcNow.AddSeconds(2);
    if (DateTime.UtcNow >= resume) { paused = false; resume = DateTime.MaxValue; }
    if (!paused) jobs.RunPending();
    Thread.Sleep(5);
}
