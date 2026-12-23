using Avalonia.Controls;
using Hisa.App.ViewModels;

namespace Hisa.App;

public partial class MiningStatsCardView : UserControl
{
    public MiningStatsCardView()
    {
        InitializeComponent();
        Loaded += LoadPortrait;
        DataContextChanged += LoadPortrait;
    }

    private async void LoadPortrait(object? sender, EventArgs e)
    {
        if (!IsLoaded || !IsEffectivelyVisible ||
            DataContext is not MiningStatsCard { CharacterId: > 0, PortraitBitmap: null } card)
            return;

        try
        {
            var portrait = await MainWindowViewModel.GetMiningPortraitAsync(card.CharacterId);
            if (ReferenceEquals(DataContext, card))
                card.PortraitBitmap = portrait;
        }
        catch (Exception)
        {
            // Keep the initials if the image cache is unavailable.
        }
    }
}
