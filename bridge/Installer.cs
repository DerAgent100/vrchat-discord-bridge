using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VRChatBridge;

/// Selbstinstallation: dieselbe EXE ist auch das Installationsprogramm (--install).
static class Installer
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string RunName = "VRChatDiscordBridge";

    static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "VRChatBridge");
    public static readonly string Target = Path.Combine(Folder, "VRChatBridge.exe");

    public static bool IsInstalled => string.Equals(Environment.ProcessPath, Target, StringComparison.OrdinalIgnoreCase);

    public static void Install()
    {
        try
        {
            bool update = File.Exists(Target);
            foreach (var other in Process.GetProcessesByName("VRChatBridge"))
            {
                if (other.Id == Environment.ProcessId) continue;
                other.Kill();
                other.WaitForExit(10_000);
            }
            Directory.CreateDirectory(Folder);
            for (int attempt = 1; ; attempt++)
            {
                try { File.Copy(Environment.ProcessPath, Target, true); break; }
                catch (IOException) when (attempt < 20) { Thread.Sleep(500); }
            }

            // Beim Update eine vom Nutzer abgeschaltete Autostart-Einstellung respektieren.
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                if (!update || key.GetValue(RunName) != null) key.SetValue(RunName, $"\"{Target}\"");
            Directory.CreateDirectory(Path.GetDirectoryName(Log.File));
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(Log.File), "eingerichtet"), "");

            CreateShortcut();
            WritePlugin();
            Log.Write("Installiert: Version " + Updater.Current);
            Process.Start(new ProcessStartInfo(Target) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Write("Installation fehlgeschlagen: " + e);
            MessageBox.Show("Installation fehlgeschlagen: " + e.Message, "VRChat Bridge");
        }
    }

    /// Desktop-Verknüpfung nur einmal anlegen, damit sie gelöscht bleibt, wenn der Nutzer sie entfernt.
    static void CreateShortcut()
    {
        var marker = Path.Combine(Path.GetDirectoryName(Log.File), "verknuepfung");
        if (File.Exists(marker)) return;
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            var link = shell.CreateShortcut(Path.Combine(desktop, "VRChat Bridge.lnk"));
            link.TargetPath = Target;
            link.WorkingDirectory = Folder;
            link.Description = "VRChat Discord Bridge öffnen";
            link.Save();
            File.WriteAllText(marker, "");
        }
        catch (Exception e) { Log.Write("Verknüpfung nicht angelegt: " + e.Message); }
    }

    /// Legt das mitgelieferte Plugin in BetterDiscord ab, aber nie über eine neuere Version.
    static void WritePlugin()
    {
        var plugins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BetterDiscord", "plugins");
        if (!Directory.Exists(plugins)) return;
        var file = Path.Combine(plugins, "VRChatBridge.plugin.js");

        using var stream = typeof(Installer).Assembly.GetManifestResourceStream("VRChatBridge.plugin.js");
        using var reader = new StreamReader(stream);
        string content = reader.ReadToEnd();

        if (File.Exists(file) && PluginVersion(File.ReadAllText(file)) >= PluginVersion(content)) return;
        File.WriteAllText(file, content);
        Log.Write("Plugin aktualisiert: " + PluginVersion(content));
    }

    static Version PluginVersion(string content)
    {
        var match = Regex.Match(content, @"@version\s+(\d+\.\d+\.\d+)");
        return match.Success ? Version.Parse(match.Groups[1].Value) : new Version(0, 0, 0);
    }
}

/// Stille Updates aus den GitHub-Releases.
static class Updater
{
    const string Repo = "DerAgent100/vrchat-discord-bridge";
    const string Asset = "VRChatBridge-Setup.exe";

    public static Version Current
    {
        get
        {
            var v = typeof(Updater).Assembly.GetName().Version;
            return new Version(v.Major, v.Minor, v.Build);
        }
    }

    public static async Task Run(Action quit)
    {
        // Nur die installierte Kopie aktualisiert sich, nicht selbst gebaute Entwicklerstände.
        if (!Installer.IsInstalled) return;
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VRChatBridge");
        while (true)
        {
            try
            {
                var release = await http.GetFromJsonAsync<JsonElement>($"https://api.github.com/repos/{Repo}/releases/latest");
                string tag = release.GetProperty("tag_name").GetString();
                if (Version.TryParse(tag.TrimStart('v'), out var latest) && latest > Current)
                {
                    var file = await Download(http, tag);
                    // Nicht mitten in einer VRChat-Runde neu starten.
                    while (Process.GetProcessesByName("VRChat").Length > 0) await Task.Delay(TimeSpan.FromMinutes(1));
                    Log.Write("Update auf " + tag + " wird installiert");
                    Process.Start(new ProcessStartInfo(file, "--install") { UseShellExecute = true });
                    quit();
                    return;
                }
            }
            catch (Exception e) { Log.Write("Update-Prüfung: " + e.Message); }
            await Task.Delay(TimeSpan.FromHours(6));
        }
    }

    static async Task<string> Download(HttpClient http, string tag)
    {
        string url = $"https://github.com/{Repo}/releases/download/{tag}/{Asset}";
        string expected = (await http.GetStringAsync(url + ".sha256")).Split(' ')[0].Trim();
        var bytes = await http.GetByteArrayAsync(url);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Prüfsumme stimmt nicht, Update verworfen");
        var file = Path.Combine(Path.GetTempPath(), Asset);
        await File.WriteAllBytesAsync(file, bytes);
        return file;
    }
}
