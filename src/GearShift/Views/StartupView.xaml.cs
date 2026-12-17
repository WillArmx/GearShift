using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GearShift.Models;
using GearShift.ViewModels;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class StartupView : UserControl, IPageActions
{
    public StartupView() => InitializeComponent();

    private MainViewModel? Vm => DataContext as MainViewModel;

    public void FocusSearch() { }

    public bool ClearFilters() => false;

    public Task RefreshAsync() => Vm is { } vm ? vm.RefreshStartupAsync() : Task.CompletedTask;

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RefreshStartupAsync();
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var answer = ThemedMessageBox.Show(
            L.Tr("Se devolverán a su estado original todas las entradas de inicio que GearShift haya cambiado.\n\n¿Deseas continuar?"),
            L.Tr("Restaurar programas de inicio"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        vm.RestoreStartup();
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not StartupApp app) return;
        Vm?.SetStartupEnabled(app, !app.IsEnabled);
    }
}
