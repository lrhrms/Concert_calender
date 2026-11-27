using System.Globalization;
using System.Text;

namespace Kalender.Core;

/// <summary>Minimaler iCalendar-Leser/-Schreiber (RFC 5545, ohne Wiederholungsregeln).</summary>
public static class ICal
{
    public static bool LooksLikeICal(string content) =>
        content.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase);

    public static List<ExtractedEvent> Parse(string ics)
    {
        var result = new List<ExtractedEvent>();
        var unfolded = ics.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n ", "").Replace("\n\t", "");
        Dictionary<string, (string value, Dictionary<string, string> pars)>? cur = null;
        foreach (var line in unfolded.Split('\n'))
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase)) { cur = new(StringComparer.OrdinalIgnoreCase); continue; }
            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (cur != null) { var ev = ToEvent(cur); if (ev != null) result.Add(ev); }
                cur = null; continue;
            }
            if (cur == null) continue;
            int colon = FindValueColon(line);
            if (colon <= 0) continue;
            var head = line[..colon];
            var value = line[(colon + 1)..];
            var parts = head.Split(';');
            var pars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in parts.Skip(1))
            {
                var eq = p.IndexOf('=');
                if (eq > 0) pars[p[..eq]] = p[(eq + 1)..].Trim('"');
            }
            cur.TryAdd(parts[0], (value, pars));
        }
        return result;
    }

    static int FindValueColon(string line)
    {
        bool inQuote = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') inQuote = !inQuote;
            else if (line[i] == ':' && !inQuote) return i;
        }
        return -1;
    }

    static ExtractedEvent? ToEvent(Dictionary<string, (string value, Dictionary<string, string> pars)> p)
    {
        if (!p.TryGetValue("DTSTART", out var ds)) return null;
        var start = ParseDate(ds.value, ds.pars, out bool allDay);
        if (start == null) return null;
        DateTime? end = null;
        if (p.TryGetValue("DTEND", out var de))
        {
            end = ParseDate(de.value, de.pars, out _);
            if (allDay && end != null) end = end.Value.AddDays(-1); // DTEND ist bei ganztägigen Terminen exklusiv
            if (end <= start && !allDay) end = null;
        }
        return new ExtractedEvent
        {
            Title = Unescape(Get(p, "SUMMARY")) is { Length: > 0 } t ? t : "(ohne Titel)",
            Start = start,
            HasTime = !allDay,
            End = end,
            Location = NullIfEmpty(Unescape(Get(p, "LOCATION"))),
            Url = NullIfEmpty(Get(p, "URL")),
            Description = NullIfEmpty(Unescape(Get(p, "DESCRIPTION"))),
            Method = "iCal",
        };
    }

    static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    static string Get(Dictionary<string, (string value, Dictionary<string, string> pars)> p, string k) => p.TryGetValue(k, out var v) ? v.value : "";

    static DateTime? ParseDate(string v, Dictionary<string, string> pars, out bool allDay)
    {
        v = v.Trim();
        allDay = v.Length == 8 || (pars.TryGetValue("VALUE", out var t) && t.Equals("DATE", StringComparison.OrdinalIgnoreCase));
        if (allDay && DateTime.TryParseExact(v[..Math.Min(8, v.Length)], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d;
        bool utc = v.EndsWith('Z');
        var core = v.TrimEnd('Z');
        if (!DateTime.TryParseExact(core, new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return null;
        if (utc) return DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
        if (pars.TryGetValue("TZID", out var tzid))
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(tzid);
                var utcTime = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), tz);
                return utcTime.ToLocalTime();
            }
            catch { /* unbekannte Zeitzone: als lokale Zeit behandeln */ }
        }
        return dt;
    }

    static string Unescape(string s) => s.Replace("\\n", "\n").Replace("\\N", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");
    static string Escape(string? s) => (s ?? "").Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\\n").Replace("\n", "\\n");

    public static string Write(IEnumerable<CalendarEvent> events)
    {
        var sb = new StringBuilder();
        void L(string line)
        {
            // Zeilen auf 75 Oktette falten (vereinfachend: Zeichen)
            while (line.Length > 74) { sb.Append(line[..74]).Append("\r\n "); line = line[74..]; }
            sb.Append(line).Append("\r\n");
        }
        L("BEGIN:VCALENDAR");
        L("VERSION:2.0");
        L("PRODID:-//Veranstaltungskalender//DE");
        L("CALSCALE:GREGORIAN");
        foreach (var e in events)
        {
            L("BEGIN:VEVENT");
            L("UID:" + e.Id.ToString("N") + "@veranstaltungskalender");
            L("DTSTAMP:" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'"));
            if (e.AllDay)
            {
                L("DTSTART;VALUE=DATE:" + e.Start.ToString("yyyyMMdd"));
                var endDay = (e.End?.Date ?? e.Start.Date).AddDays(1);
                L("DTEND;VALUE=DATE:" + endDay.ToString("yyyyMMdd"));
            }
            else
            {
                L("DTSTART:" + e.Start.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'"));
                var end = e.End is { } en && en > e.Start ? en : e.Start.AddHours(2);
                L("DTEND:" + end.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'"));
            }
            L("SUMMARY:" + Escape(e.Title));
            if (!string.IsNullOrWhiteSpace(e.Location)) L("LOCATION:" + Escape(e.Location));
            if (!string.IsNullOrWhiteSpace(e.Url)) L("URL:" + e.Url);
            if (!string.IsNullOrWhiteSpace(e.Notes)) L("DESCRIPTION:" + Escape(e.Notes));
            L("END:VEVENT");
        }
        L("END:VCALENDAR");
        return sb.ToString();
    }
}
