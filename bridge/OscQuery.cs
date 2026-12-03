using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using VRC.OSCQuery;

namespace VRChatBridge;

/// Meldet die Brücke per OSCQuery an, empfängt OSC und findet VRChat.
public sealed class VrchatLink : IDisposable
{
    readonly UdpClient udp;
    readonly OSCQueryService service;
    readonly System.Threading.Timer timer;
    IPEndPoint target;
    DateTime ignoreUntil = DateTime.MinValue;
    volatile IReadOnlyList<Mapping> mappings = Array.Empty<Mapping>();
    readonly HashSet<string> endpoints = new();
    Dictionary<string, bool> state;
    int searching;
    volatile bool disposed;

    public int OscPort { get; }
    public int HttpPort { get; }
    public int? VrchatPort => target?.Port;
    public event Action StatusChanged;
    public event Action<object> Command;

    public VrchatLink(IReadOnlyList<Mapping> initial)
    {
        udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        OscPort = ((IPEndPoint)udp.Client.LocalEndPoint).Port;
        HttpPort = Extensions.GetAvailableTcpPort();

        service = new OSCQueryServiceBuilder()
            .WithDiscovery(new MeaModDiscovery())
            .WithHostIP(IPAddress.Loopback)
            .WithOscIP(IPAddress.Loopback)
            .WithTcpPort(HttpPort)
            .WithUdpPort(OscPort)
            .WithServiceName("VRChatDiscordBridge-" + Random.Shared.Next(0x1000, 0xFFFF).ToString("X4"))
            .StartHttpServer()
            .AdvertiseOSC()
            .AdvertiseOSCQuery()
            .Build();

        // Ohne diese Einträge schickt VRChat keine Avatar-Daten.
        service.AddEndpoint<string>("/avatar/change", Attributes.AccessValues.WriteOnly);
        SetMappings(initial);

        _ = Receive();
        timer = new System.Threading.Timer(_ => _ = FindVrchat(), null, 500, 4000);
        _ = Poll();
    }

    async Task Receive()
    {
        while (!disposed)
        {
            try
            {
                var packet = await udp.ReceiveAsync();
                foreach (var (address, value) in Osc.Parse(packet.Buffer)) Handle(address, value);
            }
            catch (Exception) when (disposed) { return; }
            catch (Exception e) { Log.Write("OSC-Empfang: " + e.Message); }
        }
    }

    bool received;

    // Ausweichweg: sendet VRChat nichts an uns, lesen wir die Werte selbst bei VRChat ab.
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(1) };
    readonly Dictionary<string, object> polled = new();
    volatile int vrchatHttp;

    void Handle(string address, object value)
    {
        if (!received)
        {
            received = true;
            Log.Write("Erste OSC-Daten empfangen: " + address);
        }

        Dispatch(address, value);
    }

    void Dispatch(string address, object value)
    {
        if (address == "/avatar/change")
        {
            // Beim Avatar-Laden kommen Standardwerte: ignorieren und echten Zustand zurücksenden.
            ignoreUntil = DateTime.UtcNow.AddSeconds(2);
            _ = Task.Delay(1000).ContinueWith(_ => SendState());
            return;
        }
        if (DateTime.UtcNow < ignoreUntil) return;

        bool on = value switch { bool b => b, int i => i != 0, float x => x > 0.5f, _ => false };
        int number = value switch { bool b => b ? 1 : 0, int i => i, float x => (int)Math.Round(x), _ => 0 };

        foreach (var m in mappings)
        {
            if (m.Address != address) continue;
            bool active = m.Type == "Int" ? number == m.Value : on;
            object command = m.Action switch
            {
                "mute" or "deafen" or "ptt" or "camera" => new { type = "cmd", cmd = m.Action, value = active },
                _ when !active => null,
                "hangup" or "streamstop" => new { type = "cmd", cmd = m.Action },
                "accept" or "decline" => new { type = "cmd", cmd = "call", accept = m.Action == "accept" },
                _ => new { type = "cmd", cmd = "fav", slot = int.Parse(m.Action[3..]) }
            };
            if (command == null) continue;
            Log.Write($"{m.Name} = {value} -> {Settings.Actions.First(a => a.Id == m.Action).Label}");
            Command?.Invoke(command);
        }
    }

    /// Neue Zuordnung übernehmen und bei VRChat anmelden.
    public void SetMappings(IReadOnlyList<Mapping> next)
    {
        foreach (var address in endpoints) service.RemoveEndpoint(address);
        endpoints.Clear();
        foreach (var m in next)
        {
            if (!endpoints.Add(m.Address)) continue;
            if (m.Type == "Int") service.AddEndpoint<int>(m.Address, Attributes.AccessValues.WriteOnly);
            else service.AddEndpoint<bool>(m.Address, Attributes.AccessValues.WriteOnly);
        }
        mappings = next.ToArray();
        SendState();
    }

    /// Zustand aus Discord merken und ins Avatar-Menü schreiben.
    public void SetState(bool mute, bool deafen, bool camera)
    {
        state = new() { ["mute"] = mute, ["deafen"] = deafen, ["camera"] = camera };
        SendState();
    }

    void SendState()
    {
        var to = target;
        var current = state;
        if (to == null || current == null || disposed) return;
        foreach (var m in mappings)
        {
            if (!current.TryGetValue(m.Action, out bool on)) continue;
            Send(m.Type == "Int" ? Osc.Int(m.Address, on ? m.Value : 0) : Osc.Bool(m.Address, on), to);
        }
    }

    async Task Poll()
    {
        bool announced = false;
        while (!disposed)
        {
            await Task.Delay(150);
            int port = vrchatHttp;
            // Kommen echte OSC-Daten an, ist die Abfrage unnötig und würde alles doppelt auslösen.
            if (port == 0 || received) { polled.Clear(); continue; }
            try
            {
                var avatar = await Read(port, "/avatar/change");
                if (avatar != null && polled.TryGetValue("/avatar/change", out var last) && !last.Equals(avatar))
                    polled.Clear(); // neuer Avatar: Werte nur merken, nichts auslösen
                if (avatar != null) polled["/avatar/change"] = avatar;

                foreach (var address in mappings.Select(m => m.Address).Distinct().ToArray())
                {
                    var value = await Read(port, address);
                    if (value == null) { polled.Remove(address); continue; }
                    bool known = polled.TryGetValue(address, out var old);
                    polled[address] = value;
                    if (!known || old.Equals(value)) continue;
                    if (!announced) { announced = true; Log.Write("VRChat sendet nicht selbst, Werte werden abgefragt"); }
                    Dispatch(address, value);
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { }
            catch (Exception e) { Log.Write("Abfrage: " + e.Message); }
        }
    }

    static async Task<object> Read(int port, string address)
    {
        using var response = await http.GetAsync($"http://127.0.0.1:{port}{address}");
        if (!response.IsSuccessStatusCode) return null;
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (!json.RootElement.TryGetProperty("VALUE", out var values) || values.GetArrayLength() == 0) return null;
        var v = values[0];
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => v.TryGetInt32(out int i) ? i : (object)(float)v.GetDouble(),
            JsonValueKind.String => v.GetString(),
            _ => null
        };
    }

    void Send(byte[] data, IPEndPoint to)
    {
        try { udp.Send(data, data.Length, to); }
        catch (Exception e) { Log.Write("OSC-Senden: " + e.Message); }
    }

    async Task FindVrchat()
    {
        if (disposed || Interlocked.Exchange(ref searching, 1) == 1) return;
        try
        {
            service.RefreshServices();
            IPEndPoint found = null;
            int foundHttp = 0;
            foreach (var profile in service.GetOSCQueryServices().ToArray())
            {
                if (profile.name?.StartsWith("VRChat-Client") != true) continue;
                try
                {
                    var info = await Extensions.GetHostInfo(IPAddress.Loopback, profile.port)
                        .WaitAsync(TimeSpan.FromSeconds(2));
                    if (info?.oscPort > 0) { found = new IPEndPoint(IPAddress.Loopback, info.oscPort); foundHttp = profile.port; break; }
                }
                catch (Exception) { /* alter Eintrag oder VRChat auf anderem Gerät */ }
            }
            vrchatHttp = foundHttp;
            if (found?.Port == target?.Port) return;
            target = found;
            Log.Write(found == null ? "VRChat getrennt" : "VRChat gefunden, Port " + found.Port);
            SendState();
            StatusChanged?.Invoke();
        }
        catch (Exception e) { Log.Write("VRChat-Suche: " + e.Message); }
        finally { searching = 0; }
    }

    public void Dispose()
    {
        disposed = true;
        timer.Dispose();
        service.Dispose();
        udp.Dispose();
    }
}
