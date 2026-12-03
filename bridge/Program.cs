using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VRChatBridge;

static class Log
{
    public static readonly string File = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VRChatDiscordBridge", "protokoll.log");
    static readonly object Gate = new();

    public static void Write(string text)
    {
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
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "VRChatDiscordBridge";

    readonly Control ui = new();
    readonly NotifyIcon icon = new() { Visible = true };
    readonly ToolStripMenuItem discord = new() { Enabled = false };
    readonly ToolStripMenuItem vrchat = new() { Enabled = false };
    readonly ToolStripMenuItem ports = new() { Enabled = false };
    readonly ToolStripMenuItem autostart = new("Autostart") { CheckOnClick = true };
    VrchatLink link;
    PluginServer server;
    string error;

    public Tray()
    {
        _ = ui.Handle; // für BeginInvoke aus Hintergrund-Threads

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[]
        {
            discord, vrchat, ports, new ToolStripSeparator(),
            new ToolStripMenuItem("Protokoll öffnen", null, (_, _) => OpenLog()),
            new ToolStripMenuItem("Neu verbinden", null, (_, _) => Connect()),
            autostart,
            new ToolStripMenuItem("Beenden", null, (_, _) => Quit())
        });
        icon.ContextMenuStrip = menu;

        FirstRunAutostart();
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            autostart.Checked = key?.GetValue(RunName) != null;
        autostart.CheckedChanged += (_, _) => SetAutostart(autostart.Checked);

        Connect();
    }

    void Connect()
    {
        Disconnect();
        error = null;
        try
        {
            link = new VrchatLink();
            server = new PluginServer(link.OscPort, link.HttpPort);
            var currentServer = server;
            var currentLink = link;
            link.Command += currentServer.Send;
            server.State += currentLink.SetState;
            link.StatusChanged += Changed;
            server.StatusChanged += Changed;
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
    static void Main()
    {
        using var single = new Mutex(true, "VRChatDiscordBridge", out bool first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        Application.Run(new Tray());
    }
}
