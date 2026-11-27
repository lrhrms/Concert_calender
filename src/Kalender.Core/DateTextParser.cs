using System.Globalization;
using System.Text.RegularExpressions;

namespace Kalender.Core;

public readonly record struct DateCandidate(DateTime Date, TimeSpan? Time, TimeSpan? EndTime, int Position, int Length, bool ExplicitYear);

/// <summary>Erkennt Datums- und Zeitangaben in Fließtext (deutsch und englisch).</summary>
public static class DateTextParser
{
    static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    static readonly Dictionary<string, int> Months = new(StringComparer.OrdinalIgnoreCase)
    {
        ["januar"] = 1, ["january"] = 1, ["jänner"] = 1, ["jän"] = 1, ["jan"] = 1,
        ["februar"] = 2, ["february"] = 2, ["feb"] = 2,
        ["märz"] = 3, ["maerz"] = 3, ["march"] = 3, ["mär"] = 3, ["mrz"] = 3, ["mar"] = 3,
        ["april"] = 4, ["apr"] = 4,
        ["mai"] = 5, ["may"] = 5,
        ["juni"] = 6, ["june"] = 6, ["jun"] = 6,
        ["juli"] = 7, ["july"] = 7, ["jul"] = 7,
        ["august"] = 8, ["aug"] = 8,
        ["september"] = 9, ["sept"] = 9, ["sep"] = 9,
        ["oktober"] = 10, ["october"] = 10, ["okt"] = 10, ["oct"] = 10,
        ["november"] = 11, ["nov"] = 11,
        ["dezember"] = 12, ["december"] = 12, ["dez"] = 12, ["dec"] = 12,
    };

    const string MonthAlt = "januar|january|jänner|jän|jan|februar|february|feb|märz|maerz|march|mär|mrz|mar|april|apr|mai|may|juni|june|jun|juli|july|jul|august|aug|september|sept|sep|oktober|october|okt|oct|november|nov|dezember|december|dez|dec";
    const RegexOptions Opt = RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // 12.12.2026 | 12.12.26 | 12.12.
    static readonly Regex NumericRx = new(@"(?<![\d.])(?<d>\d{1,2})\.\s?(?<m>\d{1,2})\.(?:\s?(?<y>\d{4})(?!\d)|(?<y>\d{2})(?![\d:.]))?", Opt);
    // 12. Dezember 2026 | 1 Mai
    static readonly Regex WordyRx = new(@"(?<![\d.])(?<d>\d{1,2})(?:\.|st|nd|rd|th)?\s*(?:de\s+)?(?<m>" + MonthAlt + @")\b\.?(?:,?\s*(?<y>\d{4})(?!\d))?", Opt);
    // December 12, 2026
    static readonly Regex EnglishRx = new(@"\b(?<m>" + MonthAlt + @")\b\.?\s+(?<d>\d{1,2})(?:st|nd|rd|th)?\b(?!\s*(?:uhr|:))(?:,?\s+(?<y>\d{4})(?!\d))?", Opt);
    // 2026-12-12
    static readonly Regex IsoRx = new(@"\b(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2})(?:[T ](?<hh>\d{2}):(?<mm>\d{2}))?", Opt);

    static readonly Regex ColonTimeRx = new(@"(?<![\d.:])(?<h>[01]?\d|2[0-3]):(?<min>[0-5]\d)(?![\d])(?:\s*(?<ampm>a\.?m\.?|p\.?m\.?)(?![a-z]))?", Opt);
    static readonly Regex DotTimeRx = new(@"(?<![\d.:])(?<h>[01]?\d|2[0-3])\.(?<min>[0-5]\d)\s*(?:uhr|h)\b", Opt);
    static readonly Regex HourUhrRx = new(@"(?<![\d.:,])(?<h>[01]?\d|2[0-3])\s*uhr\b", Opt);
    static readonly Regex AmPmRx = new(@"(?<![\d.:])(?<h>1[0-2]|0?[1-9])\s*(?<ampm>a\.?m\.?|p\.?m\.?)(?![a-z])", Opt);

    static readonly Regex StartKeyword = new(@"(beginn|start|anfang|show|konzertbeginn|vorstellung|programm|ab|um|begins?)\W{0,3}$", Opt);
    static readonly Regex DoorsKeyword = new(@"(einlass|doors?|türöffnung|tueröffnung|saalöffnung|kasse|abendkasse)\W{0,3}(ab|um)?\W{0,3}$", Opt);
    static readonly Regex RangeSep = new(@"^\s*(?:-|–|—|bis)\s*", Opt);

    record struct TimeHit(TimeSpan Time, int Pos, int Len);

    /// <summary>Alle Datumsangaben im Text, in Reihenfolge des Auftretens.</summary>
    public static List<DateCandidate> FindAll(string text, DateTime reference)
    {
        var raw = new List<(DateTime date, int pos, int len, bool year, TimeSpan? isoTime)>();

        void AddMatch(Match m, bool allowNoYear)
        {
            if (!int.TryParse(m.Groups["d"].Value, out var d)) return;
            int mo;
            var mg = m.Groups["m"].Value;
            if (!int.TryParse(mg, out mo))
            {
                if (!Months.TryGetValue(mg.TrimEnd('.'), out mo)) return;
            }
            if (mo is < 1 or > 12 || d is < 1 or > 31) return;
            var yg = m.Groups["y"];
            int y; bool explicitYear = yg.Success;
            if (explicitYear)
            {
                y = int.Parse(yg.Value);
                if (y < 100) y += 2000;
                if (y < 2000 || y > 2100) return;
            }
            else
            {
                if (!allowNoYear) return;
                y = reference.Year;
            }
            if (d > DateTime.DaysInMonth(y, mo)) return;
            var date = new DateTime(y, mo, d);
            if (!explicitYear && date < reference.Date.AddDays(-30)) date = date.AddYears(1);
            TimeSpan? iso = null;
            if (m.Groups["hh"].Success)
            {
                var t = new TimeSpan(int.Parse(m.Groups["hh"].Value), int.Parse(m.Groups["mm"].Value), 0);
                if (t != TimeSpan.Zero && t.TotalHours < 24) iso = t;
            }
            raw.Add((date, m.Index, m.Length, explicitYear, iso));
        }

        foreach (Match m in IsoRx.Matches(text)) AddMatch(m, false);
        foreach (Match m in NumericRx.Matches(text)) AddMatch(m, true);
        foreach (Match m in WordyRx.Matches(text)) AddMatch(m, true);
        foreach (Match m in EnglishRx.Matches(text)) AddMatch(m, true);

        // Überlappungen entfernen (längster Treffer gewinnt)
        raw.Sort((a, b) => a.pos != b.pos ? a.pos.CompareTo(b.pos) : b.len.CompareTo(a.len));
        var dates = new List<(DateTime date, int pos, int len, bool year, TimeSpan? isoTime)>();
        int lastEnd = -1;
        foreach (var r in raw)
        {
            if (r.pos < lastEnd) continue;
            dates.Add(r);
            lastEnd = r.pos + r.len;
        }

        var times = FindTimes(text);
        var result = new List<DateCandidate>();
        for (int i = 0; i < dates.Count; i++)
        {
            var (date, pos, len, year, isoTime) = dates[i];
            int end = pos + len;
            int nextDate = i + 1 < dates.Count ? dates[i + 1].pos : text.Length;
            int windowEnd = Math.Min(nextDate, end + 140);
            var after = times.Where(t => t.Pos >= end && t.Pos < windowEnd).ToList();
            TimeSpan? start = isoTime, endTime = null;
            if (start == null && after.Count > 0)
                (start, endTime) = PickTime(text, after);
            if (start == null)
            {
                // Uhrzeit direkt vor dem Datum ("20:00 Uhr | Fr 12.12.")
                int prevEnd = i > 0 ? dates[i - 1].pos + dates[i - 1].len : 0;
                var before = times.Where(t => t.Pos + t.Len <= pos && t.Pos >= Math.Max(prevEnd, pos - 40)).ToList();
                if (before.Count > 0) start = before[^1].Time;
            }
            result.Add(new DateCandidate(date, start, endTime, pos, len, year));
        }
        return result;
    }

    static List<TimeHit> FindTimes(string text)
    {
        var hits = new List<TimeHit>();
        void Add(Match m)
        {
            int h = int.Parse(m.Groups["h"].Value);
            int min = m.Groups["min"].Success ? int.Parse(m.Groups["min"].Value) : 0;
            var ap = m.Groups["ampm"];
            if (ap.Success)
            {
                bool pm = ap.Value.StartsWith("p", StringComparison.OrdinalIgnoreCase);
                if (h > 12) return;
                if (pm && h < 12) h += 12;
                if (!pm && h == 12) h = 0;
            }
            if (hits.Any(x => m.Index < x.Pos + x.Len && x.Pos < m.Index + m.Length)) return;
            hits.Add(new TimeHit(new TimeSpan(h, min, 0), m.Index, m.Length));
        }
        foreach (Match m in ColonTimeRx.Matches(text)) Add(m);
        foreach (Match m in DotTimeRx.Matches(text)) Add(m);
        foreach (Match m in AmPmRx.Matches(text)) Add(m);
        foreach (Match m in HourUhrRx.Matches(text)) Add(m);
        hits.Sort((a, b) => a.Pos.CompareTo(b.Pos));
        return hits;
    }

    static (TimeSpan? start, TimeSpan? end) PickTime(string text, List<TimeHit> hits)
    {
        string Before(TimeHit t) => text.Substring(Math.Max(0, t.Pos - 30), Math.Min(30, t.Pos));

        int idx = hits.FindIndex(t => StartKeyword.IsMatch(Before(t)) && !DoorsKeyword.IsMatch(Before(t)));
        if (idx < 0)
        {
            idx = 0;
            if (DoorsKeyword.IsMatch(Before(hits[0])) && hits.Count > 1) idx = 1;
        }
        var start = hits[idx];
        TimeSpan? end = null;
        if (idx + 1 < hits.Count)
        {
            var next = hits[idx + 1];
            int gapStart = start.Pos + start.Len;
            if (next.Pos >= gapStart)
            {
                var gap = text.Substring(gapStart, next.Pos - gapStart);
                gap = Regex.Replace(gap, @"^\s*uhr", "", RegexOptions.IgnoreCase);
                if (RangeSep.IsMatch(gap) && gap.Trim().Length <= 4) end = next.Time;
            }
        }
        return (start.Time, end);
    }

    /// <summary>Wählt das wahrscheinlichste Veranstaltungsdatum.</summary>
    public static DateCandidate? ChooseBest(IReadOnlyList<DateCandidate> candidates, DateTime reference)
    {
        if (candidates.Count == 0) return null;
        var future = candidates.Where(c => c.Date >= reference.Date).ToList();
        var withTime = future.FirstOrDefault(c => c.Time != null);
        if (withTime.Date != default) return withTime;
        if (future.Count > 0) return future[0];
        return candidates[0];
    }

    /// <summary>Parst ISO-8601 bzw. übliche Datumsformate aus strukturierten Daten.</summary>
    public static bool TryParseStructured(string? s, out DateTime local, out bool hasTime)
    {
        local = default; hasTime = false;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        hasTime = Regex.IsMatch(s, @"\d{1,2}:\d{2}");
        if (Regex.IsMatch(s, @"T00:00(:00)?(\.0+)?(Z|[+-]\d{2}:?\d{2})?$")) hasTime = false;

        var norm = Regex.Replace(s, @"([+-]\d{2})(\d{2})$", "$1:$2");
        bool hasOffset = Regex.IsMatch(norm, @"(Z|[+-]\d{2}:\d{2})$") && norm.Contains('T');
        if (hasOffset && DateTimeOffset.TryParse(norm, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
        {
            local = hasTime ? dto.LocalDateTime : dto.Date;
            if (!hasTime) local = DateTime.SpecifyKind(dto.DateTime.Date, DateTimeKind.Unspecified);
            return true;
        }
        if (DateTime.TryParse(norm, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dt) ||
            DateTime.TryParse(norm, De, DateTimeStyles.AllowWhiteSpaces, out dt))
        {
            local = DateTime.SpecifyKind(hasTime ? dt : dt.Date, DateTimeKind.Unspecified);
            return true;
        }
        var c = FindAll(s, DateTime.Today);
        if (c.Count > 0)
        {
            local = c[0].Date + (c[0].Time ?? TimeSpan.Zero);
            hasTime = c[0].Time != null;
            return true;
        }
        return false;
    }
}
