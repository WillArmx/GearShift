using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GearShift.Models;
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

    private async void UndoAll_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { IsBusy: false } vm) return;

        var parts = new List<string>();
        if (vm.RevertibleCount > 0) parts.Add($"{vm.RevertibleCount} ajustes con respaldo");
        if (vm.HasGpuChanges) parts.Add("los ajustes de GPU");
        if (vm.HasStartupBackup) parts.Add("las entradas de inicio");

        if (parts.Count == 0)
        {
            vm.AppendLog("No hay cambios que deshacer.", LogLevel.Warning);
            return;
        }

        var answer = ThemedMessageBox.Show(
            "Se restaurará el estado anterior de " + string.Join(", ", parts) + ".\n\n"
                + "El motor en segundo plano se detendrá. Las aplicaciones desinstaladas desde "
                + "Debloat no se recuperan aquí.\n\n¿Deshacer todo?",
            "Deshacer todos los cambios",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        var (summary, complete) = await vm.UndoEverythingAsync();
        ThemedMessageBox.Show(summary,
            complete ? "Deshacer completado" : "Deshacer incompleto",
            MessageBoxButton.OK,
            complete ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
}
