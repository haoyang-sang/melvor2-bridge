using System.Security.Cryptography;
using System.Text.Json;
using MelvorModLoader;

namespace MelvorBridge;

/// <summary>Entry point: starts the localhost server and runs its requests on the game's main thread.</summary>
public sealed class BridgeMod : IMod
{
    const int DefaultPort = 48732;

    /// <summary>Where clients find the port and the token: %APPDATA%\MelvorBridge\connection.json.</summary>
    static string ConnectionFile => Path.Combine(
        System.Environment.GetEnvironmentVariable("APPDATA") ?? System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
        "MelvorBridge", "connection.json");

    public void OnLoad(ModContext ctx)
    {
        string token = LoadOrCreateToken();
        var jobs = new MainThreadQueue();
        var guard = new Guard(ctx.Log);
        var commands = new Commands(guard);
        ctx.Frame += () =>
        {
            jobs.RunPending();
            guard.Check(GameAccess.CurrentGame);
        };

        var server = new HttpServer(token, async (name, args) =>
            await jobs.Run(() => commands.Execute(name, args), TimeSpan.FromSeconds(10)));
        int port = server.Start(DefaultPort);
        WriteConnection(port, token);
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
