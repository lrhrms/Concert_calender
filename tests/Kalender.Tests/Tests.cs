using Kalender.Core;
using Xunit;

namespace Kalender.Tests;

public class DateTextParserTests
{
    static readonly DateTime Ref = new(2026, 11, 27);

    [Theory]
    [InlineData("Fr, 12.12.2026 | Beginn 20:00 Uhr", 2026, 12, 12, 20, 0)]
    [InlineData("Einlass: 19:00 Uhr, Beginn: 20:30 Uhr am Samstag, 5. Dezember 2026", 2026, 12, 5, 20, 30)]
    [InlineData("Samstag 05.12. – Einlass 19 Uhr / Beginn 20 Uhr", 2026, 12, 5, 20, 0)]
    [InlineData("Termin: 14. Januar, 19.30 Uhr", 2027, 1, 14, 19, 30)]
    [InlineData("Saturday, December 19, 2026 at 8 pm", 2026, 12, 19, 20, 0)]
    [InlineData("13.03.27 20:00", 2027, 3, 13, 20, 0)]
    public void FindsDateAndTime(string text, int y, int mo, int d, int h, int mi)
    {
        var best = DateTextParser.ChooseBest(DateTextParser.FindAll(text, Ref), Ref);
        Assert.NotNull(best);
        Assert.Equal(new DateTime(y, mo, d), best!.Value.Date);
        Assert.Equal(new TimeSpan(h, mi, 0), best.Value.Time);
    }

    [Fact]
    public void IgnoresPricesAsTime()
    {
        var best = DateTextParser.ChooseBest(DateTextParser.FindAll("12.12.2026 Tickets 12.50 €", Ref), Ref);
        Assert.Null(best!.Value.Time);
    }

    [Fact]
    public void PrefersFutureDate()
    {
        var best = DateTextParser.ChooseBest(DateTextParser.FindAll("Veröffentlicht am 01.10.2026. Konzert am 18.12.2026 um 19:00", Ref), Ref);
        Assert.Equal(new DateTime(2026, 12, 18), best!.Value.Date);
    }

    [Fact]
    public void TimeRange()
    {
        var best = DateTextParser.ChooseBest(DateTextParser.FindAll("Mi 9.12.2026, 18:00 – 21:00 Uhr", Ref), Ref)!.Value;
        Assert.Equal(new TimeSpan(18, 0, 0), best.Time);
        Assert.Equal(new TimeSpan(21, 0, 0), best.EndTime);
    }

    [Fact]
    public void StructuredIsoWithOffset()
    {
        Assert.True(DateTextParser.TryParseStructured("2026-12-12T20:00:00+01:00", out var dt, out var hasTime));
        Assert.True(hasTime);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 20, 0, 0, TimeSpan.FromHours(1)).LocalDateTime, dt);
        Assert.True(DateTextParser.TryParseStructured("2026-12-12", out var d2, out var t2));
        Assert.False(t2);
        Assert.Equal(new DateTime(2026, 12, 12), d2);
    }
}

public class ExtractorTests
{
    static readonly DateTime Ref = new(2026, 11, 27);
    static string Fixture(string n) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", n));

    [Fact]
    public void JsonLdEventPage()
    {
        var ev = HtmlEventExtractor.ExtractSingle(Fixture("jsonld.html"), "https://example.org/events/jazz", Ref);
        Assert.Equal("Jazz im Keller: Trio Nova", ev.Title);
        Assert.Equal("JSON-LD", ev.Method);
        Assert.True(ev.HasTime);
        Assert.Equal(new DateTime(2026, 12, 12), ev.Start!.Value.Date);
        Assert.Contains("Kulturkeller", ev.Location);
    }

    [Fact]
    public void TextOnlyEventPage()
    {
        var ev = HtmlEventExtractor.ExtractSingle(Fixture("textonly.html"), "https://example.org/lesung", Ref);
        Assert.Equal("Lesung mit Anna Beispiel", ev.Title);
        Assert.Equal(new DateTime(2026, 12, 3, 19, 30, 0), ev.Start);
        Assert.True(ev.HasTime);
    }

    [Fact]
    public void ListingPage()
    {
        var doc = HtmlEventExtractor.ParseDocument(Fixture("listing.html"));
        var (items, _) = VenueScanner.AnalyzeListing(doc, "https://theater.example/spielplan", Ref);
        Assert.Equal(3, items.Count);
        Assert.Contains(items, i => i.Title == "Der Sturm" && i.Start == new DateTime(2026, 12, 4, 19, 30, 0));
        Assert.Contains(items, i => i.Title == "Weihnachtskonzert" && i.Start == new DateTime(2026, 12, 20, 17, 0, 0));
        Assert.Contains(items, i => i.Title == "Silvestergala" && i.Url == "https://theater.example/stueck/silvester");
    }

    [Fact]
    public void ICalFeed()
    {
        var evs = ICal.Parse(Fixture("feed.ics"));
        Assert.Equal(2, evs.Count);
        Assert.Equal("Poetry Slam, Finale", evs[0].Title);
        Assert.True(evs[0].HasTime);
        Assert.False(evs[1].HasTime);
        Assert.Equal(new DateTime(2027, 1, 10), evs[1].Start);
        var written = ICal.Write(new[] { SyncStore.FromExtracted(evs[0], EventSource.Venue) });
        Assert.Equal("Poetry Slam, Finale", ICal.Parse(written)[0].Title);
    }

    [Fact]
    public async Task ScannerWithFakeFetcher()
    {
        var scanner = new VenueScanner(new FakeFetcher(new() { ["https://theater.example/spielplan"] = Fixture("listing.html") }));
        var r = await scanner.ScanAsync("https://theater.example/spielplan", default, Ref);
        Assert.True(r.Success);
        Assert.Equal(3, r.Events.Count);
    }

    sealed class FakeFetcher(Dictionary<string, string> pages) : IWebFetcher
    {
        public Task<string> GetStringAsync(string url, CancellationToken ct) =>
            pages.TryGetValue(url, out var p) ? Task.FromResult(p) : throw new HttpRequestException("404");
    }
}

public class SyncTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "kalsync_" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void TwoUsersMergeAndDelete()
    {
        var anna = new SyncStore(); anna.Open(_dir, "Anna", "PC1");
        var ben = new SyncStore(); ben.Open(_dir, "Ben", "PC2");

        var ev = new CalendarEvent { Title = "Geburtstag Oma", Start = new DateTime(2026, 12, 24, 15, 0, 0), Source = EventSource.Manual };
        anna.PutEvent(ev); anna.Save();

        Assert.True(ben.Reload());
        var seen = Assert.Single(ben.Events);
        Assert.Equal("Anna", seen.CreatedBy);

        Thread.Sleep(20);
        var edit = seen.Clone(); edit.Title = "Geburtstag Oma (Kaffee)";
        ben.PutEvent(edit); ben.Save();

        anna.Reload(force: true);
        Assert.Equal("Geburtstag Oma (Kaffee)", Assert.Single(anna.Events).Title);

        Thread.Sleep(20);
        anna.DeleteEvent(ev.Id); anna.Save();
        ben.Reload(force: true);
        Assert.Empty(ben.Events);
        Assert.Equal(new[] { "Anna", "Ben" }, ben.Participants);
    }

    [Fact]
    public void VenueScanSameIdsForAllUsers()
    {
        var anna = new SyncStore(); anna.Open(_dir, "Anna", "PC1");
        var ben = new SyncStore(); ben.Open(_dir, "Ben", "PC2");
        var venue = new Venue { Name = "Kulturkeller", Url = "https://example.org" };
        anna.PutVenue(venue); anna.Save();
        ben.Reload(force: true);
        var found = new List<ExtractedEvent> { new() { Title = "Konzert A", Start = DateTime.Today.AddDays(5).AddHours(20), HasTime = true } };
        anna.ApplyVenueScan(venue, found); anna.Save();
        ben.ApplyVenueScan(venue, found); ben.Save();
        anna.Reload(force: true);
        Assert.Single(anna.Events);

        // Ben löscht den Termin -> erneuter Scan bei Anna holt ihn nicht zurück
        Thread.Sleep(20);
        ben.Reload(force: true);
        ben.DeleteEvent(anna.Events.First().Id); ben.Save();
        anna.Reload(force: true);
        anna.ApplyVenueScan(venue, found);
        Assert.Empty(anna.Events);
    }
}
