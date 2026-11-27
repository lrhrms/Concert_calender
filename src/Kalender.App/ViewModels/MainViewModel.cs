using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalender.Core;

namespace Kalender.App.ViewModels;

public sealed record EventEditResult(bool Delete, CalendarEvent? Event);

/// <summary>Dialoge und Systemfunktionen, die das Fenster bereitstellt.</summary>
public interface IUiServices
{
    Task<EventEditResult?> EditEventAsync(CalendarEvent ev, bool isNew, string? info);
    Task<Venue?> EditVenueAsync(Venue venue, bool isNew);
    Task<bool> ConfirmAsync(string title, string message, string okText);
    Task<bool> ShowSettingsAsync();
    Task<string?> GetClipboardTextAsync();
    void OpenUrl(string url);
    void BringToFront();
}

public sealed partial class MainViewModel : ObservableObject
{
    readonly IUiServices _ui;
    readonly VenueScanner _scanner = new();
    readonly DispatcherTimer _syncTimer;
    readonly DispatcherTimer _autoRefreshTimer;
    readonly DispatcherTimer _toastTimer;
    Action? _toastUndo;
    Action? _toastEdit;
    bool _refreshing;

    public SyncStore Store { get; } = new();
    public AppSettings Settings { get; }

    public ObservableCollection<DayViewModel> Days { get; } = new();
    public ObservableCollection<AgendaGroup> Agenda { get; } = new();
    public ObservableCollection<CategoryViewModel> Categories { get; } = new();
    public string[] WeekDays { get; } = { "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So" };

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MonthTitle))] private DateTime _currentMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsListView))] private bool _isMonthView = true;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _storageText = "";
    [ObservableProperty] private bool _storageWarning;
    [ObservableProperty] private string _syncText = "";
    [ObservableProperty] private bool _isDragOver;
    [ObservableProperty] private bool _toastVisible;
    [ObservableProperty] private string _toastText = "";
    [ObservableProperty] private bool _toastCanUndo;
    [ObservableProperty] private bool _toastCanEdit;
    [ObservableProperty] private bool _toastIsError;
    [ObservableProperty] private bool _agendaEmpty;

    public bool IsListView { get => !IsMonthView; set => IsMonthView = !value; }
    public string MonthTitle => CurrentMonth.ToString("MMMM yyyy", Palette.De);

    public MainViewModel(IUiServices ui)
    {
        _ui = ui;
        Settings = AppSettings.Load();
        Store.Changed += () => Dispatcher.UIThread.Post(Rebuild);

        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _syncTimer.Tick += (_, _) => CheckForRemoteChanges();
        _autoRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _autoRefreshTimer.Tick += async (_, _) => await AutoRefreshAsync();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        _toastTimer.Tick += (_, _) => { ToastVisible = false; _toastTimer.Stop(); };
    }

    // ------------------------------------------------------------------ Start & Speicherort

    public string? Initialize()
    {
        string? firstRunInfo = null;
        if (string.IsNullOrWhiteSpace(Settings.DataFolder))
        {
            var gd = CloudFolder.DetectGoogleDrive();
            if (gd != null)
            {
                Settings.DataFolder = Path.Combine(gd, CloudFolder.AppFolderName);
                firstRunInfo = "Deine Termine werden in Google Drive gespeichert. Für gemeinsame Nutzung: Ordner „Veranstaltungskalender“ in Google Drive freigeben (siehe Einstellungen).";
            }
            else
            {
                Settings.DataFolder = AppSettings.LocalFallbackFolder;
                firstRunInfo = "Google Drive für Desktop wurde nicht gefunden. Die Termine werden vorerst nur auf diesem PC gespeichert. Den Speicherort kannst du in den Einstellungen ändern.";
            }
            Settings.Save();
        }
        OpenStorage();
        _syncTimer.Start();
        _autoRefreshTimer.Start();
        Dispatcher.UIThread.Post(async () => { await Task.Delay(1500); await AutoRefreshAsync(); }, DispatcherPriority.Background);
        return firstRunInfo;
    }

    public void OpenStorage()
    {
        var folder = Settings.DataFolder!;
        try
        {
            Store.Open(folder, Settings.UserName ?? Environment.UserName, Environment.MachineName);
            StorageWarning = false;
            var where = CloudFolder.IsGoogleDrivePath(folder) ? "Google Drive" : "Lokal";
            StorageText = $"{where}: {folder}";
        }
        catch (Exception ex)
        {
            // z. B. Google Drive noch nicht gestartet: vorübergehend lokal arbeiten
            Store.Open(AppSettings.LocalFallbackFolder, Settings.UserName ?? Environment.UserName, Environment.MachineName);
            StorageWarning = true;
            StorageText = $"Speicherort nicht erreichbar ({ex.Message}). Es wird vorübergehend lokal gespeichert.";
        }
        RebuildCategories();
        Rebuild();
    }

    void Save()
    {
        try { Store.Save(); }
        catch (Exception ex) { ShowToast("Speichern fehlgeschlagen: " + ex.Message, error: true); }
    }

    public void CheckForRemoteChanges()
    {
        if (Store.Reload())
        {
            RebuildCategories();
            Rebuild();
        }
        UpdateSyncText();
    }

    void UpdateSyncText()
    {
        var others = Store.Participants.Where(p => !string.Equals(p, Store.UserName, StringComparison.CurrentCultureIgnoreCase)).ToList();
        SyncText = others.Count == 0
            ? $"Angemeldet als {Store.UserName}"
            : $"Angemeldet als {Store.UserName} · gemeinsam mit {string.Join(", ", others)}";
    }

    // ------------------------------------------------------------------ Darstellung

    partial void OnCurrentMonthChanged(DateTime value) => Rebuild();
    partial void OnSearchTextChanged(string value) => Rebuild();
    partial void OnIsMonthViewChanged(bool value) => Rebuild();

    void RebuildCategories()
    {
        var hidden = Settings.HiddenVenues.ToHashSet();
        var list = new List<CategoryViewModel>
        {
            new() { Kind = "manual", Name = "Eigene Termine", ColorHex = Palette.Manual, IsShown = Settings.ShowManual, SubText = "von Hand eingetragen" },
            new() { Kind = "link", Name = "Gespeicherte Links", ColorHex = Palette.Link, IsShown = Settings.ShowLinks, SubText = "per Drag & Drop" },
        };
        foreach (var v in Store.Venues)
        {
            var c = new CategoryViewModel { Kind = "venue", Venue = v, Name = v.Name, ColorHex = v.Color, IsShown = !hidden.Contains(v.Id) };
            UpdateVenueSubText(c);
            list.Add(c);
        }
        Categories.Clear();
        foreach (var c in list)
        {
            c.ShownChanged = OnCategoryShownChanged;
            Categories.Add(c);
        }
    }

    void UpdateVenueSubText(CategoryViewModel c)
    {
        var v = c.Venue!;
        if (c.IsScanning) { c.SubText = "wird aktualisiert …"; return; }
        if (v.LastScan == null) { c.SubText = "noch nicht abgerufen"; c.HasWarning = false; return; }
        var ago = DateTime.Now - v.LastScan.Value.ToLocalTime();
        string when = ago.TotalMinutes < 2 ? "gerade eben" : ago.TotalHours < 1 ? $"vor {(int)ago.TotalMinutes} Min." : ago.TotalDays < 1 ? $"vor {(int)ago.TotalHours} Std." : $"vor {(int)ago.TotalDays} Tag(en)";
        c.HasWarning = v.LastCount == 0;
        c.SubText = v.LastCount == 0 ? $"keine Termine erkannt · {when}" : $"{v.LastCount} Termine · {when}";
    }

    void OnCategoryShownChanged(CategoryViewModel c)
    {
        switch (c.Kind)
        {
            case "manual": Settings.ShowManual = c.IsShown; break;
            case "link": Settings.ShowLinks = c.IsShown; break;
            default:
                Settings.HiddenVenues.Remove(c.Venue!.Id);
                if (!c.IsShown) Settings.HiddenVenues.Add(c.Venue.Id);
                break;
        }
        Settings.Save();
        Rebuild();
    }

    (string color, string name, bool shown) Describe(CalendarEvent e)
    {
        switch (e.Source)
        {
            case EventSource.Manual: return (Palette.Manual, "Eigener Termin", Settings.ShowManual);
            case EventSource.Link: return (Palette.Link, "Gespeicherter Link", Settings.ShowLinks);
            default:
                var v = e.VenueId is { } id ? Store.GetVenue(id) : null;
                if (v == null) return ("#94A3B8", "Veranstaltungsort (entfernt)", true);
                return (v.Color, v.Name, !Settings.HiddenVenues.Contains(v.Id));
        }
    }

    IEnumerable<EventItemViewModel> FilteredEvents()
    {
        var q = SearchText?.Trim();
        foreach (var e in Store.Events)
        {
            var (color, name, shown) = Describe(e);
            if (!shown) continue;
            if (!string.IsNullOrEmpty(q) &&
                !(e.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                  (e.Location?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
                  (e.Notes?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
                  name.Contains(q, StringComparison.CurrentCultureIgnoreCase)))
                continue;
            yield return new EventItemViewModel(e, color, name);
        }
    }

    static IEnumerable<DateTime> DaysOf(CalendarEvent e)
    {
        var first = e.Start.Date;
        var last = e.End is { } end && end.Date > first && (end.Date - first).TotalDays <= 31 ? end.Date : first;
        if (e.End is { } en && !e.AllDay && en.TimeOfDay < TimeSpan.FromHours(6) && en.Date == first.AddDays(1)) last = first; // endet nach Mitternacht
        for (var d = first; d <= last; d = d.AddDays(1)) yield return d;
    }

    public void Rebuild()
    {
        var items = FilteredEvents().ToList();
        if (IsMonthView)
        {
            var first = CurrentMonth;
            var start = first.AddDays(-(((int)first.DayOfWeek + 6) % 7));
            var byDay = new Dictionary<DateTime, List<EventItemViewModel>>();
            var end = start.AddDays(42);
            foreach (var it in items)
                foreach (var d in DaysOf(it.Event))
                    if (d >= start && d < end)
                    {
                        if (!byDay.TryGetValue(d, out var l)) byDay[d] = l = new();
                        l.Add(it);
                    }
            Days.Clear();
            for (int i = 0; i < 42; i++)
            {
                var d = start.AddDays(i);
                var evs = byDay.TryGetValue(d, out var l) ? l.OrderBy(x => !x.Event.AllDay).ThenBy(x => x.Event.Start).ThenBy(x => x.Title).ToList() : new();
                Days.Add(new DayViewModel(d, d.Month != first.Month, evs));
            }
        }
        else
        {
            var from = string.IsNullOrWhiteSpace(SearchText) ? DateTime.Today : DateTime.Today.AddYears(-1);
            var groups = items.Where(i => i.Event.EffectiveEnd >= from)
                .GroupBy(i => i.Event.Start.Date < from ? from : i.Event.Start.Date)
                .OrderBy(g => g.Key)
                .Take(120)
                .Select(g => new AgendaGroup { Date = g.Key, Items = g.OrderBy(x => !x.Event.AllDay).ThenBy(x => x.Event.Start).ToList() });
            Agenda.Clear();
            foreach (var g in groups) Agenda.Add(g);
            AgendaEmpty = Agenda.Count == 0;
        }
        UpdateSyncText();
    }

    // ------------------------------------------------------------------ Navigation

    [RelayCommand] void PrevMonth() => CurrentMonth = CurrentMonth.AddMonths(-1);
    [RelayCommand] void NextMonth() => CurrentMonth = CurrentMonth.AddMonths(1);
    [RelayCommand] void Today() { CurrentMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); }
    [RelayCommand] void ShowMonth() => IsMonthView = true;
    [RelayCommand] void ShowList() => IsMonthView = false;

    public void GoTo(DateTime date) => CurrentMonth = new DateTime(date.Year, date.Month, 1);

    // ------------------------------------------------------------------ Termine

    [RelayCommand]
    async Task NewEvent() => await NewEventOn(null);

    public async Task NewEventOn(DateTime? day)
    {
        var date = day ?? (CurrentMonth.Month == DateTime.Today.Month && CurrentMonth.Year == DateTime.Today.Year ? DateTime.Today : CurrentMonth);
        var ev = new CalendarEvent { Start = date.Date.AddHours(19), Source = EventSource.Manual };
        var r = await _ui.EditEventAsync(ev, true, null);
        if (r?.Event == null) return;
        Store.PutEvent(r.Event);
        Save();
        ShowToast($"„{r.Event.Title}“ eingetragen.");
    }

    public async Task EditEvent(CalendarEvent e)
    {
        var r = await _ui.EditEventAsync(e.Clone(), false, null);
        if (r == null) return;
        if (r.Delete)
        {
            Store.DeleteEvent(e.Id);
            Save();
            ShowToast($"„{e.Title}“ gelöscht.", undo: () => { Store.RestoreEvent(e.Id); Save(); });
            return;
        }
        if (r.Event == null) return;
        if (r.Event.Source == EventSource.Venue) r.Event.UserModified = true;
        Store.PutEvent(r.Event);
        Save();
    }

    public void OpenUrl(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url)) _ui.OpenUrl(url);
    }

    // ------------------------------------------------------------------ Links (Drag & Drop, Einfügen)

    static readonly Regex UrlRx = new(@"(https?://|webcal://)[^\s<>""']+", RegexOptions.IgnoreCase);

    public static string? FindUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = UrlRx.Match(text);
        return m.Success ? m.Value.TrimEnd('.', ',', ')', ';') : null;
    }

    [RelayCommand]
    async Task PasteLink()
    {
        var text = await _ui.GetClipboardTextAsync();
        var url = FindUrl(text);
        if (url == null)
        {
            ShowToast("In der Zwischenablage ist kein Link. Kopiere zuerst die Adresse der Veranstaltungsseite (Strg+C).", error: true);
            return;
        }
        await AddFromUrlAsync(url);
    }

    /// <summary>Verarbeitet Programmargumente / abgelegte Dateien (.url, .ics) oder Links.</summary>
    public async Task HandleInputsAsync(IEnumerable<string> inputs)
    {
        foreach (var raw in inputs)
        {
            var s = raw.Trim().Trim('"');
            if (s.Length == 0) continue;
            try
            {
                if (File.Exists(s))
                {
                    var ext = Path.GetExtension(s).ToLowerInvariant();
                    if (ext is ".url" or ".website")
                    {
                        var line = File.ReadAllLines(s).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase));
                        if (line != null) await AddFromUrlAsync(line[4..].Trim());
                    }
                    else if (ext == ".ics")
                    {
                        ImportICal(File.ReadAllText(s));
                    }
                    else if (ext is ".html" or ".htm")
                    {
                        var x = HtmlEventExtractor.ExtractSingle(File.ReadAllText(s), "file:///" + s);
                        await AddExtractedAsync(x, "file");
                    }
                    else ShowToast("Dieser Dateityp wird nicht unterstützt. Ziehe einen Link, eine .url- oder .ics-Datei hierher.", error: true);
                    continue;
                }
                var url = FindUrl(s);
                if (url != null) await AddFromUrlAsync(url);
            }
            catch (Exception ex) { ShowToast("Fehler: " + ex.Message, error: true); }
        }
    }

    void ImportICal(string ics)
    {
        var evs = ICal.Parse(ics);
        int added = 0;
        foreach (var x in evs)
        {
            if (x.Start == null || Store.FindDuplicate(x.Title, x.Start.Value, x.Url) != null) continue;
            Store.PutEvent(SyncStore.FromExtracted(x, EventSource.Link), notify: false);
            added++;
        }
        Save();
        Rebuild();
        ShowToast(added == 0 ? "Keine neuen Termine in der Datei gefunden." : $"{added} Termin(e) aus der Kalenderdatei übernommen.");
    }

    public async Task AddFromUrlAsync(string url)
    {
        _ui.BringToFront();
        if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[9..];
        IsBusy = true;
        StatusText = "Lese Veranstaltungsseite …";
        ShowToast("Lese Veranstaltung …", persistent: true);
        ExtractedEvent? x = null;
        string? error = null;
        try { x = await Task.Run(() => _scanner.ExtractFromUrlAsync(url)); }
        catch (Exception ex) { error = VenueScanner.Friendly(ex); }
        finally { IsBusy = false; StatusText = ""; }

        if (x == null)
        {
            ToastVisible = false;
            var ev = new CalendarEvent { Url = url, Start = DateTime.Today.AddHours(19), Source = EventSource.Link, Title = "" };
            var r = await _ui.EditEventAsync(ev, true, $"Die Seite konnte nicht gelesen werden ({error}). Bitte die Angaben ergänzen.");
            if (r?.Event != null) { Store.PutEvent(r.Event); Save(); GoTo(r.Event.Start); ShowToast($"„{r.Event.Title}“ eingetragen."); }
            return;
        }
        await AddExtractedAsync(x, url);
    }

    async Task AddExtractedAsync(ExtractedEvent x, string url)
    {
        ToastVisible = false;
        if (x.Start == null || string.IsNullOrWhiteSpace(x.Title))
        {
            var draft = SyncStore.FromExtracted(x, EventSource.Link);
            if (x.Start == null) { draft.Start = DateTime.Today.AddHours(19); draft.AllDay = false; }
            var r = await _ui.EditEventAsync(draft, true,
                x.Start == null ? "Datum und Uhrzeit wurden auf der Seite nicht gefunden – bitte ergänzen." : "Bitte einen Titel ergänzen.");
            if (r?.Event != null) { Store.PutEvent(r.Event); Save(); GoTo(r.Event.Start); ShowToast($"„{r.Event.Title}“ eingetragen."); }
            return;
        }

        var dup = Store.FindDuplicate(x.Title, x.Start.Value, x.Url);
        if (dup != null)
        {
            GoTo(dup.Start);
            ShowToast($"„{dup.Title}“ steht bereits im Kalender ({dup.Start.ToString("ddd, d. MMM", Palette.De)}).", edit: () => _ = EditEvent(dup));
            return;
        }

        var ev = SyncStore.FromExtracted(x, EventSource.Link);
        Store.PutEvent(ev);
        Save();
        GoTo(ev.Start);
        var when = ev.Start.ToString("ddd, d. MMMM yyyy", Palette.De) + (ev.AllDay ? "" : ev.Start.ToString(", HH:mm 'Uhr'", Palette.De));
        var hint = ev.AllDay ? " – Uhrzeit nicht gefunden, bei Bedarf ergänzen." : "";
        ShowToast($"„{ev.Title}“ eingetragen: {when}{hint}",
            undo: () => { Store.DeleteEvent(ev.Id); Save(); },
            edit: () => { var cur = Store.GetEvent(ev.Id); if (cur != null && !cur.Deleted) _ = EditEvent(cur); });
    }

    // ------------------------------------------------------------------ Veranstaltungsorte

    [RelayCommand]
    async Task AddVenue()
    {
        var used = Store.Venues.Select(v => v.Color).ToHashSet();
        var color = Palette.VenueColors.FirstOrDefault(c => !used.Contains(c)) ?? Palette.VenueColors[Store.Venues.Count() % Palette.VenueColors.Length];
        var v = await _ui.EditVenueAsync(new Venue { Color = color }, true);
        if (v == null) return;
        Store.PutVenue(v);
        Save();
        RebuildCategories();
        await RefreshVenuesAsync(new[] { v });
    }

    public async Task EditVenue(Venue venue)
    {
        var v = await _ui.EditVenueAsync(venue.Clone(), false);
        if (v == null) return;
        bool urlChanged = v.Url != venue.Url;
        Store.PutVenue(v);
        Save();
        RebuildCategories();
        Rebuild();
        if (urlChanged) await RefreshVenuesAsync(new[] { v });
    }

    public async Task RemoveVenue(Venue venue)
    {
        if (!await _ui.ConfirmAsync("Veranstaltungsort entfernen",
                $"„{venue.Name}“ und die automatisch übernommenen Termine dieses Orts aus dem Kalender entfernen?\n\nDas gilt für alle Nutzer des gemeinsamen Kalenders. Von Hand bearbeitete Termine bleiben erhalten.", "Entfernen"))
            return;
        Store.DeleteVenue(venue.Id, deleteEvents: true);
        Save();
        RebuildCategories();
        Rebuild();
        ShowToast($"„{venue.Name}“ entfernt.");
    }

    public Task RefreshVenue(Venue v) => RefreshVenuesAsync(new[] { v });

    [RelayCommand]
    async Task RefreshAll()
    {
        CheckForRemoteChanges();
        var venues = Store.Venues.Where(v => v.Enabled).ToList();
        if (venues.Count == 0)
        {
            ShowToast("Noch keine Veranstaltungsorte angelegt. Klicke links auf „Veranstaltungsort hinzufügen“.");
            return;
        }
        await RefreshVenuesAsync(venues);
    }

    async Task AutoRefreshAsync()
    {
        if (Settings.AutoRefreshHours <= 0) return;
        var due = Store.Venues.Where(v => v.Enabled && (v.LastScan == null || DateTime.UtcNow - v.LastScan.Value > TimeSpan.FromHours(Settings.AutoRefreshHours))).ToList();
        if (due.Count > 0) await RefreshVenuesAsync(due, quiet: true);
    }

    async Task RefreshVenuesAsync(IReadOnlyList<Venue> venues, bool quiet = false)
    {
        if (_refreshing) return;
        _refreshing = true;
        IsBusy = true;
        int totalAdded = 0, failed = 0, i = 0;
        try
        {
            foreach (var venue in venues)
            {
                i++;
                StatusText = $"Aktualisiere {venue.Name} ({i}/{venues.Count}) …";
                var cat = Categories.FirstOrDefault(c => c.Venue?.Id == venue.Id);
                if (cat != null) { cat.IsScanning = true; UpdateVenueSubText(cat); }
                ScanResult result;
                try { result = await Task.Run(() => _scanner.ScanAsync(venue.Url)); }
                catch (Exception ex) { result = new ScanResult { Status = VenueScanner.Friendly(ex) }; }

                var current = Store.GetVenue(venue.Id) ?? venue;
                var updated = current.Clone();
                updated.LastScan = DateTime.UtcNow;
                updated.LastStatus = result.Status;
                updated.LastCount = result.Events.Count;
                if (result.Success)
                {
                    var (added, _, _) = Store.ApplyVenueScan(updated, result.Events);
                    totalAdded += added;
                }
                if (!result.Success || result.Events.Count == 0) failed++;
                Store.PutVenue(updated);
                if (cat != null) cat.IsScanning = false;
            }
            Save();
        }
        finally
        {
            _refreshing = false;
            IsBusy = false;
            StatusText = "";
            RebuildCategories();
            Rebuild();
        }
        if (!quiet || totalAdded > 0)
        {
            var msg = totalAdded switch { 0 => "Aktualisiert – keine neuen Termine.", 1 => "Aktualisiert – 1 neuer Termin.", _ => $"Aktualisiert – {totalAdded} neue Termine." };
            if (failed > 0) msg += $" Bei {failed} Ort(en) wurden keine Termine erkannt (Details: Maus über den Ort halten).";
            ShowToast(msg, error: failed > 0 && totalAdded == 0);
        }
    }

    /// <summary>Testet eine Adresse im Ort-Dialog.</summary>
    public Task<ScanResult> TestVenueUrlAsync(string url) => Task.Run(() => _scanner.ScanAsync(url));

    // ------------------------------------------------------------------ Einstellungen & Export

    [RelayCommand]
    async Task OpenSettings()
    {
        if (await _ui.ShowSettingsAsync())
        {
            OpenStorage();
            ShowToast("Einstellungen gespeichert.");
        }
    }

    public string ExportICal() => ICal.Write(Store.Events.OrderBy(e => e.Start));

    // ------------------------------------------------------------------ Hinweise

    public void ShowToast(string text, Action? undo = null, Action? edit = null, bool error = false, bool persistent = false)
    {
        ToastText = text;
        _toastUndo = undo; _toastEdit = edit;
        ToastCanUndo = undo != null; ToastCanEdit = edit != null;
        ToastIsError = error;
        ToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(error || undo != null ? 12 : 7);
        if (!persistent) _toastTimer.Start();
    }

    [RelayCommand] void ToastUndo() { _toastUndo?.Invoke(); ToastVisible = false; ShowToast("Rückgängig gemacht."); }
    [RelayCommand] void ToastEdit() { ToastVisible = false; _toastEdit?.Invoke(); }
    [RelayCommand] void ToastClose() => ToastVisible = false;
}
