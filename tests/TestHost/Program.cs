// Runs the mod's real server, main-thread queue and plan engine with a made-up game, so they can be tested without
// the game. Argument: the folder the plan engine keeps its files in.
using System.Text.Json;
using MelvorBridge;
using MelvorBridge.Plans;

var jobs = new MainThreadQueue();
int mainThread = Environment.CurrentManagedThreadId, tries = 0, late = 0;
bool paused = false;
var game = new FakeGame();
var runner = new PlanRunner(new PlanStore(args.Length > 0 ? args[0] : Directory.CreateTempSubdirectory("melvor2-testhost-").FullName), () => game.Now, _ => { });
var plans = new PlanCommands(runner);

IPlanGame? Game() => game.Open ? game : null;

object? Execute(string cmd, JsonElement args)
{
    if (Environment.CurrentManagedThreadId != mainThread) throw new Exception("not on the main thread");
    if (PlanCommands.Handles(cmd)) return plans.Execute(cmd, args, Game());
    switch (cmd)
    {
        case "echo": return args.ValueKind == JsonValueKind.Undefined ? null : args.Clone();
        case "lazy": return args.EnumerateObject().Select(p => p.Name);
        case "lazy_thread": return new[] { 1 }.Select(_ => Environment.CurrentManagedThreadId == mainThread);
        case "unwritable": return new[] { 1 }.Select<int, int>(_ => throw new InvalidOperationException("late"));
        case "refuse": throw new CommandException("refused", "no");
        case "crash": throw new InvalidOperationException("boom");
        case "retry": return ++tries < 5 ? throw new RetryException("stunned") : new { tries };
        case "never": throw new RetryException("stunned");
        case "pause": paused = true; return null;
        case "late": return ++late;
        case "late_count": return late;
        // The scripted game: change it, read what the plan engine asked of it, and move its clock.
        case "fake": game.Set(args); return game.Describe();
        case "calls": return game.TakeCalls();
        case "advance":
        {
            double seconds = args.GetProperty("seconds").GetDouble(), step = args.TryGetProperty("step", out var s) ? s.GetDouble() : 1;
            for (double done = 0; done < seconds; done += step)
            {
                game.Now = game.Now.AddSeconds(Math.Min(step, seconds - done));
                runner.Tick(Game());
            }
            return plans.Execute("plan_status", default, Game());
        }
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
