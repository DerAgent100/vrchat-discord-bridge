using System.Text.Json;

namespace VRChatBridge;

/// Ein Avatar-Parameter (ohne "/avatar/parameters/") und die Aktion, die er auslöst.
public sealed record Mapping(string Name, string Type, int Value, string Action)
{
    public const string Prefix = "/avatar/parameters/";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Address => Prefix + Name;
}

/// Wird von der Brücke verwaltet. Änderungen nur auf dem UI-Thread; Listen werden ersetzt, nie verändert.
public sealed class Settings
{
    public static readonly (string Id, string Label)[] Actions = new[]
    {
        ("mute", "Mute (an/aus)"),
        ("deafen", "Deafen (an/aus)"),
        ("ptt", "Push-to-Talk (halten)"),
        ("camera", "Kamera (an/aus)"),
        ("streamstop", "Bildschirmübertragung beenden"),
        ("hangup", "Auflegen"),
        ("accept", "Anruf annehmen"),
        ("decline", "Anruf ablehnen")
    }.Concat(Enumerable.Range(1, 8).Select(i => ("fav" + i, "Favorit " + i))).ToArray();

    public List<Mapping> Mappings { get; set; } = Defaults();
    public Dictionary<string, string> Favorites { get; set; } = new();
    public bool Toasts { get; set; } = true;
    /// Favoriten aus dem alten Plugin wurden schon übernommen.
    public bool Imported { get; set; }

    static string File => Path.Combine(Path.GetDirectoryName(Log.File), "einstellungen.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// Dieselben Namen wie im Unity-Skript (unity/Editor/VRChatBridgeMenu.cs).
    public static List<Mapping> Defaults()
    {
        var list = new List<Mapping>
        {
            new("DCMUTE", "Bool", 1, "mute"),
            new("DiscordDeafen", "Bool", 1, "deafen"),
            new("DCVC", "Int", 9, "hangup")
        };
        for (int i = 1; i <= 8; i++) list.Add(new("DCVC", "Int", i, "fav" + i));
        list.Add(new("DC/Call", "Int", 1, "accept"));
        list.Add(new("DC/Call", "Int", 2, "decline"));
        return list;
    }

    /// Standard bis Version 1.2.4.
    static IEnumerable<Mapping> OldDefaults() => new Mapping[]
        {
            new("DC/Mute", "Bool", 1, "mute"),
            new("DC/Deafen", "Bool", 1, "deafen"),
            new("DC/Hangup", "Bool", 1, "hangup")
        }
        .Concat(Enumerable.Range(1, 8).Select(i => new Mapping("DC/Fav", "Int", i, "fav" + i)))
        .Append(new("DC/Call", "Int", 1, "accept"))
        .Append(new("DC/Call", "Int", 2, "decline"));

    /// Liefert null, wenn die Liste gültig ist, sonst die Fehlermeldung.
    public static string Check(IReadOnlyList<Mapping> mappings)
    {
        foreach (var m in mappings)
        {
            if (string.IsNullOrEmpty(m.Name)) return "Jede Zeile braucht einen Parameternamen.";
            if (m.Name.StartsWith('/') || m.Name.EndsWith('/') || m.Name.Any(c => char.IsWhiteSpace(c) || "#*,?[]{}".Contains(c)))
                return $"Ungültiger Name: {m.Name} (keine Leerzeichen, Sonderzeichen oder / am Rand)";
            if (m.Type is not ("Bool" or "Int")) return $"{m.Name}: Typ muss Bool oder Int sein.";
            if (m.Type == "Int" && m.Value is < 0 or > 255) return $"{m.Name}: Wert muss zwischen 0 und 255 liegen.";
            if (!Actions.Any(a => a.Id == m.Action)) return $"{m.Name}: Aktion fehlt.";
        }
        if (mappings.GroupBy(m => m.Name).Any(g => g.Select(m => m.Type).Distinct().Count() > 1))
            return "Derselbe Parameter kann nicht Bool und Int zugleich sein.";
        if (mappings.GroupBy(m => (m.Name, m.Type == "Int" ? m.Value : 1)).Any(g => g.Count() > 1))
            return "Zwei Zeilen haben denselben Parameter und Wert.";
        return null;
    }

    public static Settings Load()
    {
        try
        {
            if (!System.IO.File.Exists(File)) return new Settings();
            var loaded = JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File));
            if (loaded?.Mappings == null || loaded.Favorites == null || Check(loaded.Mappings) != null)
                throw new InvalidDataException("Inhalt ungültig");
            // Nie angepasste alte Standardwerte umstellen, eigene Zuordnungen bleiben.
            if (loaded.Mappings.SequenceEqual(OldDefaults()))
            {
                loaded.Mappings = Defaults();
                loaded.Save();
                Log.Write("Parameter auf den neuen Standard umgestellt");
            }
            return loaded;
        }
        catch (Exception e)
        {
            Log.Write("Einstellungen nicht lesbar, Standard wird genutzt: " + e.Message);
            try { System.IO.File.Copy(File, File + ".defekt", true); } catch (IOException) { }
            return new Settings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File));
            System.IO.File.WriteAllText(File + ".neu", JsonSerializer.Serialize(this, Json));
            System.IO.File.Move(File + ".neu", File, true);
        }
        catch (Exception e) { Log.Write("Einstellungen nicht gespeichert: " + e.Message); }
    }

    public object ForPlugin() => new { type = "settings", version = Updater.Current.ToString(), favorites = Favorites, toasts = Toasts, imported = Imported };
}
