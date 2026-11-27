# Veranstaltungskalender

Windows-App, die Veranstaltungen sammelt: von Programmseiten festgelegter Veranstaltungsorte,
per Drag & Drop übergebener Links und eigenen Einträgen. Mehrere Nutzer synchronisieren über einen
gemeinsamen Google-Drive-Ordner.

**Download:** [Veranstaltungskalender.exe](download/Veranstaltungskalender.exe) öffnen → rechts oben auf **Download raw file** (Pfeil-Symbol) klicken.
Direkter Link: https://github.com/lrhrms/Concert_calender/raw/main/download/Veranstaltungskalender.exe

Bedienung und Einrichtung: siehe [ANLEITUNG.md](ANLEITUNG.md).

![Screenshot](screenshot.png)

## Aufbau
- `src/Kalender.Core` – Erkennung (schema.org, iCal, Textanalyse), Orts-Scanner, Synchronisation
- `src/Kalender.App` – Oberfläche (Avalonia, .NET 8)
- `tests/Kalender.Tests` – Tests (`dotnet test tests/Kalender.Tests`)
