using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GearShift.Models;
using GearShift.ViewModels;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class ControlCenterView : UserControl, IPageActions
{
    public ControlCenterView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (ProcessGrid.Columns.Count > 2)
                ProcessGrid.Columns[2].SortDirection = ListSortDirection.Descending;
        };
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public bool ClearFilters()
    {
        if (Vm is not { } vm || string.IsNullOrWhiteSpace(vm.ProcessFilter)) return false;
        vm.ProcessFilter = "";
        return true;
    }

    public Task RefreshAsync() => Vm?.RefreshProcessesAsync() ?? Task.CompletedTask;

    private async void CcSubTab_Changed(object sender, RoutedEventArgs e)
    {
        if (ProcessesPanel is null || TurboProPanel is null || GamePanel is null || StartupPanel is null) return;
        ProcessesPanel.Visibility = TabProcesses.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TurboProPanel.Visibility = TabTurboPro.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        GamePanel.Visibility = TabGame.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        StartupPanel.Visibility = TabStartup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (TabGame.IsChecked == true && Vm is { } gameVm)
            gameVm.RefreshGameEngineStatus();
        if (TabStartup.IsChecked == true && Vm is { } vm)
            await vm.RefreshStartupAsync();
    }

    private void TopologyPreset_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { SelectedProcess: { } row } vm) return;
        if (sender is Button { Tag: string preset })
            vm.ApplyTopologyRuleToProcess(row, preset);
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        ClearFilters();
        e.Handled = true;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RefreshProcessesAsync();
    }

    private void ProcessGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => Vm?.LoadCoresForSelected();

    private void ApplyPriority_Click(object sender, RoutedEventArgs e) => Vm?.ApplyPriority();

    private void ApplyAffinity_Click(object sender, RoutedEventArgs e) => Vm?.ApplyAffinity();

    private void SaveRule_Click(object sender, RoutedEventArgs e) => Vm?.SaveProcessRule();

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ProcessRule rule } || Vm is not { } vm) return;
        vm.RemoveProcessRule(rule);
    }

    private void Suspend_Click(object sender, RoutedEventArgs e)
    {
        var selected = Vm?.SelectedProcess;
        if (selected is null) return;
        if (ThemedMessageBox.Show(L.Tr("¿Suspender {0} (PID {1})? La aplicación quedará congelada hasta que la reanudes.", selected.Name, selected.Id),
                "GearShift", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        Vm?.SuspendSelectedProcess();
    }

    private void Resume_Click(object sender, RoutedEventArgs e) => Vm?.ResumeSelectedProcess();

    private void TrimWorkingSet_Click(object sender, RoutedEventArgs e) => Vm?.TrimSelectedWorkingSet();

    private void OpenLocation_Click(object sender, RoutedEventArgs e) => Vm?.OpenSelectedProcessLocation();

    private void RestoreGameGuard_Click(object sender, RoutedEventArgs e) => Vm?.RestoreGameGuard();

    private void KillProcess_Click(object sender, RoutedEventArgs e)
    {
        var selected = Vm?.SelectedProcess;
        if (selected is null) return;
        if (ThemedMessageBox.Show(L.Tr("¿Finalizar {0} (PID {1}) y sus procesos secundarios? Se perderán los datos sin guardar.", selected.Name, selected.Id),
                "GearShift", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        Vm?.KillSelectedProcess();
    }
}
