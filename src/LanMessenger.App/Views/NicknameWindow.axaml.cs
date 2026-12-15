using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LanMessenger.App.Views;

/// <summary>Asks for a local nickname. An empty result clears it; null means the user cancelled.</summary>
public partial class NicknameWindow : Window
{
    public NicknameWindow()
        : this(null)
    {
    }

    public NicknameWindow(string? current = null)
    {
        InitializeComponent();
        var box = this.FindControl<TextBox>("NicknameBox")!;
        box.Text = current ?? "";
        box.SelectAll();
        box.Focus();
    }

    public static Task<string?> AskAsync(Window owner, string? current)
    {
        var window = new NicknameWindow(current);
        return window.ShowDialog<string?>(owner);
    }

    private void Save_Click(object? sender, RoutedEventArgs e) =>
        Close(this.FindControl<TextBox>("NicknameBox")?.Text ?? "");

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
