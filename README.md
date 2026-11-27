# Veranstaltungskalender

Windows-App, die Veranstaltungen sammelt: von Programmseiten festgelegter Veranstaltungsorte,
per Drag & Drop übergebener Links und eigenen Einträgen. Mehrere Nutzer synchronisieren über einen
gemeinsamen Google-Drive-Ordner.

**Download:** [Veranstaltungskalender.zip](download/Veranstaltungskalender.zip) öffnen → rechts oben **Download raw file** (Pfeil-Symbol).
Direkter Link: https://github.com/lrhrms/Concert_calender/raw/main/download/Veranstaltungskalender.zip
ZIP entpacken (Rechtsklick → „Alle extrahieren“) und `Veranstaltungskalender.exe` starten.

Bedienung und Einrichtung: siehe [ANLEITUNG.md](ANLEITUNG.md).

![Screenshot](screenshot.png)

## Aufbau
- `src/Kalender.Core` – Erkennung (schema.org, iCal, Textanalyse), Orts-Scanner, Synchronisation
- `src/Kalender.App` – Oberfläche (Avalonia, .NET 8)
- `tests/Kalender.Tests` – Tests (`dotnet test tests/Kalender.Tests`)
