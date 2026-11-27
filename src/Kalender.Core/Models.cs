using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Kalender.Core;

public enum EventSource { Manual, Link, Venue }

/// <summary>Basis für alles, was zwischen Nutzern synchronisiert wird.</summary>
public abstract class SyncRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Zeitpunkt der letzten Änderung (UTC). Neueste Version gewinnt.</summary>
    public DateTime Modified { get; set; } = DateTime.UtcNow;
    public string? ModifiedBy { get; set; }
    public string? CreatedBy { get; set; }
    /// <summary>Gelöscht-Markierung (Tombstone), damit Löschungen synchronisiert werden.</summary>
    public bool Deleted { get; set; }
}

public sealed class CalendarEvent : SyncRecord
{
    public string Title { get; set; } = "";
    /// <summary>Lokale Startzeit (bei ganztägig: 00:00).</summary>
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }
    public bool AllDay { get; set; }
    public string? Location { get; set; }
    public string? Url { get; set; }
    public string? Notes { get; set; }
    public EventSource Source { get; set; }
    public Guid? VenueId { get; set; }
    /// <summary>Von Hand bearbeitet: wird bei Aktualisierung des Veranstaltungsorts nicht überschrieben.</summary>
    public bool UserModified { get; set; }

    public CalendarEvent Clone() => (CalendarEvent)MemberwiseClone();

    [JsonIgnore]
    public DateTime EffectiveEnd => End is { } e && e > Start ? e : (AllDay ? Start.Date.AddDays(1).AddTicks(-1) : Start);
}

public sealed class Venue : SyncRecord
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Color { get; set; } = "#2563EB";
    public bool Enabled { get; set; } = true;
    public DateTime? LastScan { get; set; }
    public string? LastStatus { get; set; }
    public int LastCount { get; set; }

    public Venue Clone() => (Venue)MemberwiseClone();
}

/// <summary>Inhalt einer Nutzer-/Geräte-Datei im gemeinsamen Ordner.</summary>
public sealed class UserFile
{
    public int Version { get; set; } = 1;
    public string User { get; set; } = "";
    public string Device { get; set; } = "";
    public DateTime Saved { get; set; }
    public List<CalendarEvent> Events { get; set; } = new();
    public List<Venue> Venues { get; set; } = new();
}

/// <summary>Ergebnis der Auswertung einer Webseite / eines Feeds.</summary>
public sealed class ExtractedEvent
{
    public string Title { get; set; } = "";
    public DateTime? Start { get; set; }
    public bool HasTime { get; set; }
    public DateTime? End { get; set; }
    public string? Location { get; set; }
    public string? Url { get; set; }
    public string? Description { get; set; }
    /// <summary>Wie die Daten gefunden wurden (für Diagnose).</summary>
    public string Method { get; set; } = "";

    public override string ToString() => $"{Start:yyyy-MM-dd HH:mm} {Title} [{Method}]";
}

public static class EventKeys
{
    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var sb = new StringBuilder();
        foreach (var c in title.ToLowerInvariant())
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        var s = sb.ToString();
        return s.Length > 40 ? s[..40] : s;
    }

    public static string For(string? title, DateTime start) => NormalizeTitle(title) + "|" + start.ToString("yyyy-MM-dd");

    /// <summary>Stabile ID aus einem Text – damit mehrere Nutzer, die denselben Ort scannen, dieselbe ID erzeugen.</summary>
    public static Guid StableGuid(string text)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(text));
        return new Guid(hash);
    }

    public static Guid VenueEventId(Guid venueId, string? title, DateTime start) =>
        StableGuid("venue:" + venueId.ToString("N") + ":" + For(title, start));
}
