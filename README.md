# Veranstaltungskalender

Windows-App, die Veranstaltungen sammelt: von Programmseiten festgelegter Veranstaltungsorte,
per Drag & Drop übergebener Links und eigenen Einträgen. Mehrere Nutzer synchronisieren über einen
gemeinsamen Google-Drive-Ordner.

**Download:** unter [Releases](../../releases) die Datei `Veranstaltungskalender.exe` herunterladen.

Bedienung und Einrichtung: siehe [ANLEITUNG.md](ANLEITUNG.md).

![Screenshot](screenshot.png)

## Aufbau
- `src/Kalender.Core` – Erkennung (schema.org, iCal, Textanalyse), Orts-Scanner, Synchronisation
- `src/Kalender.App` – Oberfläche (Avalonia, .NET 8)
- `tests/Kalender.Tests` – Tests (`dotnet test tests/Kalender.Tests`)
