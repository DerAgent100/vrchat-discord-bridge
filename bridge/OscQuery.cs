using System.Net;
using System.Net.Sockets;
using VRC.OSCQuery;

namespace VRChatBridge;

/// Meldet die Brücke per OSCQuery an, empfängt OSC und findet VRChat.
public sealed class VrchatLink : IDisposable
{
    const string Prefix = "/avatar/parameters/DC/";

    readonly UdpClient udp;
    readonly OSCQueryService service;
    readonly System.Threading.Timer timer;
    IPEndPoint target;
    DateTime ignoreUntil = DateTime.MinValue;
    bool? mute, deafen;
    int searching;
    volatile bool disposed;

    public int OscPort { get; }
    public int HttpPort { get; }
    public int? VrchatPort => target?.Port;
    public event Action StatusChanged;
    public event Action<object> Command;

    public VrchatLink()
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
            .WithServiceName("VRChatDiscordBridge")
            .StartHttpServer()
            .AdvertiseOSC()
            .AdvertiseOSCQuery()
            .Build();

        // Ohne diese Einträge schickt VRChat keine Avatar-Daten.
        service.AddEndpoint<string>("/avatar/change", Attributes.AccessValues.WriteOnly);
        service.AddEndpoint<bool>(Prefix + "Mute", Attributes.AccessValues.WriteOnly);
        service.AddEndpoint<bool>(Prefix + "Deafen", Attributes.AccessValues.WriteOnly);
        service.AddEndpoint<bool>(Prefix + "Hangup", Attributes.AccessValues.WriteOnly);
        service.AddEndpoint<int>(Prefix + "Fav", Attributes.AccessValues.WriteOnly);
        service.AddEndpoint<int>(Prefix + "Call", Attributes.AccessValues.WriteOnly);

        _ = Receive();
        timer = new System.Threading.Timer(_ => _ = FindVrchat(), null, 500, 4000);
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

    void Handle(string address, object value)
    {
        if (address == "/avatar/change")
        {
            // Beim Avatar-Laden kommen Standardwerte: ignorieren und echten Zustand zurücksenden.
            ignoreUntil = DateTime.UtcNow.AddSeconds(2);
            _ = Task.Delay(1000).ContinueWith(_ => SendState());
            return;
        }
        if (!address.StartsWith(Prefix) || DateTime.UtcNow < ignoreUntil) return;

        bool on = value switch { bool b => b, int i => i != 0, float f => f > 0.5f, _ => false };
        int number = value switch { int i => i, float f => (int)Math.Round(f), _ => 0 };

        object command = address[Prefix.Length..] switch
        {
            "Mute" => new { type = "cmd", cmd = "mute", value = on },
            "Deafen" => new { type = "cmd", cmd = "deafen", value = on },
            "Hangup" when on => new { type = "cmd", cmd = "hangup" },
            "Fav" when number is >= 1 and <= 8 => new { type = "cmd", cmd = "fav", slot = number },
            "Call" when number is 1 or 2 => new { type = "cmd", cmd = "call", accept = number == 1 },
            _ => null
        };
        if (command != null) Command?.Invoke(command);
    }

    /// Zustand aus Discord merken und ins Avatar-Menü schreiben.
    public void SetState(bool newMute, bool newDeafen)
    {
        mute = newMute;
        deafen = newDeafen;
        SendState();
    }

    void SendState()
    {
        var to = target;
        if (to == null || mute == null || disposed) return;
        Send(Osc.Bool(Prefix + "Mute", mute.Value), to);
        Send(Osc.Bool(Prefix + "Deafen", deafen.Value), to);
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
            foreach (var profile in service.GetOSCQueryServices().ToArray())
            {
                if (profile.name?.StartsWith("VRChat-Client") != true) continue;
                try
                {
                    var info = await Extensions.GetHostInfo(IPAddress.Loopback, profile.port)
                        .WaitAsync(TimeSpan.FromSeconds(2));
                    if (info?.oscPort > 0) { found = new IPEndPoint(IPAddress.Loopback, info.oscPort); break; }
                }
                catch (Exception) { /* alter Eintrag oder VRChat auf anderem Gerät */ }
            }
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
