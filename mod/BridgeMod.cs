using System.Security.Cryptography;
using System.Text.Json;
using MelvorBridge.Plans;
using MelvorModLoader;

namespace MelvorBridge;

/// <summary>
/// Entry point: starts the localhost server, runs its requests on the game's main thread, and has the plan runner
/// look at the game a few times a second.
/// </summary>
public sealed class BridgeMod : IMod
{
    const int DefaultPort = 48732;
    const long LookEveryMs = 250, LogSameErrorEveryMs = 60_000;

    /// <summary>The bridge's own folder: %APPDATA%\MelvorBridge. Nothing of the game's is kept or changed there.</summary>
    static string StateDir => Path.Combine(
        System.Environment.GetEnvironmentVariable("APPDATA") ?? System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
        "MelvorBridge");

    /// <summary>Where clients find the port and the token.</summary>
    static string ConnectionFile => Path.Combine(StateDir, "connection.json");

    public void OnLoad(ModContext ctx)
    {
        string token = LoadOrCreateToken();
        var jobs = new MainThreadQueue();
        var guard = new Guard(ctx.Log);
        var runner = new PlanRunner(new PlanStore(StateDir), () => DateTime.UtcNow, ctx.Log);
        Commands? commands = null;
        PlanGame? live = null;
        // The open game as plans see it. Remade whenever another game is loaded, gone on the main menu.
        PlanGame? Live()
        {
            var game = GameAccess.CurrentGame is { IsSaveLoaded: true } loaded ? loaded : null;
            if (live != null && !ReferenceEquals(live.Game, game))
            {
                live.Dispose();
                live = null;
            }
            if (live == null && game != null) live = new PlanGame(game, commands!, guard);
            return live;
        }
        commands = new Commands(guard, runner, Live);

        // First the one step that can fail, a port to listen on: when loading fails, nothing may be left running.
        // Requests that come in before the frame handler below is added wait for it.
        var server = new HttpServer(token, async (name, args) =>
            await jobs.Run(() => commands.Execute(name, args), TimeSpan.FromSeconds(10)));
        int port = server.Start(DefaultPort);
        WriteConnection(port, token);
        var window = new PlanWindow(ctx, runner, Live);

        // The loader drops a frame handler for good the first time it throws, so no part may throw, and one part's
        // error must not stop the others.
        var logged = new Dictionary<string, (string Text, long At)>();
        void Part(string name, Action work)
        {
            try { work(); }
            catch (Exception e)
            {
                long now = System.Environment.TickCount64;
                if (logged.TryGetValue(name, out var last) && last.Text == e.Message && now - last.At < LogSameErrorEveryMs) return;
                logged[name] = (e.Message, now);
                ctx.Log($"Error in {name}: {e}");
            }
        }
        long looked = 0;
        ctx.Frame += () =>
        {
            Part("commands", jobs.RunPending);
            Part("safety", () => guard.Check(GameAccess.CurrentGame));
            Part("plan", () =>
            {
                long now = System.Environment.TickCount64;
                if (now - looked < LookEveryMs) return;
                looked = now;
                runner.Tick(Live());
            });
            Part("plan window", window.OnFrame);
        };
        ctx.Log($"Listening on 127.0.0.1:{port}");
    }

    static string LoadOrCreateToken()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(ConnectionFile));
            if (doc.RootElement.GetProperty("token").GetString() is { Length: >= 32 } kept) return kept;
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    }

    static void WriteConnection(int port, string token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConnectionFile)!);
        string temp = ConnectionFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new { port, token, pid = System.Environment.ProcessId, version = BridgeInfo.Version }));
        File.Move(temp, ConnectionFile, overwrite: true);
    }
}
