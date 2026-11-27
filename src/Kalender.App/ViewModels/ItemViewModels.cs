using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Kalender.Core;

namespace Kalender.App.ViewModels;

public static class Palette
{
    public const string Manual = "#7C3AED";
    public const string Link = "#059669";
    public static readonly string[] VenueColors = { "#2563EB", "#DC2626", "#D97706", "#0891B2", "#DB2777", "#4F46E5", "#65A30D", "#475569" };
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));
    public static IBrush Tint(string hex, byte alpha = 0x24)
    {
        var c = Color.Parse(hex);
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }
}

/// <summary>Ein Termin, wie er im Kalender angezeigt wird.</summary>
public sealed class EventItemViewModel
{
    public CalendarEvent Event { get; }
    public string ColorHex { get; }
    public string SourceName { get; }

    public EventItemViewModel(CalendarEvent e, string colorHex, string sourceName)
    {
        Event = e; ColorHex = colorHex; SourceName = sourceName;
    }

    public string Title => Event.Title;
    public IBrush Color => Palette.Brush(ColorHex);
    public IBrush Background => Palette.Tint(ColorHex);
    public string TimeText => Event.AllDay ? "ganztägig" : Event.Start.ToString("HH:mm", Palette.De);
    public string ChipTime => Event.AllDay ? "" : Event.Start.ToString("HH:mm", Palette.De);
    public bool HasChipTime => !Event.AllDay;
    public string TimeRange => Event.AllDay ? "ganztägig"
        : Event.End is { } e && e > Event.Start ? $"{Event.Start:HH:mm} – {e:HH:mm}" : Event.Start.ToString("HH:mm", Palette.De) + " Uhr";
    public string? Location => Event.Location;
    public bool HasLocation => !string.IsNullOrWhiteSpace(Event.Location);
    public bool HasUrl => !string.IsNullOrWhiteSpace(Event.Url);
    public string Meta
    {
        get
        {
            var parts = new List<string> { SourceName };
            if (!string.IsNullOrWhiteSpace(Event.CreatedBy)) parts.Add("eingetragen von " + Event.CreatedBy);
            return string.Join(" · ", parts);
        }
    }
    public string Tooltip
    {
        get
        {
            var s = $"{Event.Title}\n{Event.Start.ToString("dddd, d. MMMM yyyy", Palette.De)}, {TimeRange}";
            if (HasLocation) s += "\n" + Event.Location;
            s += "\n" + Meta;
            return s;
        }
    }
}

public sealed partial class DayViewModel : ObservableObject
{
    public const int MaxVisible = 3;
    public DateTime Date { get; }
    public bool IsOtherMonth { get; }
    public bool IsToday => Date == DateTime.Today;
    public bool IsWeekend => Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
    public bool IsPast => Date < DateTime.Today;
    public string DayNumber => Date.Day == 1 ? Date.ToString("d. MMM", Palette.De) : Date.Day.ToString();
    public List<EventItemViewModel> Events { get; }
    public List<EventItemViewModel> VisibleEvents => Events.Take(Events.Count > MaxVisible ? MaxVisible - 1 : MaxVisible).ToList();
    public int MoreCount => Events.Count - VisibleEvents.Count;
    public bool HasMore => MoreCount > 0;
    public string MoreText => $"+{MoreCount} weitere";
    public string LongDate => Date.ToString("dddd, d. MMMM", Palette.De);

    public DayViewModel(DateTime date, bool otherMonth, List<EventItemViewModel> events)
    {
        Date = date; IsOtherMonth = otherMonth; Events = events;
    }
}

public sealed class AgendaGroup
{
    public DateTime Date { get; init; }
    public string Header => Date == DateTime.Today ? "Heute · " + Date.ToString("dddd, d. MMMM yyyy", Palette.De)
        : Date == DateTime.Today.AddDays(1) ? "Morgen · " + Date.ToString("dddd, d. MMMM yyyy", Palette.De)
        : Date.ToString("dddd, d. MMMM yyyy", Palette.De);
    public List<EventItemViewModel> Items { get; init; } = new();
}

/// <summary>Eintrag in der Seitenleiste (eigene Termine, Links oder ein Veranstaltungsort).</summary>
public sealed partial class CategoryViewModel : ObservableObject
{
    public string Kind { get; init; } = "venue"; // manual | link | venue
    public Venue? Venue { get; init; }
    public string Name { get; init; } = "";
    public string ColorHex { get; init; } = Palette.Manual;
    public IBrush Color => Palette.Brush(ColorHex);
    public bool IsVenue => Kind == "venue";
    public string Tip => Kind switch
    {
        "manual" => "Termine, die von Hand eingetragen wurden. Häkchen = im Kalender anzeigen.",
        "link" => "Termine, die per Link (Drag & Drop oder Einfügen) übernommen wurden.",
        _ => $"{Venue?.Url}\n{Venue?.LastStatus}\nRechtsklick oder ⋯ für Optionen."
    };

    [ObservableProperty] private bool _isShown = true;
    [ObservableProperty] private string _subText = "";
    [ObservableProperty] private bool _hasWarning;
    [ObservableProperty] private bool _isScanning;

    public Action<CategoryViewModel>? ShownChanged { get; set; }
    partial void OnIsShownChanged(bool value) => ShownChanged?.Invoke(this);
}
