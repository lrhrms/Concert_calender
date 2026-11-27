using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Kalender.App.ViewModels;
using Kalender.Core;

namespace Kalender.App.Views;

public partial class SettingsWindow : Window
{
    readonly MainViewModel? _vm;

    public SettingsWindow() { InitializeComponent(); }

    public SettingsWindow(MainViewModel vm)
    {
        InitializeComponent();
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; Close(false); } };
        _vm = vm;
        var s = vm.Settings;
        UserBox.Text = s.UserName ?? Environment.UserName;
        FolderBox.Text = s.DataFolder;
        var hours = s.AutoRefreshHours.ToString();
        RefreshBox.SelectedItem = RefreshBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == hours) ?? RefreshBox.Items[3];
        PeopleText.Text = string.Join(", ", vm.Store.Participants);
        FolderBox.TextChanged += (_, _) => UpdateHint();
        UpdateHint();
    }

    void UpdateHint()
    {
        var f = FolderBox.Text ?? "";
        FolderHint.Text = CloudFolder.IsGoogleDrivePath(f)
            ? "✓ Ordner liegt in Google Drive – wird automatisch synchronisiert."
            : "Dieser Ordner liegt nicht in Google Drive. Für mehrere Nutzer einen freigegebenen Google-Drive-Ordner wählen.";
    }

    async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        IStorageFolder? start = null;
        try { if (Directory.Exists(FolderBox.Text)) start = await StorageProvider.TryGetFolderFromPathAsync(FolderBox.Text!); } catch { }
        var res = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Gemeinsamen Ordner wählen",
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        if (res.Count > 0 && res[0].TryGetLocalPath() is { } p) FolderBox.Text = p;
    }

    void Detect_Click(object? sender, RoutedEventArgs e)
    {
        var gd = CloudFolder.DetectGoogleDrive();
        if (gd == null)
        {
            ErrorText.Text = "Google Drive für Desktop wurde nicht gefunden. Bitte installieren und anmelden: google.com/drive/download";
            ErrorText.IsVisible = true;
            return;
        }
        ErrorText.IsVisible = false;
        FolderBox.Text = Path.Combine(gd, CloudFolder.AppFolderName);
    }

    async void Export_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Kalender exportieren",
            SuggestedFileName = "Veranstaltungen.ics",
            DefaultExtension = "ics",
            FileTypeChoices = new[] { new FilePickerFileType("iCalendar-Datei") { Patterns = new[] { "*.ics" } } },
        });
        if (file == null) return;
        await using var stream = await file.OpenWriteAsync();
        await using var w = new StreamWriter(stream);
        await w.WriteAsync(_vm.ExportICal());
        ExportText.Text = "✓ Gespeichert";
    }

    void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm == null) { Close(false); return; }
        var folder = FolderBox.Text?.Trim();
        if (string.IsNullOrEmpty(folder)) { ErrorText.Text = "Bitte einen Speicherort wählen."; ErrorText.IsVisible = true; return; }
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, ".schreibtest");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            ErrorText.Text = "In diesen Ordner kann nicht geschrieben werden: " + ex.Message;
            ErrorText.IsVisible = true;
            return;
        }
        var s = _vm.Settings;
        s.UserName = string.IsNullOrWhiteSpace(UserBox.Text) ? null : UserBox.Text.Trim();
        s.DataFolder = folder;
        s.AutoRefreshHours = int.TryParse((RefreshBox.SelectedItem as ComboBoxItem)?.Tag as string, out var h) ? h : 6;
        s.Save();
        Close(true);
    }

    void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
