# Veranstaltungskalender – Anleitung

## Installation
1. `Veranstaltungskalender.exe` an einen festen Ort kopieren, z. B. `C:\Programme\Veranstaltungskalender\` oder in den Ordner „Dokumente“.
2. Doppelklick zum Starten. Eine Installation ist nicht nötig, .NET muss nicht installiert sein.
3. Beim ersten Start zeigt Windows evtl. „Der Computer wurde durch Windows geschützt“ (das Programm ist nicht signiert):
   **Weitere Informationen → Trotzdem ausführen**.
4. Empfehlung: Rechtsklick auf das Symbol in der Taskleiste → **An Taskleiste anheften**.

Voraussetzung für Google Drive: **Google Drive für Desktop** ist installiert und angemeldet (Laufwerk `G:\Meine Ablage`).
Die App findet den Ordner beim ersten Start automatisch und legt dort `Veranstaltungskalender` an.

## Bedienung

| Was | Wie |
|---|---|
| **Veranstaltung per Link** | Link aus dem Browser (Adresszeile oder Link auf der Seite) ins Fenster ziehen. Oder auf das Taskleisten-Symbol ziehen, kurz warten, bis das Fenster aufgeht, dann loslassen. Alternativ Link kopieren und **Strg+V** drücken. |
| **Veranstaltungsort anlegen** | Links „Veranstaltungsort hinzufügen“ → Adresse der Programm-/Spielplanseite eingeben → **Prüfen** zeigt die erkannten Termine → Speichern. |
| **Eigener Termin** | Button **+ Termin**, **Strg+N**, Doppelklick auf einen Tag oder das „+“ in der Tagesecke. |
| **Termin ändern / löschen** | Auf den Termin klicken. |
| **Ein- / ausblenden** | Häkchen links vor dem Kalender bzw. Ort. |
| **Ort bearbeiten / entfernen** | „⋯“ neben dem Ort oder Rechtsklick. |
| **Ansicht** | „Monat“ oder „Liste“ (kommende Termine). Monate wechseln: Pfeile oder **Bild↑ / Bild↓**. |
| **Suchen** | Suchfeld oben (**Strg+F**). |
| **Orte jetzt abrufen** | **Aktualisieren** (**F5**). Sonst automatisch alle 6 Stunden (einstellbar). |
| **Export** | Einstellungen → „Als Kalenderdatei (.ics) speichern“ (für Outlook, Google Kalender, Handy). |

Auch `.ics`-Kalenderdateien und `.url`-Verknüpfungen kann man ins Fenster oder auf die `.exe` ziehen.

## Mehrere Nutzer
1. Alle installieren Google Drive für Desktop.
2. Eine Person gibt den Ordner **Veranstaltungskalender** auf drive.google.com frei (Rolle „Bearbeiter“).
3. Die anderen: „Für mich freigegeben“ → Rechtsklick auf den Ordner → **Verknüpfung zu Google Drive hinzufügen** → „Meine Ablage“.
4. In der App: ⚙ Einstellungen → **Ordner wählen …** → `G:\Meine Ablage\Veranstaltungskalender` → Namen eintragen → Speichern.

Jeder PC schreibt nur seine eigene Datei (`nutzer\Name@PC.json`). Die App führt alle Dateien zusammen,
deshalb gibt es keine Konflikte beim gleichzeitigen Speichern. Bei Änderungen am selben Termin gilt die neueste.
Änderungen der anderen erscheinen nach etwa 20–60 Sekunden, je nachdem, wie schnell Google Drive synchronisiert.
Unten rechts steht, wer den Kalender mitbenutzt.

## Wie Termine erkannt werden
Die App liest in dieser Reihenfolge:
1. Kalender-Feeds (`.ics` / `webcal://`)
2. strukturierte Veranstaltungsdaten (schema.org), die viele Ticket- und Veranstalterseiten mitliefern
3. die Programmliste (Datum und Titel je Eintrag)
4. als Rückfallebene Unterseiten bzw. der Seitentext (deutsche und englische Datumsformate, „Einlass“ vs. „Beginn“)

Wird kein Datum gefunden, öffnet sich das Termin-Fenster vorausgefüllt zum Ergänzen.

**Grenzen:** Seiten, die ihre Termine erst per JavaScript nachladen, oder Seiten hinter Login/Captcha kann die App nicht lesen.
Dann hilft oft ein Kalender-Link (.ics) des Veranstalters oder die direkte Unterseite des Programms.

## Daten & Speicherorte
- Termine: im gewählten Ordner (Standard `G:\Meine Ablage\Veranstaltungskalender\nutzer\`)
- Lokale Einstellungen: `%APPDATA%\Veranstaltungskalender\einstellungen.json`
- Ist Google Drive beim Start nicht erreichbar, speichert die App vorübergehend lokal und zeigt unten ein ⚠.

## Selbst bauen (optional)
```
dotnet publish src/Kalender.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```
