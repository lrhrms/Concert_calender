using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Kalender.App.ViewModels;
using Kalender.Core;

namespace Kalender.App.Views;

public partial class VenueEditorWindow : Window
{
    readonly Venue _venue;
    readonly Func<string, Task<ScanResult>> _test;
    string _color;
    readonly List<Border> _swatches = new();

    public VenueEditorWindow() : this(new Venue(), true, _ => Task.FromResult(new ScanResult())) { }

    public VenueEditorWindow(Venue venue, bool isNew, Func<string, Task<ScanResult>> test)
    {
        InitializeComponent();
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; Close(null); } };
        _venue = venue;
        _test = test;
        _color = venue.Color;
        Heading.Text = isNew ? "Veranstaltungsort hinzufügen" : "Veranstaltungsort bearbeiten";
        Title = Heading.Text;
        NameBox.Text = venue.Name;
        UrlBox.Text = venue.Url;
        EnabledBox.IsChecked = venue.Enabled;
        if (!isNew && !string.IsNullOrWhiteSpace(venue.LastStatus))
        {
            ResultBox.IsVisible = true;
            ResultText.Text = "Letzter Abruf: " + venue.LastStatus;
        }

        var colors = Palette.VenueColors.Contains(_color) ? Palette.VenueColors : Palette.VenueColors.Prepend(_color).ToArray();
        var items = new List<Control>();
        foreach (var c in colors)
        {
            var b = new Border
            {
                Width = 30, Height = 30, CornerRadius = new Avalonia.CornerRadius(15),
                Background = Palette.Brush(c), BorderBrush = Brushes.White, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                Tag = c,
            };
            b.PointerPressed += (_, _) => { _color = (string)b.Tag!; UpdateSwatches(); };
            _swatches.Add(b);
            items.Add(b);
        }
        ColorList.ItemsSource = items;
        UpdateSwatches();
        Opened += (_, _) => (string.IsNullOrEmpty(venue.Url) ? UrlBox : NameBox).Focus();
        UrlBox.LostFocus += (_, _) => SuggestName();
    }

    void UpdateSwatches()
    {
        foreach (var s in _swatches)
        {
            bool sel = (string)s.Tag! == _color;
            s.BorderThickness = new Avalonia.Thickness(sel ? 3 : 0);
            s.BoxShadow = sel ? BoxShadows.Parse("0 0 0 2 #0F172A") : default;
        }
    }

    string? NormalizedUrl()
    {
        var u = UrlBox.Text?.Trim();
        if (string.IsNullOrEmpty(u)) return null;
        if (u.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) return u;
        if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) u = "https://" + u;
        return Uri.TryCreate(u, UriKind.Absolute, out _) ? u : null;
    }

    void SuggestName()
    {
        if (!string.IsNullOrWhiteSpace(NameBox.Text)) return;
        if (NormalizedUrl() is { } u && Uri.TryCreate(u, UriKind.Absolute, out var uri))
        {
            var host = uri.Host.Replace("www.", "");
            var name = host.Split('.')[0];
            if (name.Length > 0) NameBox.Text = char.ToUpper(name[0]) + name[1..];
        }
    }

    async void Test_Click(object? sender, RoutedEventArgs e)
    {
        var url = NormalizedUrl();
        if (url == null) { ShowError("Bitte eine gültige Adresse eingeben."); return; }
        ErrorText.IsVisible = false;
        SuggestName();
        ResultBox.IsVisible = true;
        TestProgress.IsVisible = true;
        TestButton.IsEnabled = false;
        ResultText.Text = "Seite wird abgerufen …";
        ResultList.ItemsSource = null;
        try
        {
            var r = await _test(url);
            ResultText.Text = r.Status;
            ResultText.Foreground = r.Events.Count > 0 ? new SolidColorBrush(Color.Parse("#047857")) : new SolidColorBrush(Color.Parse("#B45309"));
            ResultList.ItemsSource = r.Events.Take(6).Select(x =>
                x.Start!.Value.ToString(x.HasTime ? "ddd dd.MM.yyyy, HH:mm" : "ddd dd.MM.yyyy", Palette.De) + "  ·  " + x.Title)
                .Concat(r.Events.Count > 6 ? new[] { $"… und {r.Events.Count - 6} weitere" } : Array.Empty<string>())
                .ToList();
        }
        catch (Exception ex) { ResultText.Text = VenueScanner.Friendly(ex); }
        finally { TestProgress.IsVisible = false; TestButton.IsEnabled = true; }
    }

    void ShowError(string msg) { ErrorText.Text = msg; ErrorText.IsVisible = true; }

    void Save_Click(object? sender, RoutedEventArgs e)
    {
        var url = NormalizedUrl();
        if (url == null) { ShowError("Bitte die Adresse der Programmseite eingeben (z. B. https://www.beispiel.de/programm)."); UrlBox.Focus(); return; }
        SuggestName();
        var name = NameBox.Text?.Trim();
        if (string.IsNullOrEmpty(name)) { ShowError("Bitte einen Namen eingeben."); NameBox.Focus(); return; }
        var v = _venue.Clone();
        v.Name = name;
        v.Url = url;
        v.Color = _color;
        v.Enabled = EnabledBox.IsChecked == true;
        Close(v);
    }

    void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
