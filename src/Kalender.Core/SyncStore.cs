using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Kalender.Core;

/// <summary>
/// Datenhaltung im gemeinsamen (Google-Drive-)Ordner.
/// Jedes Gerät schreibt ausschließlich seine eigene Datei "nutzer/&lt;Name&gt;@&lt;PC&gt;.json".
/// Beim Lesen werden alle Dateien zusammengeführt; je Datensatz gewinnt die neueste Änderung.
/// So entstehen keine Schreibkonflikte, auch wenn mehrere Personen gleichzeitig arbeiten.
/// </summary>
public sealed class SyncStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Folder { get; private set; } = "";
    public string UserName { get; private set; } = "";
    public string Device { get; private set; } = "";
    public string UsersFolder => Path.Combine(Folder, "nutzer");
    public string OwnFilePath => Path.Combine(UsersFolder, SafeName(UserName) + "@" + SafeName(Device) + ".json");

    /// <summary>Eigene Datensätze (alles, was dieses Gerät angelegt oder geändert hat).</summary>
    readonly Dictionary<Guid, CalendarEvent> _ownEvents = new();
    readonly Dictionary<Guid, Venue> _ownVenues = new();

    /// <summary>Zusammengeführter Stand aller Nutzer (inkl. Löschmarkierungen).</summary>
    readonly Dictionary<Guid, CalendarEvent> _events = new();
    readonly Dictionary<Guid, Venue> _venues = new();

    readonly Dictionary<string, DateTime> _fileStamps = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<CalendarEvent> Events => _events.Values.Where(e => !e.Deleted);
    public IEnumerable<Venue> Venues => _venues.Values.Where(v => !v.Deleted).OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase);
    public IReadOnlyList<string> Participants { get; private set; } = Array.Empty<string>();
    public string? LastError { get; private set; }

    public event Action? Changed;

    public static string SafeName(string s)
    {
        var r = Regex.Replace(s.Trim(), @"[^\p{L}\p{N}_\-. ]", "_");
        return string.IsNullOrWhiteSpace(r) ? "Nutzer" : r;
    }

    /// <summary>Öffnet einen Datenordner. Wirft eine Ausnahme, wenn der Ordner nicht beschreibbar ist.</summary>
    public void Open(string folder, string userName, string device)
    {
        Folder = folder;
        UserName = string.IsNullOrWhiteSpace(userName) ? Environment.UserName : userName.Trim();
        Device = string.IsNullOrWhiteSpace(device) ? Environment.MachineName : device.Trim();
        Directory.CreateDirectory(UsersFolder);
        _ownEvents.Clear(); _ownVenues.Clear(); _events.Clear(); _venues.Clear(); _fileStamps.Clear();

        if (File.Exists(OwnFilePath))
        {
            var own = ReadFile(OwnFilePath);
            if (own != null)
            {
                foreach (var e in own.Events) _ownEvents[e.Id] = e;
                foreach (var v in own.Venues) _ownVenues[v.Id] = v;
            }
        }
        Reload(force: true);
    }

    static UserFile? ReadFile(string path)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonSerializer.Deserialize<UserFile>(fs, Json);
            }
            catch (IOException) { Thread.Sleep(150); }
            catch (JsonException) { return null; } // halb synchronisierte Datei: beim nächsten Mal erneut versuchen
            catch (UnauthorizedAccessException) { return null; }
        }
        return null;
    }

    /// <summary>Liest alle Nutzerdateien neu ein, falls sich etwas geändert hat. Gibt true zurück, wenn neue Daten vorliegen.</summary>
    public bool Reload(bool force = false)
    {
        if (string.IsNullOrEmpty(Folder)) return false;
        string[] files;
        try
        {
            files = Directory.Exists(UsersFolder) ? Directory.GetFiles(UsersFolder, "*.json") : Array.Empty<string>();
            LastError = null;
        }
        catch (Exception ex) { LastError = ex.Message; return false; }

        bool changed = force;
        var stamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            try { stamps[f] = File.GetLastWriteTimeUtc(f); } catch { }
        }
        if (!changed)
        {
            changed = stamps.Count != _fileStamps.Count || stamps.Any(kv => !_fileStamps.TryGetValue(kv.Key, out var old) || old != kv.Value);
        }
        if (!changed) return false;

        var mergedEvents = new Dictionary<Guid, CalendarEvent>();
        var mergedVenues = new Dictionary<Guid, Venue>();
        var people = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);

        void MergeEvent(CalendarEvent e) { if (!mergedEvents.TryGetValue(e.Id, out var x) || e.Modified > x.Modified) mergedEvents[e.Id] = e; }
        void MergeVenue(Venue v) { if (!mergedVenues.TryGetValue(v.Id, out var x) || v.Modified > x.Modified) mergedVenues[v.Id] = v; }

        foreach (var f in files)
        {
            if (string.Equals(Path.GetFullPath(f), Path.GetFullPath(OwnFilePath), StringComparison.OrdinalIgnoreCase)) continue;
            var uf = ReadFile(f);
            if (uf == null) { stamps.Remove(f); continue; } // später erneut lesen
            if (!string.IsNullOrWhiteSpace(uf.User)) people.Add(uf.User);
            foreach (var e in uf.Events) MergeEvent(e);
            foreach (var v in uf.Venues) MergeVenue(v);
        }
        people.Add(UserName);
        foreach (var e in _ownEvents.Values) MergeEvent(e);
        foreach (var v in _ownVenues.Values) MergeVenue(v);

        _events.Clear(); foreach (var kv in mergedEvents) _events[kv.Key] = kv.Value;
        _venues.Clear(); foreach (var kv in mergedVenues) _venues[kv.Key] = kv.Value;
        _fileStamps.Clear(); foreach (var kv in stamps) _fileStamps[kv.Key] = kv.Value;
        Participants = people.ToList();
        return true;
    }

    public void Save()
    {
        var uf = new UserFile
        {
            User = UserName,
            Device = Device,
            Saved = DateTime.UtcNow,
            Events = _ownEvents.Values.OrderBy(e => e.Start).ToList(),
            Venues = _ownVenues.Values.OrderBy(v => v.Name).ToList(),
        };
        Directory.CreateDirectory(UsersFolder);
        var tmp = OwnFilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(uf, Json));
        File.Move(tmp, OwnFilePath, overwrite: true);
        try { _fileStamps[OwnFilePath] = File.GetLastWriteTimeUtc(OwnFilePath); } catch { }
    }

    // ------------------------------------------------------------------ Änderungen

    void Touch(SyncRecord r)
    {
        var now = DateTime.UtcNow;
        // Monotonie sicherstellen, falls die Uhr eines anderen Geräts vorgeht
        if (r.Modified >= now) now = r.Modified.AddMilliseconds(1);
        r.Modified = now;
        r.ModifiedBy = UserName;
        r.CreatedBy ??= UserName;
    }

    public CalendarEvent? GetEvent(Guid id) => _events.TryGetValue(id, out var e) ? e : null;
    public Venue? GetVenue(Guid id) => _venues.TryGetValue(id, out var v) && !v.Deleted ? v : null;

    public void PutEvent(CalendarEvent e, bool notify = true)
    {
        var copy = e.Clone();
        if (_events.TryGetValue(e.Id, out var old)) copy.Modified = old.Modified > copy.Modified ? old.Modified : copy.Modified;
        Touch(copy);
        _ownEvents[copy.Id] = copy;
        _events[copy.Id] = copy;
        if (notify) Changed?.Invoke();
    }

    public void DeleteEvent(Guid id)
    {
        if (!_events.TryGetValue(id, out var e)) return;
        var copy = e.Clone();
        copy.Deleted = true;
        Touch(copy);
        _ownEvents[id] = copy;
        _events[id] = copy;
        Changed?.Invoke();
    }

    public void RestoreEvent(Guid id)
    {
        if (!_events.TryGetValue(id, out var e)) return;
        var copy = e.Clone();
        copy.Deleted = false;
        Touch(copy);
        _ownEvents[id] = copy;
        _events[id] = copy;
        Changed?.Invoke();
    }

    public void PutVenue(Venue v)
    {
        var copy = v.Clone();
        if (_venues.TryGetValue(v.Id, out var old)) copy.Modified = old.Modified > copy.Modified ? old.Modified : copy.Modified;
        Touch(copy);
        _ownVenues[copy.Id] = copy;
        _venues[copy.Id] = copy;
        Changed?.Invoke();
    }

    public void DeleteVenue(Guid id, bool deleteEvents)
    {
        if (!_venues.TryGetValue(id, out var v)) return;
        var copy = v.Clone();
        copy.Deleted = true;
        Touch(copy);
        _ownVenues[id] = copy;
        _venues[id] = copy;
        if (deleteEvents)
        {
            foreach (var e in _events.Values.Where(e => e.VenueId == id && !e.Deleted && !e.UserModified).ToList())
            {
                var ec = e.Clone(); ec.Deleted = true; Touch(ec);
                _ownEvents[ec.Id] = ec; _events[ec.Id] = ec;
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Sucht einen bereits vorhandenen Termin (gleicher Link oder gleicher Titel am selben Tag).</summary>
    public CalendarEvent? FindDuplicate(string? title, DateTime start, string? url)
    {
        var key = EventKeys.For(title, start);
        return Events.FirstOrDefault(e =>
            (e.Start.Date == start.Date && url != null && HtmlEventExtractor.SameUrl(e.Url, url)) ||
            EventKeys.For(e.Title, e.Start) == key);
    }

    public static CalendarEvent FromExtracted(ExtractedEvent x, EventSource source)
    {
        var start = x.Start ?? DateTime.Today;
        return new CalendarEvent
        {
            Title = string.IsNullOrWhiteSpace(x.Title) ? "Veranstaltung" : x.Title.Trim(),
            Start = x.HasTime ? start : start.Date,
            AllDay = !x.HasTime,
            End = x.End,
            Location = x.Location,
            Url = x.Url,
            Notes = x.Description,
            Source = source,
        };
    }

    /// <summary>Überträgt das Ergebnis eines Orts-Scans in den Kalender.</summary>
    public (int added, int updated, int removed) ApplyVenueScan(Venue venue, IReadOnlyList<ExtractedEvent> found, DateTime? reference = null)
    {
        var today = reference ?? DateTime.Today;
        int added = 0, updated = 0, removed = 0;
        var seen = new HashSet<Guid>();
        foreach (var x in found)
        {
            if (x.Start == null) continue;
            var id = EventKeys.VenueEventId(venue.Id, x.Title, x.Start.Value);
            seen.Add(id);
            var fresh = FromExtracted(x, EventSource.Venue);
            fresh.Id = id;
            fresh.VenueId = venue.Id;
            fresh.Location ??= venue.Name;

            if (_events.TryGetValue(id, out var existing))
            {
                if (existing.Deleted || existing.UserModified) continue; // vom Nutzer gelöscht oder bearbeitet
                if (existing.Title == fresh.Title && existing.Start == fresh.Start && existing.End == fresh.End &&
                    existing.AllDay == fresh.AllDay && existing.Url == fresh.Url && existing.Location == fresh.Location) continue;
                fresh.CreatedBy = existing.CreatedBy;
                fresh.Modified = existing.Modified;
                fresh.Notes = existing.Notes ?? fresh.Notes;
                PutEvent(fresh, notify: false);
                updated++;
                continue;
            }
            // Gleicher Termin schon von Hand oder per Link eingetragen?
            if (FindDuplicate(fresh.Title, fresh.Start, fresh.Url) != null) continue;
            PutEvent(fresh, notify: false);
            added++;
        }

        // Termine, die nicht mehr auf der Seite stehen, entfernen (nur zukünftige, unveränderte)
        if (found.Count > 0)
        {
            foreach (var e in Events.Where(e => e.VenueId == venue.Id && e.Start.Date >= today && !e.UserModified && !seen.Contains(e.Id)).ToList())
            {
                var c = e.Clone(); c.Deleted = true; Touch(c);
                _ownEvents[c.Id] = c; _events[c.Id] = c;
                removed++;
            }
        }
        Changed?.Invoke();
        return (added, updated, removed);
    }

    /// <summary>Löschmarkierungen, die älter als 180 Tage sind, aus der eigenen Datei entfernen.</summary>
    public void Compact()
    {
        var limit = DateTime.UtcNow.AddDays(-180);
        foreach (var id in _ownEvents.Where(kv => kv.Value.Deleted && kv.Value.Modified < limit).Select(kv => kv.Key).ToList())
            _ownEvents.Remove(id);
    }
}
