using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GearShift.Models;
using GearShift.ViewModels;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class RevertView : UserControl, IPageActions
{
    public RevertView() => InitializeComponent();

    private MainViewModel? Vm => DataContext as MainViewModel;

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public bool ClearFilters()
    {
        if (Vm is not { } vm) return false;
        var hadFilter = !string.IsNullOrWhiteSpace(vm.RevertSearchText);
        vm.RevertSearchText = "";
        return hadFilter;
    }

    public Task RefreshAsync() => Vm is { } vm ? vm.RunBusyAsync(x => x.RefreshStates()) : Task.CompletedTask;

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        ClearFilters();
        e.Handled = true;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => Vm?.SelectAllRevertible();
    private void ClearSelection_Click(object sender, RoutedEventArgs e) => Vm?.ClearRevertSelection();

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.RevertSearchText = "";
        SearchBox.Focus();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RunBusyAsync(x => x.RefreshStates());
    }

    private async void Revert_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;

        var count = vm.AllTweaks.Count(t => t.CanRevert && t.IsSelected);
        if (count == 0)
        {
            vm.AppendLog("No hay cambios reversibles seleccionados.", LogLevel.Warning);
            return;
        }

        var answer = ThemedMessageBox.Show(
            L.Tr("Se restaurará la configuración anterior de {0} cambios seleccionados. ¿Deseas continuar?", count),
            L.Tr("Confirmar reversión"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;
        await vm.RunBusyAsync(x => x.RevertSelected());
    }
}
