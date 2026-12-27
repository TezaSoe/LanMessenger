using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LanMessenger.App.Views;

/// <summary>A question with Cancel and one action. Closing the window counts as Cancel.</summary>
public partial class ConfirmWindow : Window
{
    public ConfirmWindow()
        : this("", "", "", "OK")
    {
    }

    public ConfirmWindow(string title, string question, string explanation, string action)
    {
        InitializeComponent();
        Title = title;
        QuestionText.Text = question;
        ExplanationText.Text = explanation;
        ConfirmButton.Content = action;
    }

    public static Task<bool> AskAsync(Window owner, string title, string question, string explanation, string action) =>
        new ConfirmWindow(title, question, explanation, action).ShowDialog<bool>(owner);

    private void Confirm_Click(object? sender, RoutedEventArgs e) => Close(true);

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
