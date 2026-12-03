// Erzeugt das Discord-Menü und die Parameter für die VRChat Discord Bridge.
// Datei nach Assets/Editor/ legen, dann in Unity: Tools > VRChat Bridge > Menü erzeugen
#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

public static class VRChatBridgeMenu
{
    // Müssen zum Tab "Parameter" im Fenster der Brücke passen.
    const string Mute = "DCMUTE";
    const string Deafen = "DiscordDeafen";
    const string Voice = "DCVC";      // 1-8 = Favoriten, 9 = Auflegen
    const string Call = "DC/Call";    // 1 = annehmen, 2 = ablehnen
    const int Hangup = 9;

    const string Folder = "Assets/VRChatBridge";

    [MenuItem("Tools/VRChat Bridge/Menü erzeugen")]
    static void Create()
    {
        if (AssetDatabase.IsValidFolder(Folder) &&
            !EditorUtility.DisplayDialog("VRChat Bridge", Folder + " existiert schon. Überschreiben?", "Überschreiben", "Abbrechen"))
            return;
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "VRChatBridge");

        var audio = Menu("DC_Audio", Toggle("Mute", Mute), Toggle("Deafen", Deafen));

        var more = Menu("DC_Weitere", Button("Platz 7", Voice, 7), Button("Platz 8", Voice, 8));
        var channels = new List<Control> { Button("Auflegen", Voice, Hangup) };
        for (int i = 1; i <= 6; i++) channels.Add(Button("Platz " + i, Voice, i));
        channels.Add(Sub("Weitere", more));

        var call = Menu("DC_Anruf", Button("Annehmen", Call, 1), Button("Ablehnen", Call, 2));

        var discord = Menu("DC_Discord",
            Sub("Audio", audio), Sub("Channels", Menu("DC_Channels", channels.ToArray())), Sub("Anruf", call));
        // Hauptmenü mit einem Eintrag "Discord", damit es sich sauber ans Avatar-Menü anhängt.
        var root = Menu("DC_Menu", Sub("Discord", discord));

        var parameters = ScriptableObject.CreateInstance<VRCExpressionParameters>();
        parameters.parameters = new[]
        {
            Parameter(Mute, VRCExpressionParameters.ValueType.Bool),
            Parameter(Deafen, VRCExpressionParameters.ValueType.Bool),
            Parameter(Voice, VRCExpressionParameters.ValueType.Int),
            Parameter(Call, VRCExpressionParameters.ValueType.Int)
        };
        AssetDatabase.CreateAsset(parameters, Folder + "/DC_Parameters.asset");

        AssetDatabase.SaveAssets();
        Selection.activeObject = root;
        EditorGUIUtility.PingObject(root);
        Debug.Log("VRChat Bridge: Menü und Parameter liegen in " + Folder);
    }

    static VRCExpressionsMenu Menu(string file, params Control[] controls)
    {
        var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
        menu.controls = new List<Control>(controls);
        AssetDatabase.CreateAsset(menu, Folder + "/" + file + ".asset");
        EditorUtility.SetDirty(menu);
        return menu;
    }

    static Control Toggle(string name, string parameter) => Make(name, Control.ControlType.Toggle, parameter, 1);

    static Control Button(string name, string parameter, int value) => Make(name, Control.ControlType.Button, parameter, value);

    static Control Make(string name, Control.ControlType type, string parameter, int value) => new Control
    {
        name = name,
        type = type,
        parameter = new Control.Parameter { name = parameter },
        value = value
    };

    static Control Sub(string name, VRCExpressionsMenu menu) => new Control
    {
        name = name,
        type = Control.ControlType.SubMenu,
        subMenu = menu
    };

    // Nicht netzwerk-synchronisiert: wird nur lokal gebraucht und kostet keinen Sync-Speicher.
    static VRCExpressionParameters.Parameter Parameter(string name, VRCExpressionParameters.ValueType type) =>
        new VRCExpressionParameters.Parameter
        {
            name = name,
            valueType = type,
            defaultValue = 0,
            saved = false,
            networkSynced = false
        };
}
#endif
