using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GearShift.ViewModels;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class CleanerView : UserControl, IPageActions
{
    public CleanerView() => InitializeComponent();

    private MainViewModel? Vm => DataContext as MainViewModel;

    public void FocusSearch() { }
    public bool ClearFilters() => false;

    public Task RefreshAsync()
    {
        // F5 en esta página equivale a Analizar: recalcula el espacio recuperable.
        Vm?.ScanCleanerNow();
        return Task.CompletedTask;
    }

    private void ScanNow_Click(object sender, RoutedEventArgs e) => Vm?.ScanCleanerNow();

    private void CleanNow_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var selected = vm.CleanerCategories.Count;
        var answer = ThemedMessageBox.Show(
            selected > 0
                ? L.Tr("Se limpiarán las categorías del análisis actual. Los documentos personales no se tocan.\n\n¿Continuar?")
                : L.Tr("Se limpiarán las categorías marcadas. Analizar antes muestra el espacio real recuperable.\n\n¿Continuar?"),
            L.Tr("Confirmar limpieza"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) vm.CleanNow();
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Vm?.SaveSettings();
}
