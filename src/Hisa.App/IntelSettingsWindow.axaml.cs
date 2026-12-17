using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Hisa.App;

public partial class IntelSettingsWindow : Window
{
    private static readonly IBrush DefaultFeedbackBrush = ThemeResources.Brush("Text.Muted");
    private static readonly IBrush SuccessFeedbackBrush = ThemeResources.Brush("Status.Success");
    private static readonly IBrush ErrorFeedbackBrush = ThemeResources.Brush("Status.Error");
    private int _saveFeedbackVersion;

    public IntelSettingsWindow()
    {
        InitializeComponent();
    }

    public IntelSettingsWindow(MainWindowViewModel vm) : this()
    {
        DataContext = vm;
    }

    private async void OnSaveIntelSettingsClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        await vm.SaveIntelSettingsAsync();
        var wasApplied = string.Equals(vm.StatusText, "Intel settings saved and applied.", StringComparison.Ordinal);
        if (wasApplied)
        {
            await ShowTemporarySaveFeedbackAsync("Applied.", SuccessFeedbackBrush, TimeSpan.FromSeconds(3));
            return;
        }

        SaveFeedbackText.Text = vm.StatusText;
        SaveFeedbackText.Foreground = ErrorFeedbackBrush;
    }

    private async void OnClearIntelHistoryClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        await vm.ClearIntelAndKillmailHistoryAsync();
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();

    private async Task ShowTemporarySaveFeedbackAsync(string text, IBrush brush, TimeSpan duration)
    {
        var version = ++_saveFeedbackVersion;
        SaveFeedbackText.Text = text;
        SaveFeedbackText.Foreground = brush;
        await Task.Delay(duration);
        if (version != _saveFeedbackVersion)
        {
            return;
        }

        SaveFeedbackText.Text = "Changes apply immediately.";
        SaveFeedbackText.Foreground = DefaultFeedbackBrush;
    }
}
