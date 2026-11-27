using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Kalender.App.ViewModels;
using Kalender.Core;

namespace Kalender.App.Views;

public partial class EventEditorWindow : Window
{
    readonly CalendarEvent _event;
    readonly Action<string> _openUrl;
    bool _confirmDelete;

    public EventEditorWindow() : this(new CalendarEvent { Start = DateTime.Today.AddHours(19) }, true, null, "", _ => { }) { }

    public EventEditorWindow(CalendarEvent ev, bool isNew, string? info, string sourceName, Action<string> openUrl)
    {
        InitializeComponent();
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; Close(null); } };
        _event = ev;
        _openUrl = openUrl;
        Heading.Text = isNew ? "Neuer Termin" : "Termin bearbeiten";
        Title = Heading.Text;
        SourceText.Text = sourceName;
        DeleteButton.IsVisible = !isNew;
        if (info != null) { InfoBox.IsVisible = true; InfoText.Text = info; }

        TitleBox.Text = ev.Title;
        DatePicker.SelectedDate = ev.Start.Date;
        AllDayBox.IsChecked = ev.AllDay;
        StartBox.Text = ev.AllDay ? "" : ev.Start.ToString("HH:mm");
        EndBox.Text = ev.End is { } e && !ev.AllDay && e > ev.Start ? e.ToString("HH:mm") : "";
        LocationBox.Text = ev.Location;
        UrlBox.Text = ev.Url;
        NotesBox.Text = ev.Notes;
        TimeRow.IsVisible = !ev.AllDay;

        var meta = new List<string>();
        if (!string.IsNullOrWhiteSpace(ev.CreatedBy)) meta.Add("Eingetragen von " + ev.CreatedBy);
        if (!isNew && !string.IsNullOrWhiteSpace(ev.ModifiedBy)) meta.Add($"zuletzt geändert von {ev.ModifiedBy} am {ev.Modified.ToLocalTime():dd.MM.yyyy HH:mm}");
        if (ev.Source == EventSource.Venue && !isNew) meta.Add("Von dir geänderte Termine werden beim Aktualisieren des Orts nicht überschrieben.");
        MetaText.Text = string.Join(" · ", meta);
        MetaText.IsVisible = meta.Count > 0;

        Opened += (_, _) => { (string.IsNullOrWhiteSpace(ev.Title) ? TitleBox : (Control)TitleBox).Focus(); TitleBox.SelectAll(); };
    }

    void AllDay_Changed(object? sender, RoutedEventArgs e) => TimeRow.IsVisible = AllDayBox.IsChecked != true;

    static bool TryParseTime(string? s, out TimeSpan t)
    {
        t = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var m = Regex.Match(s.Trim(), @"^(\d{1,2})(?:[:.,h ]?(\d{2}))?\s*(uhr)?$", RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        int h = int.Parse(m.Groups[1].Value), min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        if (h > 23 || min > 59) return false;
        t = new TimeSpan(h, min, 0);
        return true;
    }

    void ShowError(string msg) { ErrorText.Text = msg; ErrorText.IsVisible = true; }

    void Save_Click(object? sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text?.Trim();
        if (string.IsNullOrEmpty(title)) { ShowError("Bitte einen Titel eingeben."); TitleBox.Focus(); return; }
        if (DatePicker.SelectedDate is not { } date) { ShowError("Bitte ein Datum wählen."); DatePicker.Focus(); return; }

        var ev = _event.Clone();
        ev.Title = title;
        ev.AllDay = AllDayBox.IsChecked == true;
        if (ev.AllDay)
        {
            ev.Start = date.Date;
            ev.End = null;
        }
        else
        {
            if (!TryParseTime(StartBox.Text, out var st)) { ShowError("Bitte eine Uhrzeit für den Beginn eingeben, z. B. 19:30 – oder „Ganztägig“ ankreuzen."); StartBox.Focus(); return; }
            ev.Start = date.Date + st;
            if (!string.IsNullOrWhiteSpace(EndBox.Text))
            {
                if (!TryParseTime(EndBox.Text, out var et)) { ShowError("Die Endzeit ist ungültig (Format hh:mm)."); EndBox.Focus(); return; }
                var end = date.Date + et;
                if (end <= ev.Start) end = end.AddDays(1); // endet nach Mitternacht
                ev.End = end;
            }
            else ev.End = null;
        }
        ev.Location = Blank(LocationBox.Text);
        ev.Url = Blank(UrlBox.Text);
        ev.Notes = Blank(NotesBox.Text);
        Close(new EventEditResult(false, ev));
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (!_confirmDelete)
        {
            _confirmDelete = true;
            DeleteButton.Content = "Wirklich löschen?";
            return;
        }
        Close(new EventEditResult(true, null));
    }

    void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);

    void OpenUrl_Click(object? sender, RoutedEventArgs e)
    {
        var u = UrlBox.Text?.Trim();
        if (!string.IsNullOrEmpty(u)) _openUrl(u.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? u : "https://" + u);
    }
}
