using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GearShift.ViewModels;

namespace GearShift.Views;

public partial class MemoryCleanerView : UserControl, IPageActions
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

    // F5, Ctrl+F y Esc actúan sobre la subpestaña visible, igual que en el resto de páginas.
    private IPageActions ActivePage => TabCleaner.IsChecked == true ? CleanerHost : RamHost;

    public void FocusSearch() => ActivePage.FocusSearch();
    public bool ClearFilters() => ActivePage.ClearFilters();
    public Task RefreshAsync() => ActivePage.RefreshAsync();

    private void SubTab_Changed(object sender, RoutedEventArgs e)
    {
        if (RamScroll is null || CleanerScroll is null) return;
        RamScroll.Visibility = TabRam.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CleanerScroll.Visibility = TabCleaner.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void PurgeStandby_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.PurgeStandbyAsync();
    }
}
