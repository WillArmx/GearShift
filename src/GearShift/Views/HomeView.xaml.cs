using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GearShift.ViewModels;

namespace GearShift.Views;

public partial class HomeView : UserControl, IPageActions
{
    public HomeView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            HomeScrollViewer.ScrollToTop();
            UpdateAdaptiveLayout();
        };
        HomeScrollViewer.SizeChanged += (_, _) => UpdateAdaptiveLayout();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void UpdateAdaptiveLayout()
    {
        if (RecentActivityPanel is null) return;
        // En pantallas bajas se priorizan las acciones principales; en una ventana alta
        // la actividad aprovecha el espacio sin introducir una segunda navegación.
        RecentActivityPanel.Visibility = HomeScrollViewer.ViewportHeight >= 740
            ? Visibility.Visible : Visibility.Collapsed;
    }

    public void FocusSearch() { }
    public bool ClearFilters() => false;

    public async Task RefreshAsync()
    {
        if (Vm is not { } vm) return;
        vm.RefreshMemory();
        await vm.RefreshTopMemoryAsync();
    }

    private void GoTweaks_Click(object sender, RoutedEventArgs e) => NavigateTo(1);
    private void GoDebloat_Click(object sender, RoutedEventArgs e) => NavigateTo(2);
    private void GoRevert_Click(object sender, RoutedEventArgs e) => NavigateTo(8);
    private void GoLog_Click(object sender, RoutedEventArgs e) => NavigateTo(9);

    private void NavigateTo(int index)
    {
        if (Window.GetWindow(this) is MainWindow window)
            window.SelectPage(index);
    }

    private void CleanMemory_Click(object sender, RoutedEventArgs e) => Vm?.CleanMemoryNow();

    private async void QuickRestore_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RunBusyAsync(x => x.CreateRestorePoint());
    }

    private async void QuickCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RunBusyAsync(x => x.ExecuteSystemAction("system.cleanup_temp"));
    }
}
