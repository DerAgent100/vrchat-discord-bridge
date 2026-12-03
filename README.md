# VRChat Discord Bridge

Discord (mit BetterDiscord) aus VRChat über das Avatar-Menü steuern.

```
VRChat  <-- OSC / OSCQuery -->  Brücke (Tray)  <-- WebSocket -->  Plugin in Discord
```

## Funktionen

- Mute und Deafen, mit Rückmeldung ins Avatar-Menü
- Auflegen
- 8 Favoriten-Voice-Channels
- Eingehende Anrufe annehmen oder ablehnen
- Push-to-Talk (Mikro offen, solange der Parameter an ist), Kamera an/aus, Bildschirmübertragung beenden
- Frei zuordenbare Parameter (Name, Typ, Wert, Aktion)
- Fenster mit Parametern, Status, Favoriten, Protokoll und Optionen
- Favoriten und Einblendungen werden zwischen Fenster und Plugin abgeglichen
- Keine festen OSC-Ports: VRChat und Brücke finden sich über OSCQuery
- Sendet VRChat nichts an die Brücke, fragt sie die Werte selbst bei VRChat ab (sehr kurzes Antippen kann dann verloren gehen)

## Voraussetzungen

- Windows, BetterDiscord, VRChat auf demselben PC
- .NET 10 SDK zum Bauen

## Installation

1. `VRChatBridge.plugin.js` aus dem [neuesten Release](https://github.com/DerAgent100/vrchat-discord-bridge/releases/latest)
   in den BetterDiscord-Plugin-Ordner legen und einschalten.
2. In der Meldung **Download-Seite öffnen** wählen, `VRChatBridge-Setup.exe` herunterladen und einmal
   doppelklicken. Die Datei ist nicht signiert, Windows kann warnen.
3. Danach liegt **VRChat Bridge** auf dem Desktop, ein Doppelklick öffnet das Fenster.

**Deinstallieren:** Windows → Installierte Apps → *VRChat Discord Bridge*, oder im Tray-Menü **Deinstallieren**.
Entfernt Programm, Autostart, Verknüpfung und Plugin; Einstellungen nur auf Wunsch.

**Automatische Updates:** Die installierte Brücke (`%LOCALAPPDATA%\Programs\VRChatBridge`) prüft beim Start und
alle 5 Minuten das neueste GitHub-Release und installiert es **ohne Nachfrage**, samt Plugin-Datei.
Bei jedem Start ersetzt sie außerdem ein veraltetes Plugin durch ihre Version.
Das geschieht sofort, auch während VRChat läuft; die Brücke ist dabei wenige Sekunden weg. Die Prüfsumme schützt vor beschädigten Downloads,
nicht vor einem übernommenen GitHub-Konto.

### Neues Release veröffentlichen

Versionsnummer in `bridge/VRChatBridge.csproj` und `@version` im Plugin erhöhen, committen, dann:

```powershell
git tag v1.2.1; git push; git push --tags
```

## Selbst bauen und starten

```powershell
dotnet publish bridge -c Release -o publish
```

```powershell
Start-Process .\publish\VRChatBridge.exe
```

```powershell
Copy-Item .\plugin\VRChatBridge.plugin.js "$env:APPDATA\BetterDiscord\plugins\"
```

Danach:

1. In Discord unter BetterDiscord → Plugins **VRChatBridge** einschalten.
2. In VRChat im Aktionsmenü **Options → OSC → Enabled** einschalten.
3. Rechtsklick auf einen Voice-Channel → **VRChat-Favorit** → Platz wählen.
4. Avatar einrichten: [Anleitung](docs/avatar-anleitung.md).

Die Brücke trägt sich beim ersten Start in den Windows-Autostart ein (im Tray-Menü abschaltbar).
Wird der Ordner verschoben, Autostart einmal aus- und wieder einschalten.

## Fenster

Doppelklick auf das Tray-Symbol (oder „Fenster öffnen“). Änderungen an Parametern gelten nach **Übernehmen**.
Die Brücke speichert alles in `%LOCALAPPDATA%\VRChatDiscordBridge\einstellungen.json`.
Ist die Brücke aus, lassen sich Favoriten im Plugin nicht ändern.

## Tray-Symbol

| Farbe | Bedeutung |
|---|---|
| Türkis | Discord und VRChat verbunden |
| Gelb | Discord verbunden, VRChat nicht gefunden |
| Rot | Plugin nicht verbunden oder Fehler |

## Sicherheit und Netzwerk

- OSC, OSCQuery (HTTP) und WebSocket hören nur auf `127.0.0.1`.
- Der WebSocket verlangt ein bei jedem Start neu erzeugtes Token.
- Die Anmeldung per mDNS (UDP 5353) kann im Heimnetz als Name sichtbar sein.
- Protokoll: `%LOCALAPPDATA%\VRChatDiscordBridge\protokoll.log`

## Hinweis

BetterDiscord verstößt gegen die Nutzungsbedingungen von Discord. Benutzung auf eigenes Risiko.
Das Plugin nutzt undokumentierte Discord-Funktionen, die nach Updates ausfallen können.
