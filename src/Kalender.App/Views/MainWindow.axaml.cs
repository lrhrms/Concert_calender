using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kalender.App.ViewModels;
using Kalender.Core;

namespace Kalender.App.Views;

public partial class MainWindow : Window, IUiServices
{
    readonly MainViewModel _vm;
    readonly CancellationTokenSource _cts = new();

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel(this);
        DataContext = _vm;

        var s = _vm.Settings;
        Width = Math.Max(MinWidth, s.WindowWidth);
        Height = Math.Max(MinHeight, s.WindowHeight);
        if (s.WindowMaximized) WindowState = WindowState.Maximized;

        AddHandler(DragDrop.DragEnterEvent, OnDragEnter);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        Opened += OnOpened;
        Activated += (_, _) => _vm.CheckForRemoteChanges();
        Closing += (_, _) =>
        {
            s.WindowMaximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal) { s.WindowWidth = Width; s.WindowHeight = Height; }
            s.Save();
            _cts.Cancel();
        };
    }

    async void OnOpened(object? sender, EventArgs e)
    {
        var info = _vm.Initialize();
        Program.StartPipeServer(args => Dispatcher.UIThread.Post(async () =>
        {
            BringToFront();
            await _vm.HandleInputsAsync(args);
        }), _cts.Token);

        if (info != null) _vm.ShowToast(info);
        if (Program.StartArgs.Length > 0) await _vm.HandleInputsAsync(Program.StartArgs);
    }

    // ------------------------------------------------------------------ Drag & Drop

    static bool HasUsableData(IDataObject d) =>
        d.Contains(DataFormats.Text) || d.Contains(DataFormats.Files) || d.GetDataFormats().Any(f =>
            f.Contains("url", StringComparison.OrdinalIgnoreCase) || f.Contains("uri", StringComparison.OrdinalIgnoreCase));

    void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (HasUsableData(e.Data)) { e.DragEffects = DragDropEffects.Copy; _vm.IsDragOver = true; }
        else e.DragEffects = DragDropEffects.None;
    }

    void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = HasUsableData(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        if (e.DragEffects != DragDropEffects.None) _vm.IsDragOver = true;
    }

    void OnDragLeave(object? sender, DragEventArgs e) => _vm.IsDragOver = false;

    async void OnDrop(object? sender, DragEventArgs e)
    {
        _vm.IsDragOver = false;
        var inputs = new List<string>();

        // Dateien (.url, .ics)
        var files = e.Data.GetFiles();
        if (files != null)
            foreach (var f in files)
                if (f.TryGetLocalPath() is { } p) inputs.Add(p);

        if (inputs.Count == 0)
        {
            string? url = null;
            foreach (var fmt in e.Data.GetDataFormats())
            {
                if (!(fmt.Contains("url", StringComparison.OrdinalIgnoreCase) || fmt.Contains("uri", StringComparison.OrdinalIgnoreCase))) continue;
                url = MainViewModel.FindUrl(AsText(e.Data.Get(fmt)));
                if (url != null) break;
            }
            url ??= MainViewModel.FindUrl(e.Data.GetText());
            if (url != null) inputs.Add(url);
        }

        if (inputs.Count == 0)
        {
            _vm.ShowToast("Hier wurde kein Link erkannt. Ziehe die Adresse aus der Adresszeile des Browsers oder einen Link auf einer Webseite hierher.", error: true);
            return;
        }
        await _vm.HandleInputsAsync(inputs);
    }

    static string? AsText(object? o) => o switch
    {
        string s => s,
        byte[] b => DecodeBytes(b),
        Stream st => DecodeBytes(ReadAll(st)),
        IEnumerable<string> list => string.Join("\n", list),
        _ => o?.ToString()
    };

    static byte[] ReadAll(Stream s) { using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); }

    static string DecodeBytes(byte[] b)
    {
        // Windows liefert "UniformResourceLocatorW" als UTF-16, "UniformResourceLocator" als ANSI
        bool utf16 = b.Length > 3 && b[1] == 0 && b[3] == 0;
        var s = utf16 ? System.Text.Encoding.Unicode.GetString(b) : System.Text.Encoding.UTF8.GetString(b);
        return s.TrimEnd('\0');
    }

    // ------------------------------------------------------------------ Tastatur

    void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool inText = FocusManager?.GetFocusedElement() is TextBox;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl && e.Key == Key.V && !inText) { _vm.PasteLinkCommand.Execute(null); e.Handled = true; }
        else if (ctrl && e.Key == Key.N) { _vm.NewEventCommand.Execute(null); e.Handled = true; }
        else if (ctrl && e.Key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.F5) { _vm.RefreshAllCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.PageUp && !inText) { _vm.PrevMonthCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.PageDown && !inText) { _vm.NextMonthCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Escape && inText && !string.IsNullOrEmpty(_vm.SearchText)) { _vm.SearchText = ""; e.Handled = true; }
    }

    // ------------------------------------------------------------------ Klicks im Kalender

    async void Chip_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is EventItemViewModel it)
        {
            e.Handled = true;
            await _vm.EditEvent(it.Event);
        }
    }

    async void Day_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) != null) return;
        if ((sender as Control)?.DataContext is DayViewModel d) await _vm.NewEventOn(d.Date);
    }

    async void DayAdd_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DayViewModel d) await _vm.NewEventOn(d.Date);
    }

    async void AgendaRow_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) != null) return;
        if ((sender as Control)?.DataContext is EventItemViewModel it) await _vm.EditEvent(it.Event);
    }

    void OpenEventUrl_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is EventItemViewModel it) _vm.OpenUrl(it.Event.Url);
    }

    // ------------------------------------------------------------------ Seitenleiste

    void VenueMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control c && c.DataContext is CategoryViewModel cat && cat.Venue != null) OpenVenueMenu(c, cat.Venue);
    }

    void Cat_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control c && c.DataContext is CategoryViewModel cat && cat.Venue != null)
        {
            OpenVenueMenu(c, cat.Venue);
            e.Handled = true;
        }
    }

    void OpenVenueMenu(Control anchor, Venue venue)
    {
        MenuItem Item(string header, Func<Task> action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += async (_, _) => await action();
            return mi;
        }
        var menu = new ContextMenu
        {
            ItemsSource = new Control[]
            {
                Item("Jetzt aktualisieren", () => _vm.RefreshVenue(venue)),
                Item("Bearbeiten …", () => _vm.EditVenue(venue)),
                Item("Webseite öffnen", () => { OpenUrl(venue.Url); return Task.CompletedTask; }),
                new Separator(),
                Item("Entfernen …", () => _vm.RemoveVenue(venue)),
            }
        };
        menu.Open(anchor);
    }

    // ------------------------------------------------------------------ IUiServices

    public async Task<EventEditResult?> EditEventAsync(CalendarEvent ev, bool isNew, string? info)
    {
        var src = ev.Source switch
        {
            EventSource.Venue => (ev.VenueId is { } id ? _vm.Store.GetVenue(id)?.Name : null) ?? "Veranstaltungsort",
            EventSource.Link => "Gespeicherter Link",
            _ => "Eigener Termin"
        };
        var dlg = new EventEditorWindow(ev, isNew, info, src, OpenUrl);
        return await dlg.ShowDialog<EventEditResult?>(this);
    }

    public async Task<Venue?> EditVenueAsync(Venue venue, bool isNew)
    {
        var dlg = new VenueEditorWindow(venue, isNew, _vm.TestVenueUrlAsync);
        return await dlg.ShowDialog<Venue?>(this);
    }

    public async Task<bool> ConfirmAsync(string title, string message, string okText)
    {
        var dlg = new ConfirmWindow(title, message, okText);
        return await dlg.ShowDialog<bool>(this);
    }

    public async Task<bool> ShowSettingsAsync()
    {
        var dlg = new SettingsWindow(_vm);
        return await dlg.ShowDialog<bool>(this);
    }

    public async Task<string?> GetClipboardTextAsync() => Clipboard == null ? null : await Clipboard.GetTextAsync();

    public void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u)) _ = Launcher.LaunchUriAsync(u);
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false;
    }
}
