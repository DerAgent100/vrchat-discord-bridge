# Avatar einrichten (Unity)

Die Namen unten sind der Standard. Im Fenster der Brücke (Tab **Parameter**) lassen sie sich ändern.

## Zusätzliche Aktionen

Push-to-Talk, Kamera und „Bildschirmübertragung beenden“ sind nicht vorbelegt. Lege dafür im Avatar
einen Bool-Parameter an (z. B. `DC/PTT` als Button, `DC/Camera` als Toggle, `DC/StreamStop` als Button)
und trage ihn im Fenster der Brücke mit der passenden Aktion ein.

## Parameter

In den Expression Parameters anlegen. **Network Synced aus** (nur lokal nötig, kostet dann keinen Sync-Speicher), **Saved aus**.

| Name | Typ | Standard |
|---|---|---|
| `DC/Mute` | Bool | false |
| `DC/Deafen` | Bool | false |
| `DC/Hangup` | Bool | false |
| `DC/Fav` | Int | 0 |
| `DC/Call` | Int | 0 |

Die Schreibweise muss exakt stimmen.

## Menü

Neues Expressions Menu `Discord` mit drei Untermenüs:

| Untermenü | Eintrag | Typ | Parameter | Wert |
|---|---|---|---|---|
| Audio | Mute | Toggle | `DC/Mute` | 1 |
| Audio | Deafen | Toggle | `DC/Deafen` | 1 |
| Channels | Auflegen | Button | `DC/Hangup` | 1 |
| Channels | Platz 1 bis 7 | Button | `DC/Fav` | 1 bis 7 |
| Channels → Weitere | Platz 8 | Button | `DC/Fav` | 8 |
| Anruf | Annehmen | Button | `DC/Call` | 1 |
| Anruf | Ablehnen | Button | `DC/Call` | 2 |

Ein Menü fasst 8 Einträge, deshalb liegt Platz 8 im Untermenü `Weitere`.

## Nach dem Upload

VRChat merkt sich die OSC-Konfiguration je Avatar. Kommen die neuen Parameter nicht an,
im Aktionsmenü **Options → OSC → Reset Config** wählen.
