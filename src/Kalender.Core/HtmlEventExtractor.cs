using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace Kalender.Core;

/// <summary>Liest Veranstaltungen aus HTML: schema.org (JSON-LD, Microdata), Meta-Tags und Textanalyse.</summary>
public static class HtmlEventExtractor
{
    static readonly HtmlParser Parser = new();

    public static IHtmlDocument ParseDocument(string html) => Parser.ParseDocument(html);

    // ---------------------------------------------------------------- Einzelne Veranstaltungsseite

    /// <summary>Wertet eine einzelne Veranstaltungsseite aus (z. B. per Drag &amp; Drop übergebener Link).</summary>
    public static ExtractedEvent ExtractSingle(string html, string pageUrl, DateTime? reference = null)
    {
        var today = reference ?? DateTime.Today;
        var doc = ParseDocument(html);
        var pageTitle = PageTitle(doc);
        var description = Meta(doc, "og:description") ?? Meta(doc, "description");

        // 1. Strukturierte Daten
        var structured = ExtractStructured(doc, pageUrl);
        if (structured.Count > 0)
        {
            var best = structured.FirstOrDefault(e => SameUrl(e.Url, pageUrl) && e.Start >= today)
                       ?? structured.Where(e => e.Start >= today).OrderBy(e => e.Start).FirstOrDefault()
                       ?? structured[0];
            best.Url = pageUrl;
            if (string.IsNullOrWhiteSpace(best.Title)) best.Title = pageTitle;
            best.Description ??= description;
            return best;
        }

        var result = new ExtractedEvent { Title = pageTitle, Url = pageUrl, Description = Clean(description) };

        // 2. Meta-Tags (Facebook/Open Graph Events)
        var metaStart = Meta(doc, "event:start_time") ?? Meta(doc, "og:event:start_time") ?? Meta(doc, "startDate");
        if (DateTextParser.TryParseStructured(metaStart, out var ms, out var msTime))
        {
            result.Start = ms; result.HasTime = msTime; result.Method = "Meta";
            if (DateTextParser.TryParseStructured(Meta(doc, "event:end_time"), out var me, out _)) result.End = me;
            return result;
        }

        // 3. Textanalyse im Hauptbereich (inkl. <time>-Elementen)
        var root = (IElement?)doc.QuerySelector("main") ?? doc.QuerySelector("article") ?? doc.QuerySelector("[role=main]") ?? doc.Body;
        if (root != null)
        {
            var text = ReadableText(root);
            var candidates = DateTextParser.FindAll(text, today);
            var best = DateTextParser.ChooseBest(candidates, today);

            // <time datetime> als Ergänzung
            DateTime? timeAttr = null; bool timeAttrHasTime = false;
            foreach (var t in root.QuerySelectorAll("time[datetime]"))
            {
                if (DateTextParser.TryParseStructured(t.GetAttribute("datetime"), out var dt, out var ht) && dt >= today)
                { timeAttr = dt; timeAttrHasTime = ht; break; }
            }

            if (best is { } b && (b.Time != null || timeAttr == null || timeAttr.Value.Date != b.Date))
            {
                if (timeAttr != null && timeAttrHasTime && timeAttr.Value.Date == b.Date && b.Time == null)
                { result.Start = timeAttr; result.HasTime = true; }
                else
                {
                    result.Start = b.Date + (b.Time ?? TimeSpan.Zero);
                    result.HasTime = b.Time != null;
                    if (b.EndTime is { } et) result.End = b.Date + et + (et < b.Time ? TimeSpan.FromDays(1) : TimeSpan.Zero);
                }
                result.Method = "Text";
            }
            else if (timeAttr != null)
            {
                result.Start = timeAttr; result.HasTime = timeAttrHasTime; result.Method = "time-Element";
            }
        }
        return result;
    }

    // ---------------------------------------------------------------- Strukturierte Daten

    public static List<ExtractedEvent> ExtractStructured(IHtmlDocument doc, string pageUrl)
    {
        var list = new List<ExtractedEvent>();
        foreach (var script in doc.QuerySelectorAll("script[type='application/ld+json']"))
        {
            var json = script.TextContent;
            if (string.IsNullOrWhiteSpace(json)) continue;
            JsonDocument jd;
            try
            {
                var sanitized = Regex.Replace(json, @"[\u0000-\u001F]", " ");
                jd = JsonDocument.Parse(sanitized, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            }
            catch { continue; }
            using (jd)
            {
                foreach (var el in Flatten(jd.RootElement, 0))
                {
                    if (!IsEventType(el)) continue;
                    var ev = FromJsonLd(el, pageUrl);
                    if (ev != null) list.Add(ev);
                }
            }
        }

        foreach (var scope in doc.QuerySelectorAll("[itemscope][itemtype]"))
        {
            var type = scope.GetAttribute("itemtype") ?? "";
            if (!Regex.IsMatch(type, @"schema\.org/\w*(Event|Festival)\b", RegexOptions.IgnoreCase)) continue;
            var ev = FromMicrodata(scope, pageUrl);
            if (ev != null) list.Add(ev);
        }

        // Duplikate entfernen
        return list
            .GroupBy(e => EventKeys.For(e.Title, e.Start!.Value) + (e.HasTime ? e.Start!.Value.ToString("HHmm") : ""))
            .Select(g => g.First())
            .ToList();
    }

    static IEnumerable<JsonElement> Flatten(JsonElement e, int depth)
    {
        if (depth > 8) yield break;
        if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in e.EnumerateArray())
                foreach (var y in Flatten(x, depth + 1)) yield return y;
        }
        else if (e.ValueKind == JsonValueKind.Object)
        {
            yield return e;
            foreach (var key in new[] { "@graph", "itemListElement", "item", "subEvent", "subEvents", "event", "events", "mainEntity" })
                if (e.TryGetProperty(key, out var child))
                    foreach (var y in Flatten(child, depth + 1)) yield return y;
        }
    }

    static bool IsEventType(JsonElement e)
    {
        if (!e.TryGetProperty("@type", out var t)) return false;
        IEnumerable<string> types = t.ValueKind switch
        {
            JsonValueKind.String => new[] { t.GetString() ?? "" },
            JsonValueKind.Array => t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? ""),
            _ => Array.Empty<string>()
        };
        return types.Any(s => s.EndsWith("Event", StringComparison.OrdinalIgnoreCase) || s.Equals("Festival", StringComparison.OrdinalIgnoreCase));
    }

    static string? Str(JsonElement e, string prop)
    {
        if (!e.TryGetProperty(prop, out var v)) return null;
        return JsonText(v);
    }

    static string? JsonText(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => WebUtility.HtmlDecode(v.GetString()),
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.Array => v.EnumerateArray().Select(JsonText).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)),
        JsonValueKind.Object => v.TryGetProperty("@value", out var val) ? JsonText(val)
                              : v.TryGetProperty("name", out var n) ? JsonText(n)
                              : v.TryGetProperty("@id", out var id) ? JsonText(id) : null,
        _ => null
    };

    static ExtractedEvent? FromJsonLd(JsonElement e, string pageUrl)
    {
        if (!DateTextParser.TryParseStructured(Str(e, "startDate"), out var start, out var hasTime)) return null;
        DateTime? end = null;
        if (DateTextParser.TryParseStructured(Str(e, "endDate"), out var en, out var endHasTime) && en >= start)
        {
            end = en;
            if (!hasTime && endHasTime == false && en.Date == start.Date) end = null;
        }
        return new ExtractedEvent
        {
            Title = Clean(Str(e, "name")) ?? "",
            Start = start,
            HasTime = hasTime,
            End = end,
            Location = LocationFromJson(e),
            Url = Absolute(Str(e, "url") ?? Str(e, "@id"), pageUrl),
            Description = Truncate(Clean(StripTags(Str(e, "description"))), 600),
            Method = "JSON-LD",
        };
    }

    static string? LocationFromJson(JsonElement e)
    {
        if (!e.TryGetProperty("location", out var loc)) return null;
        if (loc.ValueKind == JsonValueKind.Array) loc = loc.EnumerateArray().FirstOrDefault();
        if (loc.ValueKind == JsonValueKind.String) return Clean(loc.GetString());
        if (loc.ValueKind != JsonValueKind.Object) return null;
        var name = Clean(Str(loc, "name"));
        string? addr = null;
        if (loc.TryGetProperty("address", out var a))
        {
            if (a.ValueKind == JsonValueKind.String) addr = Clean(a.GetString());
            else if (a.ValueKind == JsonValueKind.Object)
            {
                var parts = new[] { Str(a, "streetAddress"), Str(a, "addressLocality") }.Where(s => !string.IsNullOrWhiteSpace(s));
                addr = Clean(string.Join(", ", parts));
            }
        }
        if (string.IsNullOrWhiteSpace(name)) return string.IsNullOrWhiteSpace(addr) ? null : addr;
        if (string.IsNullOrWhiteSpace(addr) || name.Contains(addr)) return name;
        return name + ", " + addr;
    }

    static ExtractedEvent? FromMicrodata(IElement scope, string pageUrl)
    {
        string? Prop(string name)
        {
            var el = scope.QuerySelectorAll($"[itemprop~='{name}']").FirstOrDefault(x => ClosestScope(x) == scope);
            if (el == null) return null;
            return el.GetAttribute("content") ?? el.GetAttribute("datetime") ?? el.GetAttribute("href") ?? el.TextContent;
        }
        if (!DateTextParser.TryParseStructured(Prop("startDate"), out var start, out var hasTime)) return null;
        DateTime? end = null;
        if (DateTextParser.TryParseStructured(Prop("endDate"), out var en, out _) && en > start) end = en;
        string? location = null;
        var locEl = scope.QuerySelector("[itemprop~='location']");
        if (locEl != null)
        {
            var ln = locEl.QuerySelector("[itemprop~='name']");
            location = Clean(ln?.TextContent ?? locEl.GetAttribute("content") ?? locEl.TextContent);
        }
        return new ExtractedEvent
        {
            Title = Clean(Prop("name")) ?? "",
            Start = start,
            HasTime = hasTime,
            End = end,
            Location = Truncate(location, 150),
            Url = Absolute(Prop("url"), pageUrl),
            Description = Truncate(Clean(Prop("description")), 600),
            Method = "Microdata",
        };
    }

    static IElement? ClosestScope(IElement el)
    {
        var p = el.ParentElement;
        while (p != null && !p.HasAttribute("itemscope")) p = p.ParentElement;
        return p;
    }

    // ---------------------------------------------------------------- Hilfsfunktionen

    public static string PageTitle(IHtmlDocument doc)
    {
        var og = Meta(doc, "og:title");
        var h1 = Clean(doc.QuerySelector("h1")?.TextContent);
        var title = Clean(doc.Title);
        string? pick = !string.IsNullOrWhiteSpace(og) ? og : !string.IsNullOrWhiteSpace(h1) ? h1 : title;
        pick = Clean(pick) ?? "";
        var parts = pick.Split(new[] { " | ", " || ", " :: " }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && parts[0].Trim().Length >= 3) pick = parts[0].Trim();
        return Truncate(pick, 200) ?? "";
    }

    public static string? Meta(IHtmlDocument doc, string name)
    {
        foreach (var m in doc.QuerySelectorAll("meta"))
        {
            var key = m.GetAttribute("property") ?? m.GetAttribute("name") ?? m.GetAttribute("itemprop");
            if (key != null && key.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                var c = m.GetAttribute("content");
                if (!string.IsNullOrWhiteSpace(c)) return WebUtility.HtmlDecode(c.Trim());
            }
        }
        return null;
    }

    static readonly HashSet<string> SkipTags = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "noscript", "svg", "template", "iframe", "head", "button", "select", "form" };
    static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    { "p", "div", "li", "ul", "ol", "h1", "h2", "h3", "h4", "h5", "h6", "br", "tr", "td", "th", "section", "article", "header", "footer", "dt", "dd", "dl", "table", "aside", "main", "nav", "figure", "figcaption", "blockquote", "hr" };

    /// <summary>Text eines Elements mit sinnvollen Trennungen zwischen Blöcken.</summary>
    public static string ReadableText(INode root)
    {
        var sb = new StringBuilder();
        void Walk(INode n)
        {
            foreach (var c in n.ChildNodes)
            {
                if (c is IText t) { sb.Append(t.Data); continue; }
                if (c is not IElement el) continue;
                if (SkipTags.Contains(el.LocalName)) continue;
                if (el.GetAttribute("aria-hidden") == "true" || el.HasAttribute("hidden")) continue;
                bool block = BlockTags.Contains(el.LocalName);
                sb.Append(block ? '\n' : ' ');
                Walk(el);
                sb.Append(block ? '\n' : ' ');
            }
        }
        Walk(root);
        var lines = sb.ToString().Split('\n')
            .Select(l => Regex.Replace(l, @"[ \t   ]+", " ").Trim())
            .Where(l => l.Length > 0);
        return string.Join("\n", lines);
    }

    public static string? Clean(string? s)
    {
        if (s == null) return null;
        s = WebUtility.HtmlDecode(s);
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length == 0 ? null : s;
    }

    static string? StripTags(string? s) => s == null ? null : Regex.Replace(s, "<[^>]+>", " ");
    static string? Truncate(string? s, int max) => s == null || s.Length <= max ? s : s[..max].TrimEnd() + "…";

    public static string? Absolute(string? href, string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(href)) return null;
        href = href.Trim();
        if (Uri.TryCreate(href, UriKind.Absolute, out var abs) && (abs.Scheme == "http" || abs.Scheme == "https")) return abs.ToString();
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var b) && Uri.TryCreate(b, href, out var rel) && (rel.Scheme == "http" || rel.Scheme == "https"))
            return rel.ToString();
        return null;
    }

    public static bool SameUrl(string? a, string? b)
    {
        if (a == null || b == null) return false;
        static string N(string u) => u.Split('#')[0].TrimEnd('/').Replace("http://", "https://").Replace("://www.", "://").ToLowerInvariant();
        return N(a) == N(b);
    }
}
