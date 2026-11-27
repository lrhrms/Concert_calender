using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Kalender.App.Views;

public partial class ConfirmWindow : Window
{
    public ConfirmWindow() : this("", "", "OK") { }

    public ConfirmWindow(string title, string message, string okText)
    {
        InitializeComponent();
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; Close(false); } };
        Title = title;
        HeadingText.Text = title;
        MessageText.Text = message;
        OkButton.Content = okText;
    }

    void Ok_Click(object? sender, RoutedEventArgs e) => Close(true);
    void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
