using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VRChatBridge;

/// WebSocket-Server für das Plugin, nur auf 127.0.0.1 und nur mit Token.
public sealed class PluginServer : IDisposable
{
    readonly HttpListener listener = new();
    readonly SemaphoreSlim sending = new(1, 1);
    readonly string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    readonly string linkFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BetterDiscord", "data", "VRChatBridge.link.json");
    WebSocket client;

    public bool Connected => client?.State == WebSocketState.Open;
    public event Action StatusChanged;
    public event Action<bool, bool> State;

    public PluginServer(int oscPort, int httpPort)
    {
        int port = VRC.OSCQuery.Extensions.GetAvailableTcpPort();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        Directory.CreateDirectory(Path.GetDirectoryName(linkFile));
        File.WriteAllText(linkFile, JsonSerializer.Serialize(new { port, token, oscPort, httpPort }));
        _ = Accept();
    }

    async Task Accept()
    {
        while (listener.IsListening)
        {
            try
            {
                var context = await listener.GetContextAsync();
                if (!Allowed(context.Request))
                {
                    context.Response.StatusCode = 403;
                    context.Response.Close();
                    continue;
                }
                var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
                client?.Abort();
                client = socket;
                Log.Write("Plugin verbunden");
                StatusChanged?.Invoke();
                _ = Receive(socket);
            }
            catch (Exception) when (!listener.IsListening) { return; }
            catch (Exception e) { Log.Write("Verbindung: " + e.Message); }
        }
    }

    bool Allowed(HttpListenerRequest request)
    {
        if (!request.IsWebSocketRequest || request.QueryString["token"] != token) return false;
        string origin = request.Headers["Origin"];
        if (string.IsNullOrEmpty(origin)) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && (uri.Host == "discord.com" || uri.Host.EndsWith(".discord.com"));
    }

    async Task Receive(WebSocket socket)
    {
        var buffer = new byte[4096];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close || !result.EndOfMessage) break;
                using var json = JsonDocument.Parse(buffer.AsMemory(0, result.Count));
                var root = json.RootElement;
                if (root.GetProperty("type").GetString() == "state")
                    State?.Invoke(root.GetProperty("mute").GetBoolean(), root.GetProperty("deafen").GetBoolean());
            }
        }
        catch (Exception e) { Log.Write("Plugin-Empfang: " + e.Message); }
        socket.Abort();
        if (client == socket)
        {
            client = null;
            Log.Write("Plugin getrennt");
            StatusChanged?.Invoke();
        }
    }

    public async void Send(object message)
    {
        var socket = client;
        if (socket?.State != WebSocketState.Open) return;
        await sending.WaitAsync();
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message));
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch (Exception e) { Log.Write("Plugin-Senden: " + e.Message); }
        finally { sending.Release(); }
    }

    public void Dispose()
    {
        client?.Abort();
        listener.Close();
        try { File.Delete(linkFile); } catch (IOException) { }
    }
}
