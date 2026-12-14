using Avalonia.Controls;
using Avalonia.Interactivity;
using LanMessenger.Core.Instance;

namespace LanMessenger.App.Views;

/// <summary>
/// Shown when a second launch finds the messenger already running. Closing without a choice
/// counts as Cancel.
/// </summary>
public partial class RunningInstanceWindow : Window
{
    public RunningInstanceWindow()
        : this(new RunningInstance("unknown", 0))
    {
    }

    public RunningInstanceWindow(RunningInstance instance)
    {
        InitializeComponent();
        PromptText.Text = $"LAN Messenger is already running (version {instance.Version}).";
        Action = InstanceAction.Cancel;
    }

    public InstanceAction Action { get; private set; }

    private void OnShowClick(object? sender, RoutedEventArgs e) => Close(InstanceAction.Show);

    private void OnRestartClick(object? sender, RoutedEventArgs e) => Close(InstanceAction.Restart);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(InstanceAction.Cancel);

    private void Close(InstanceAction action)
    {
        Action = action;
        Close();
    }
}
