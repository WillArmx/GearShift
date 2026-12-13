using System.Windows;
using System.Windows.Controls;
using GearShift.ViewModels;

namespace GearShift.Views;

public partial class MemoryCleanerView : UserControl
{
    public MemoryCleanerView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.RefreshV2TelemetryTick();
                await vm.RefreshDefenderAndStorageAsync();
            }
        };
    }

    private void SubTab_Changed(object sender, RoutedEventArgs e)
    {
        if (PanelRam is null || PanelCleaner is null) return;
        PanelRam.Visibility = TabRam.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCleaner.Visibility = TabCleaner.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void PurgeStandby_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.PurgeStandbyOnlyAsync();
    }
}
