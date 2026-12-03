using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace VRChatBridge;

static class Log
{
    public static readonly string File = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VRChatDiscordBridge", "protokoll.log");
    static readonly object Gate = new();
    static readonly Queue<string> Lines = new();
    public static event Action<string> Added;

    public static string[] Recent()
    {
        lock (Gate) return Lines.ToArray();
    }

    public static void Write(string text)
    {
        string line = $"{DateTime.Now:HH:mm:ss} {text}";
        lock (Gate)
        {
            Lines.Enqueue(line);
            if (Lines.Count > 200) Lines.Dequeue();
        }
        Added?.Invoke(line);
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File));
                if (new FileInfo(File) is { Exists: true, Length: > 1_000_000 }) System.IO.File.Delete(File);
                System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
            }
            catch (IOException) { }
        }
    }
}

sealed class Tray : ApplicationContext
{
    public Settings Settings { get; } = Settings.Load();
    public List<(string Id, string Label)> Channels { get; private set; } = new();
    MainForm form;

    const string RunKey = Installer.RunKey;
    const string RunName = Installer.RunName;

    readonly Control ui = new();
    readonly NotifyIcon icon = new() { Visible = true };
    readonly ToolStripMenuItem discord = new() { Enabled = false };
    readonly ToolStripMenuItem vrchat = new() { Enabled = false };
    readonly ToolStripMenuItem ports = new() { Enabled = false };
    readonly ToolStripMenuItem autostart = new("Autostart") { CheckOnClick = true };
    VrchatLink link;
    PluginServer server;
    string error;

    public Tray(bool showWindow)
    {
        _ = ui.Handle; // für BeginInvoke aus Hintergrund-Threads

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[]
        {
            discord, vrchat, ports, new ToolStripSeparator(),
            new ToolStripMenuItem("Fenster öffnen", null, (_, _) => ShowWindow()),
            new ToolStripMenuItem("Protokoll öffnen", null, (_, _) => OpenLog()),
            new ToolStripMenuItem("Neu verbinden", null, (_, _) => Connect()),
            autostart,
            new ToolStripMenuItem("Deinstallieren", null, (_, _) => Process.Start(Installer.Target, "--uninstall"))
                { Visible = Installer.IsInstalled },
            new ToolStripMenuItem("Beenden", null, (_, _) => Quit())
        });
        icon.ContextMenuStrip = menu;
        icon.DoubleClick += (_, _) => ShowWindow();

        FirstRunAutostart();
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            autostart.Checked = key?.GetValue(RunName) != null;
        autostart.CheckedChanged += (_, _) => { SetAutostart(autostart.Checked); form?.Reload(); };

        Connect();
        if (showWindow) ShowWindow();
        _ = Updater.Run(() => ui.BeginInvoke(Quit));
    }

    public void RequestWindow() => ui.BeginInvoke(ShowWindow);

    void ShowWindow()
    {
        if (form == null || form.IsDisposed)
        {
            form = new MainForm(this);
            form.FormClosed += (_, _) => form = null;
        }
        form.Show();
        form.WindowState = FormWindowState.Normal;
        form.Activate();
        RequestChannels();
    }

    public bool Autostart
    {
        get => autostart.Checked;
        set => autostart.Checked = value;
    }

    public void RequestChannels() => server?.Send(new { type = "requestChannels" });

    public string StatusText() => string.Join(Environment.NewLine + Environment.NewLine,
        discord.Text, vrchat.Text, ports.Text, "Mikro: " + (micMuted == null ? "-" : micMuted.Value ? "stumm" : "an"));

    bool? micMuted;

    public void SetMappings(List<Mapping> mappings)
    {
        Settings.Mappings = mappings;
        Settings.Save();
        link?.SetMappings(mappings);
        Log.Write("Parameter-Zuordnung übernommen");
    }

    public void SetFavorite(string slot, string id)
    {
        var next = new Dictionary<string, string>(Settings.Favorites);
        if (id == null) next.Remove(slot);
        else next[slot] = id;
        Settings.Favorites = next;
        Publish();
    }

    public void SetToasts(bool on)
    {
        Settings.Toasts = on;
        Publish();
    }

    /// Speichern und an Plugin und Fenster weitergeben.
    void Publish()
    {
        Settings.Save();
        server?.Send(Settings.ForPlugin());
        form?.Reload();
    }

    void OnPlugin(JsonElement message)
    {
        try
        {
            switch (message.GetProperty("type").GetString())
            {
                case "state":
                    bool mute = message.GetProperty("mute").GetBoolean();
                    bool deafen = message.GetProperty("deafen").GetBoolean();
                    micMuted = mute || deafen;
                    link?.SetState(mute, deafen, message.TryGetProperty("camera", out var cam) && cam.GetBoolean());
                    form?.Reload();
                    break;
                case "channels":
                    Channels = message.GetProperty("list").EnumerateArray()
                        .Select(c => (c.GetProperty("id").GetString(), c.GetProperty("label").GetString())).ToList();
                    form?.Reload();
                    break;
                case "setFavorite":
                    var id = message.GetProperty("id");
                    SetFavorite(message.GetProperty("slot").GetString(), id.ValueKind == JsonValueKind.Null ? null : id.GetString());
                    break;
                case "setToasts":
                    SetToasts(message.GetProperty("value").GetBoolean());
                    break;
                case "import":
                    if (Settings.Imported) break;
                    var favorites = message.GetProperty("favorites").Deserialize<Dictionary<string, string>>();
                    foreach (var pair in Settings.Favorites) favorites[pair.Key] = pair.Value;
                    Settings.Favorites = favorites;
                    Settings.Toasts = message.GetProperty("toasts").GetBoolean();
                    Settings.Imported = true;
                    Publish();
                    break;
                case "result":
                    Log.Write("Discord: " + message.GetProperty("text").GetString());
                    break;
            }
        }
        catch (Exception e) { Log.Write("Nachricht vom Plugin ungültig: " + e.Message); }
    }

    void PluginChanged()
    {
        if (server?.Connected == true)
        {
            server.Send(Settings.ForPlugin());
            RequestChannels();
        }
        else micMuted = null;
        Changed();
    }

    void Connect()
    {
        Disconnect();
        error = null;
        try
        {
            link = new VrchatLink(Settings.Mappings);
            server = new PluginServer(link.OscPort, link.HttpPort);
            var currentServer = server;
            link.Command += currentServer.Send;
            // Plugin-Ereignisse laufen auf dem UI-Thread, damit Einstellungen nur dort geändert werden.
            server.Message += message => ui.BeginInvoke(() => OnPlugin(message));
            link.StatusChanged += Changed;
            server.StatusChanged += () => ui.BeginInvoke(PluginChanged);
            Log.Write($"Brücke gestartet (OSC {link.OscPort}, OSCQuery {link.HttpPort})");
        }
        catch (Exception e)
        {
            error = e.Message;
            Log.Write("Start fehlgeschlagen: " + e);
        }
        Refresh();
    }

    void Changed()
    {
        // Das Plugin braucht den VRChat-Status für seine Anzeige.
        server?.Send(new { type = "vrchat", connected = link?.VrchatPort != null });
        if (!ui.IsDisposed) ui.BeginInvoke(Refresh);
    }

    void Refresh()
    {
        bool plugin = server?.Connected == true;
        bool game = link?.VrchatPort != null;

        discord.Text = error != null ? "Fehler: siehe Protokoll" : "Discord: " + (plugin ? "verbunden" : "wartet");
        vrchat.Text = "VRChat: " + (game ? "verbunden" : "nicht gefunden");
        ports.Text = link == null ? "Ports: -" : $"Ports: OSC {link.OscPort}, VRChat {link.VrchatPort?.ToString() ?? "-"}";

        var color = error != null || !plugin ? Color.FromArgb(226, 75, 74)
            : !game ? Color.FromArgb(239, 179, 39)
            : Color.FromArgb(79, 227, 204);
        var old = icon.Icon;
        icon.Icon = MakeIcon(color);
        old?.Dispose();
        icon.Text = $"VRChat-Brücke: {discord.Text}";
        form?.Reload();
    }

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    static Icon MakeIcon(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var back = new SolidBrush(Color.FromArgb(15, 20, 23));
            using var pen = new Pen(color, 3);
            using var front = new SolidBrush(color);
            using var font = new Font("Consolas", 15, FontStyle.Bold, GraphicsUnit.Pixel);
            g.FillRectangle(back, 0, 0, 32, 32);
            g.DrawRectangle(pen, 1, 1, 29, 29);
            g.DrawString("VR", font, front, 6, 8);
        }
        var handle = bitmap.GetHicon();
        using var temp = Icon.FromHandle(handle);
        var result = (Icon)temp.Clone();
        DestroyIcon(handle);
        return result;
    }

    static void OpenLog()
    {
        Log.Write("Protokoll geöffnet");
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Log.File}\""));
    }

    static void FirstRunAutostart()
    {
        var marker = Path.Combine(Path.GetDirectoryName(Log.File), "eingerichtet");
        if (File.Exists(marker)) return;
        SetAutostart(true);
        Directory.CreateDirectory(Path.GetDirectoryName(marker));
        File.WriteAllText(marker, "");
    }

    static void SetAutostart(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(RunName, false);
    }

    void Disconnect()
    {
        server?.Dispose();
        link?.Dispose();
        server = null;
        link = null;
    }

    void Quit()
    {
        Disconnect();
        icon.Visible = false;
        icon.Dispose();
        ExitThread();
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--uninstall"))
        {
            ApplicationConfiguration.Initialize();
            Installer.Uninstall(args.Contains("--silent"));
            return;
        }
        if (args.Contains("--install") || Path.GetFileNameWithoutExtension(Environment.ProcessPath).StartsWith("VRChatBridge-Setup"))
        {
            Installer.Install();
            return;
        }
        using var single = new Mutex(true, "VRChatDiscordBridge", out bool first);
        // Ein zweiter Start (Verknüpfung) bittet die laufende Brücke, ihr Fenster zu zeigen.
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "VRChatDiscordBridge-Fenster");
        if (!first)
        {
            show.Set();
            return;
        }
        Installer.RefreshPlugin();
        ApplicationConfiguration.Initialize();
        var tray = new Tray(args.Contains("--fenster"));
        var waiting = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => tray.RequestWindow(), null, -1, false);
        Application.Run(tray);
        waiting.Unregister(null);
    }
}
