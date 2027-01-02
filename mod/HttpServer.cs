using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MelvorBridge;

/// <summary>
/// A small HTTP/1.1 server on 127.0.0.1. GET /health needs no token; POST /call does.
/// Browser pages cannot use it: any request with an Origin header or a foreign Host is refused.
/// </summary>
public sealed class HttpServer(string token, Func<string, JsonElement, Task<JsonElement>> call)
{
    // The largest request is a plan file of 64 KB, sent as data and as its text, with up to six characters for one.
    const int MaxHeader = 16 * 1024, MaxBody = 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    readonly byte[] _token = Encoding.ASCII.GetBytes(token);
    readonly SemaphoreSlim _slots = new(16);
    int _port;

    public int Start(int firstPort)
    {
        for (int port = firstPort; port < firstPort + 20; port++)
        {
            var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try { listener.Start(); }
            catch (SocketException) { continue; }
            _port = port;
            _ = Task.Run(() => AcceptLoop(listener));
            return port;
        }
        throw new IOException($"No free port between {firstPort} and {firstPort + 19}");
    }

    async Task AcceptLoop(TcpListener listener)
    {
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(); }
            catch (SocketException) { await Task.Delay(100); continue; }
            await _slots.WaitAsync();
            _ = Task.Run(async () =>
            {
                try { using (client) await Serve(client); }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                finally { _slots.Release(); }
            });
        }
    }

    async Task Serve(TcpClient client)
    {
        NetworkStream stream = client.GetStream();
        int status; object reply;
        try
        {
            using var readLimit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var (method, path, headers, body) = await ReadRequest(stream, readLimit.Token);
            (status, reply) = await Route(method, path, headers, body);
        }
        catch (CommandException e) { (status, reply) = Error(e.Code, e.Message); }
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(reply, Json);
        string head = $"HTTP/1.1 {status} {(HttpStatusCode)status}\r\nContent-Type: application/json\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n";
        using var writeLimit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), writeLimit.Token);
        await stream.WriteAsync(data, writeLimit.Token);
    }

    static async Task<(string, string, Dictionary<string, string>, byte[])> ReadRequest(Stream stream, CancellationToken stop)
    {
        var buffer = new byte[MaxHeader];
        int have = 0, end;
        while ((end = buffer.AsSpan(0, have).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (have == buffer.Length) throw new CommandException("bad_request", "Header too large");
            int n = await stream.ReadAsync(buffer.AsMemory(have), stop);
            if (n == 0) throw new IOException("closed");
            have += n;
        }
        string[] lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
        string[] first = lines[0].Split(' ');
        if (first.Length != 3) throw new CommandException("bad_request", "Malformed request line");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0 || !headers.TryAdd(line[..colon], line[(colon + 1)..].Trim()))
                throw new CommandException("bad_request", "Malformed or repeated header");
        }
        if (headers.ContainsKey("Transfer-Encoding")) throw new CommandException("bad_request", "Send a Content-Length");
        int length = 0;
        if (headers.TryGetValue("Content-Length", out string? text) && (!int.TryParse(text, out length) || length < 0))
            throw new CommandException("bad_request", "Bad Content-Length");
        if (length > MaxBody) throw new CommandException("too_large", $"The request is larger than {MaxBody / 1024} KB");
        var body = new byte[length];
        int early = Math.Min(length, have - end - 4);
        buffer.AsSpan(end + 4, early).CopyTo(body);
        await stream.ReadExactlyAsync(body.AsMemory(early), stop);
        return (first[0], first[1], headers, body);
    }

    async Task<(int, object)> Route(string method, string path, Dictionary<string, string> headers, byte[] body)
    {
        string host = headers.GetValueOrDefault("Host", "");
        if (headers.ContainsKey("Origin") || (host != $"127.0.0.1:{_port}" && host != $"localhost:{_port}"))
            return Error("forbidden", "Browser pages and foreign hosts are not allowed");
        if (method == "GET" && path == "/health") return (200, new { ok = true, data = new { name = "melvor2-bridge", version = BridgeInfo.Version } });
        byte[] given = Encoding.ASCII.GetBytes(headers.GetValueOrDefault("Authorization", ""));
        if (!CryptographicOperations.FixedTimeEquals(given, [.. "Bearer "u8, .. _token])) return Error("unauthorized", "Missing or wrong token");
        if (method != "POST" || path != "/call") return Error("not_found", "Use POST /call");
        try
        {
            using var doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("cmd", out var cmd) || cmd.ValueKind != JsonValueKind.String)
                return Error("bad_request", "Send {\"cmd\": \"...\", \"args\": {...}}");
            JsonElement args = root.TryGetProperty("args", out var a) ? a : default;
            if (args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined)) return Error("bad_request", "args must be an object");
            return (200, new { ok = true, data = await call(cmd.GetString()!, args) });
        }
        catch (JsonException e) { return Error("bad_request", "Invalid JSON: " + e.Message); }
        catch (CommandException e) { return Error(e.Code, e.Message); }
        catch (Exception e) when (e is not (IOException or SocketException)) { return Error("internal", $"{e.GetType().Name}: {e.Message}"); }
    }

    static (int, object) Error(string code, string message) => (code switch
    {
        "bad_request" => 400, "unauthorized" => 401, "forbidden" => 403, "not_found" => 404,
        "refused" => 409, "too_large" => 413, "invalid_plan" => 422, "not_ready" => 503, "timeout" => 504, _ => 500,
    }, new { ok = false, error = new { code, message } });
}
