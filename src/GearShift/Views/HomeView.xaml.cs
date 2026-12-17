using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GearShift.Models;
using GearShift.ViewModels;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class HomeView : UserControl, IPageActions
{
    public HomeView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            HomeScrollViewer.ScrollToTop();
            UpdateAdaptiveLayout();
            if (Vm is { AutopilotReport: null } vm)
                await vm.RunAutopilotDiagnosticAsync();
        };
        HomeScrollViewer.SizeChanged += (_, _) => UpdateAdaptiveLayout();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void UpdateAdaptiveLayout()
    {
        if (RecentActivityPanel is null) return;
        // En pantallas bajas se priorizan las acciones principales; en una ventana alta
        // la actividad aprovecha el espacio sin introducir una segunda navegación.
        RecentActivityPanel.Visibility = HomeScrollViewer.ViewportHeight >= 650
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

    private void GoTweaks_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window)
        {
            window.SelectPage(1);
            if (window.FindName("PageHost") is ContentControl { Content: OptimizationsView opt })
                opt.OpenSubTab(0);
        }
    }

    private void GoDebloat_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window)
        {
            window.SelectPage(1);
            if (window.FindName("PageHost") is ContentControl { Content: OptimizationsView opt })
                opt.OpenSubTab(1);
        }
    }

    private void GoRevert_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window)
        {
            window.SelectPage(1);
            if (window.FindName("PageHost") is ContentControl { Content: OptimizationsView opt })
                opt.OpenSubTab(2);
        }
    }

    private void GoLog_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window)
        {
            window.SelectPage(6);
            if (window.FindName("PageHost") is ContentControl { Content: SettingsView sv })
                sv.OpenLogTab();
        }
    }

    private void SubTab_Changed(object sender, RoutedEventArgs e)
    {
        if (HomeScrollViewer is null || TelemetryPanel is null) return;
        HomeScrollViewer.Visibility = TabSummary.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TelemetryPanel.Visibility = TabTelemetry.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (TabTelemetry.IsChecked == true) Vm?.RefreshV2TelemetryTick();
    }

    private async void RunAutopilot_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RunAutopilotDiagnosticAsync();
    }

    private async void ApplyAutopilot_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { IsBusy: false } vm) return;
        if (vm.AutopilotReport is null)
        {
            await vm.RunAutopilotDiagnosticAsync();
            ThemedMessageBox.Show(
                string.IsNullOrWhiteSpace(vm.StatusText)
                    ? L.Tr("No se pudo completar el diagnóstico. Inténtalo de nuevo cuando no haya un juego abierto.")
                    : vm.StatusText,
                L.Tr("Autopilot"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var (pending, profileName) = vm.PreviewAutopilotProfile();
        if (pending == 0)
        {
            vm.ClearSelection();
            ThemedMessageBox.Show(
                L.Tr("Tu equipo ya tiene todos los ajustes del perfil «{0}» aplicados.", L.Tr(profileName)),
                L.Tr("Autopilot"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var answer = ThemedMessageBox.Show(
            L.Tr("Se aplicarán {0} ajustes recomendados del perfil «{1}».\n\nCada cambio guarda un respaldo automático para que puedas revertirlo cuando quieras.", pending, L.Tr(profileName)),
            L.Tr("Aplicar optimización recomendada"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.Yes);
        if (answer != MessageBoxResult.Yes)
        {
            // PreviewAutopilotProfile ya marcó los ajustes; al cancelar no debe quedar selección.
            vm.ClearSelection();
            return;
        }

        var (ok, fail) = await vm.ApplyAutopilotProfileAsync();
        if (fail > 0)
        {
            ThemedMessageBox.Show(
                L.Tr("Se aplicaron {0} ajustes correctamente y {1} no pudieron aplicarse. Revisa el registro para más detalles.", ok, fail),
                L.Tr("Optimización completada con avisos"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void RefreshTelemetry_Click(object sender, RoutedEventArgs e) => Vm?.RefreshV2TelemetryTick();

    private async void BenchBefore_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.StartBenchmarkCaptureAsync(isAfter: false);
    }

    private async void BenchAfter_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.StartBenchmarkCaptureAsync(isAfter: true);
    }

    private async void MeasureTimerHome_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RunTimerMeasureAsync();
    }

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
        if (Vm is { } vm) await vm.QuickCleanTempAsync();
    }

    private async void UndoAll_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { IsBusy: false } vm) return;

        var parts = new List<string>();
        if (vm.RevertibleCount > 0) parts.Add(L.Tr("{0} ajustes con respaldo", vm.RevertibleCount));
        if (vm.HasGpuChanges) parts.Add(L.Tr("los ajustes de GPU"));
        if (vm.HasStartupBackup) parts.Add(L.Tr("las entradas de inicio"));

        if (parts.Count == 0)
        {
            vm.AppendLog("No hay cambios que deshacer.", LogLevel.Warning);
            return;
        }

        var answer = ThemedMessageBox.Show(
            L.Tr("Se restaurará el estado anterior de {0}.\n\nEl motor en segundo plano se detendrá. Las aplicaciones desinstaladas desde Debloat no se recuperan aquí.\n\n¿Deshacer todo?", string.Join(", ", parts)),
            L.Tr("Deshacer todos los cambios"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        var (summary, complete) = await vm.UndoEverythingAsync();
        ThemedMessageBox.Show(summary,
            complete ? L.Tr("Deshacer completado") : L.Tr("Deshacer incompleto"),
            MessageBoxButton.OK,
            complete ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
}
