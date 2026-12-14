using Avalonia.Controls;
using Avalonia.Interactivity;
using LanMessenger.Core.Transfers;

namespace LanMessenger.App.Views;

/// <summary>Asks what to do when a received name already exists. Default: keep both.</summary>
public partial class NameConflictWindow : Window
{
    public NameConflictWindow()
    {
        InitializeComponent();
    }

    public NameConflictWindow(NameConflictRequest request) : this()
    {
        PromptText.Text = request.IsFolder
            ? $"A folder named “{request.Name}” already exists."
            : $"A file named “{request.Name}” already exists.";
        PathText.Text = request.FullPath;
    }

    private void OnKeepBothClick(object? sender, RoutedEventArgs e) => Close(Decision(NameConflictAction.KeepBoth));
    private void OnReplaceClick(object? sender, RoutedEventArgs e) => Close(Decision(NameConflictAction.Replace));
    private void OnSkipClick(object? sender, RoutedEventArgs e) => Close(Decision(NameConflictAction.Skip));

    private NameConflictDecision Decision(NameConflictAction action) =>
        new(action, ApplyAll.IsChecked == true);
}
