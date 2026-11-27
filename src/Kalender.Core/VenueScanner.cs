using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;

namespace Kalender.Core;

public interface IWebFetcher
{
    Task<string> GetStringAsync(string url, CancellationToken ct);
}

public sealed class WebFetcher : IWebFetcher
{
    static readonly HttpClient Client = Create();

    static HttpClient Create()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            UseCookies = true,
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36 Veranstaltungskalender/1.0");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,text/calendar;q=0.9,*/*;q=0.8");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "de-DE,de;q=0.9,en;q=0.7");
        return c;
    }

    public async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[9..];
        using var resp = await Client.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Die Seite antwortet mit Fehler {(int)resp.StatusCode} ({resp.ReasonPhrase}).");
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }
}

public sealed class ScanResult
{
    public List<ExtractedEvent> Events { get; } = new();
    public bool Success { get; set; }
    public string Status { get; set; } = "";
}

/// <summary>Durchsucht die Programmseite eines Veranstaltungsorts nach Terminen.</summary>
public sealed class VenueScanner
{
    readonly IWebFetcher _fetcher;
    public int MaxDetailPages { get; set; } = 30;

    public VenueScanner(IWebFetcher? fetcher = null) => _fetcher = fetcher ?? new WebFetcher();

    static readonly Regex EventPathRx = new(@"(veranstaltung|event|termin|konzert|concert|programm|spielplan|show|ticket|vorstellung|lesung|party|kalender|calendar|gig|auffuehrung|aufführung|produktion|festival)", RegexOptions.IgnoreCase);
    static readonly Regex ExcludeRx = new(@"(impressum|datenschutz|privacy|kontakt|contact|agb|login|logout|account|warenkorb|cart|newsletter|jobs|presse|sitemap|cookie|facebook\.com|instagram\.com|twitter\.com|x\.com/|youtube\.com|\.(jpg|jpeg|png|gif|pdf|zip|mp3)(\?|$))", RegexOptions.IgnoreCase);
    static readonly Regex GenericLinkText = new(@"^(mehr|more|details?|info(s|rmationen)?|weiter(lesen)?|read more|tickets?|karten|jetzt|hier|zum event|zur veranstaltung|»|›|>)\W*$", RegexOptions.IgnoreCase);

    /// <summary>Wertet eine einzelne Veranstaltungsseite aus.</summary>
    public async Task<ExtractedEvent> ExtractFromUrlAsync(string url, CancellationToken ct = default)
    {
        var content = await _fetcher.GetStringAsync(url, ct).ConfigureAwait(false);
        if (ICal.LooksLikeICal(content))
        {
            var ev = ICal.Parse(content).Where(e => e.Start >= DateTime.Today).OrderBy(e => e.Start).FirstOrDefault()
                     ?? ICal.Parse(content).FirstOrDefault();
            if (ev != null) { ev.Url ??= url; return ev; }
        }
        return HtmlEventExtractor.ExtractSingle(content, url);
    }

    public async Task<ScanResult> ScanAsync(string url, CancellationToken ct = default, DateTime? reference = null)
    {
        var today = reference ?? DateTime.Today;
        var result = new ScanResult();
        string content;
        try { content = await _fetcher.GetStringAsync(url, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            result.Status = "Seite nicht erreichbar: " + Friendly(ex);
            return result;
        }

        IEnumerable<ExtractedEvent> found;
        if (ICal.LooksLikeICal(content))
        {
            found = ICal.Parse(content);
            Finish(result, found, today, "Kalender-Feed");
            return result;
        }

        var doc = HtmlEventExtractor.ParseDocument(content);

        // 1. Verlinkter Kalender-Feed
        var feed = doc.QuerySelectorAll("link[type='text/calendar'], a[href^='webcal:']")
            .Select(e => e.GetAttribute("href")).FirstOrDefault(h => !string.IsNullOrWhiteSpace(h));
        if (feed != null)
        {
            var feedUrl = feed.StartsWith("webcal:", StringComparison.OrdinalIgnoreCase) ? feed : HtmlEventExtractor.Absolute(feed, url);
            if (feedUrl != null)
            {
                try
                {
                    var ics = await _fetcher.GetStringAsync(feedUrl, ct).ConfigureAwait(false);
                    if (ICal.LooksLikeICal(ics))
                    {
                        var evs = ICal.Parse(ics);
                        if (evs.Any(e => e.Start >= today)) { Finish(result, evs, today, "Kalender-Feed"); return result; }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* weiter mit HTML */ }
            }
        }

        // 2. Strukturierte Daten auf der Programmseite
        var structured = HtmlEventExtractor.ExtractStructured(doc, url);
        if (structured.Any(e => e.Start >= today))
        {
            Finish(result, structured, today, "strukturierte Daten");
            return result;
        }

        // 3. Einträge der Programmliste (Link + Datum im selben Block)
        var (listItems, detailLinks) = AnalyzeListing(doc, url, today);

        // 4. Detailseiten ohne Datum in der Liste nachladen
        var detailEvents = new List<ExtractedEvent>();
        var toFetch = detailLinks.Take(MaxDetailPages).ToList();
        if (listItems.Count < 3 && toFetch.Count > 0)
        {
            using var sem = new SemaphoreSlim(4);
            var tasks = toFetch.Select(async link =>
            {
                await sem.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var html = await _fetcher.GetStringAsync(link, ct).ConfigureAwait(false);
                    var ev = HtmlEventExtractor.ExtractSingle(html, link, today);
                    if (ev.Start != null && ev.Start >= today && !string.IsNullOrWhiteSpace(ev.Title)) lock (detailEvents) detailEvents.Add(ev);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* einzelne Seite ignorieren */ }
                finally { sem.Release(); }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        // Listeneinträge mit Details aus Unterseiten anreichern (Uhrzeit, Ort)
        var all = listItems.Concat(detailEvents.Where(d => !listItems.Any(l => HtmlEventExtractor.SameUrl(l.Url, d.Url))));
        Finish(result, all, today, listItems.Count > 0 ? "Programmliste" : "Unterseiten");
        if (result.Events.Count == 0)
            result.Status = "Keine Termine erkannt. Tipp: Die genaue Programm-/Spielplanseite oder einen Kalender-Link (.ics) angeben.";
        return result;
    }

    static void Finish(ScanResult r, IEnumerable<ExtractedEvent> events, DateTime today, string method)
    {
        var horizon = today.AddYears(2);
        var list = events
            .Where(e => e.Start != null && (e.End ?? e.Start) >= today && e.Start <= horizon && !string.IsNullOrWhiteSpace(e.Title))
            .GroupBy(e => EventKeys.For(e.Title, e.Start!.Value))
            .Select(g => g.OrderByDescending(x => x.HasTime).First())
            .OrderBy(e => e.Start)
            .ToList();
        r.Events.AddRange(list);
        r.Success = true;
        r.Status = list.Count == 1 ? $"1 Termin gefunden ({method})" : $"{list.Count} Termine gefunden ({method})";
    }

    /// <summary>Sucht in einer Programmliste Blöcke, die einen Link und ein Datum enthalten.</summary>
    public static (List<ExtractedEvent> items, List<string> detailLinks) AnalyzeListing(IHtmlDocument doc, string pageUrl, DateTime today)
    {
        var items = new List<ExtractedEvent>();
        var detail = new List<string>();
        var seenContainers = new HashSet<IElement>();
        var seenLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Uri.TryCreate(pageUrl, UriKind.Absolute, out var baseUri);

        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            if (a.Closest("nav, footer, header[role=banner]") != null) continue;
            var href = HtmlEventExtractor.Absolute(a.GetAttribute("href"), pageUrl);
            if (href == null || ExcludeRx.IsMatch(href) || HtmlEventExtractor.SameUrl(href, pageUrl)) continue;
            if (!Uri.TryCreate(href, UriKind.Absolute, out var u)) continue;
            bool sameHost = baseUri != null && u.Host.Replace("www.", "") == baseUri.Host.Replace("www.", "");
            if (!sameHost) continue;

            var container = FindContainer(a);
            if (container != null && !seenContainers.Contains(container))
            {
                var text = HtmlEventExtractor.ReadableText(container);
                var cands = DateTextParser.FindAll(text, today);
                var best = DateTextParser.ChooseBest(cands, today);
                if (best is { } b && b.Date >= today)
                {
                    var title = ItemTitle(container, a, text, b);
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        seenContainers.Add(container);
                        seenLinks.Add(href);
                        var ev = new ExtractedEvent
                        {
                            Title = title,
                            Start = b.Date + (b.Time ?? TimeSpan.Zero),
                            HasTime = b.Time != null,
                            Url = href,
                            Method = "Programmliste",
                        };
                        if (b.EndTime is { } et && b.Time is { } st) ev.End = b.Date + et + (et < st ? TimeSpan.FromDays(1) : TimeSpan.Zero);
                        items.Add(ev);
                        continue;
                    }
                }
            }
            if (!seenLinks.Contains(href) && EventPathRx.IsMatch(u.AbsolutePath) && u.AbsolutePath.Trim('/').Length > 0)
            {
                seenLinks.Add(href);
                detail.Add(href);
            }
        }
        // Detailseiten, die bereits als Listeneintrag erfasst wurden, nicht erneut laden
        detail.RemoveAll(d => items.Any(i => HtmlEventExtractor.SameUrl(i.Url, d)));
        return (items, detail);
    }

    static IElement? FindContainer(IElement a)
    {
        IElement? best = null;
        var cur = a;
        for (int i = 0; i < 6 && cur != null; i++)
        {
            var hrefs = cur.QuerySelectorAll("a[href]").Select(x => x.GetAttribute("href")).Distinct().Count();
            var len = cur.TextContent.Length;
            if (hrefs > 4 || len > 1200) break;
            best = cur;
            if (cur.LocalName is "li" or "article" or "tr" && i > 0) break;
            cur = cur.ParentElement;
        }
        return best;
    }

    static string? ItemTitle(IElement container, IElement link, string containerText, DateCandidate date)
    {
        var heading = container.QuerySelector("h1, h2, h3, h4, h5, [class*='title'], [class*='titel'], [class*='headline'], [class*='name']");
        var t = HtmlEventExtractor.Clean(heading?.TextContent);
        if (IsUsableTitle(t)) return t;
        t = HtmlEventExtractor.Clean(link.TextContent) ?? HtmlEventExtractor.Clean(link.GetAttribute("title"));
        if (IsUsableTitle(t)) return t;
        // erste Textzeile, die nicht nur Datum/Uhrzeit ist
        foreach (var line in containerText.Split('\n'))
        {
            var l = line.Trim();
            if (l.Length < 4) continue;
            if (DateTextParser.FindAll(l, DateTime.Today).Count > 0 && l.Length < 30) continue;
            if (IsUsableTitle(l)) return l.Length > 150 ? l[..150] + "…" : l;
        }
        return null;
    }

    static bool IsUsableTitle(string? t) =>
        !string.IsNullOrWhiteSpace(t) && t.Length >= 3 && t.Length <= 200 && !GenericLinkText.IsMatch(t) && Regex.IsMatch(t, @"\p{L}{2,}")
        && !Regex.IsMatch(t, @"^\W*(mo|di|mi|do|fr|sa|so|mon|tue|wed|thu|fri|sat|sun)\w*\W*\d", RegexOptions.IgnoreCase);

    public static string Friendly(Exception ex) => ex switch
    {
        TaskCanceledException => "Zeitüberschreitung – die Seite hat zu lange nicht geantwortet.",
        HttpRequestException h when h.Message.StartsWith("Die Seite") => h.Message,
        HttpRequestException => "Keine Verbindung (Internet prüfen oder Adresse falsch).",
        UriFormatException => "Die Adresse ist ungültig.",
        _ => ex.Message
    };
}
