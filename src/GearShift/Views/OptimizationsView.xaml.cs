using System.Windows;
using System.Windows.Controls;
using GearShift.Services;
using GearShift.ViewModels;

namespace GearShift.Views;

public partial class OptimizationsView : UserControl
{
    public OptimizationsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                await vm.RefreshDefenderAndStorageAsync();
        };
    }

    private void SubTab_Changed(object sender, RoutedEventArgs e)
    {
        if (PanelTweaks is null || PanelDebloat is null || PanelRevert is null) return;
        PanelTweaks.Visibility = TabTweaks.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelDebloat.Visibility = TabDebloat.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelRevert.Visibility = TabRevert.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    public void OpenSubTab(int subIndex)
    {
        if (subIndex == 1) TabDebloat.IsChecked = true;
        else if (subIndex == 2) TabRevert.IsChecked = true;
        else TabTweaks.IsChecked = true;
    }

    private async void CoreParking100_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.ApplyCoreParkingAsync(100);
    }

    private async void CoreParking50_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.ApplyCoreParkingAsync(50);
    }

    private async void RestoreCoreParking_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.RestoreCoreParkingAsync();
    }

    private async void ToggleMpo_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.ToggleMpoAsync();
    }

    private async void ScanFolders_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.RefreshDefenderAndStorageAsync();
    }

    private async void ToggleDefenderFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GameLibraryFolder folder } && DataContext is MainViewModel vm)
            await vm.ToggleDefenderExclusionAsync(folder);
    }
}
