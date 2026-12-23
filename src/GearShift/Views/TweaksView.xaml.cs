using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GearShift.Models;
using GearShift.ViewModels;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class TweaksView : UserControl, IPageActions
{
    public TweaksView() => InitializeComponent();

    private MainViewModel? Vm => DataContext as MainViewModel;

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public bool ClearFilters()
    {
        if (Vm is not { } vm) return false;
        var hadFilter = !string.IsNullOrWhiteSpace(vm.TweakSearchText)
            || vm.SelectedCategory != "Todos"
            || vm.SelectedRiskFilter != "Todos los niveles"
            || vm.SelectedTweakStateFilter != "Todos los estados";

        vm.TweakSearchText = "";
        vm.SelectedCategory = "Todos";
        vm.SelectedRiskFilter = "Todos los niveles";
        vm.SelectedTweakStateFilter = "Todos los estados";
        return hadFilter;
    }

    public Task RefreshAsync() => Vm is { } vm ? vm.RunBusyAsync(x => x.RefreshStates()) : Task.CompletedTask;

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        ClearFilters();
        e.Handled = true;
    }

    private void Profile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { CommandParameter: string name }
            && Enum.TryParse<ProfileKind>(name, ignoreCase: true, out var kind))
            Vm?.ApplyProfile(kind);
    }

    private void SelectRecommended_Click(object sender, RoutedEventArgs e) => Vm?.SelectRecommended();
    private void SelectVisible_Click(object sender, RoutedEventArgs e) => Vm?.SelectVisibleTweaks();
    private void ClearVisible_Click(object sender, RoutedEventArgs e) => Vm?.ClearVisibleTweaks();
    private void ClearSelection_Click(object sender, RoutedEventArgs e) => Vm?.ClearSelection();

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.TweakSearchText = "";
        SearchBox.Focus();
    }

    private void ResetFilters_Click(object sender, RoutedEventArgs e) => ClearFilters();

    private void TweakRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && (HasAncestor<CheckBox>(source) || HasAncestor<ComboBox>(source)))
            return;
        if (sender is FrameworkElement { DataContext: Tweak tweak } && tweak.CanApply)
        {
            tweak.IsSelected = !tweak.IsSelected;
            e.Handled = true;
        }
    }

    private static bool HasAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    // El view model se captura en el hilo de UI y se pasa como argumento: leer DataContext
    // (o esta propiedad Vm) dentro del delegado de RunBusyAsync lo haría en el subproceso
    // de trabajo y WPF cerraría la aplicación.
    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RunBusyAsync(x => x.RefreshStates());
    }

    private async void RestorePoint_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RunBusyAsync(x => x.CreateRestorePoint());
    }

    private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;

        var answer = ThemedMessageBox.Show(
            L.Tr("Se cerrarán y volverán a abrirse el Explorador y la barra de tareas para aplicar los cambios de apariencia.\n\n¿Deseas continuar?"),
            L.Tr("Reiniciar Explorador"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        await vm.RunBusyAsync(x => x.RestartExplorer());
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var count = vm.AllTweaks.Count(t => t.Category != TweakCategory.Debloat && t.IsSelected && t.CanApply);
        if (count == 0)
        {
            vm.AppendLog("No hay tweaks seleccionados para aplicar.", LogLevel.Warning);
            return;
        }

        var answer = ThemedMessageBox.Show(
            L.Tr("Se aplicarán {0} ajustes seleccionados. Los cambios de registro guardan antes el estado original.\n\n¿Deseas continuar?", count),
            L.Tr("Confirmar cambios"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        await vm.RunBusyAsync(x =>
        {
            var result = x.ApplySelected();
            if (result is { ok: 0, fail: 0 })
                x.AppendLog("No hay tweaks seleccionados para aplicar.");
        });
    }
}
