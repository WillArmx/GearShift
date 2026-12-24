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

public partial class DebloatView : UserControl, IPageActions
{
    public DebloatView() => InitializeComponent();

    private MainViewModel? Vm => DataContext as MainViewModel;

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public bool ClearFilters()
    {
        if (Vm is not { } vm) return false;
        var hadFilter = !string.IsNullOrWhiteSpace(vm.DebloatSearchText)
            || vm.SelectedDebloatStateFilter != "Todos los estados";
        vm.DebloatSearchText = "";
        vm.SelectedDebloatStateFilter = "Todos los estados";
        return hadFilter;
    }

    public Task RefreshAsync() => Vm is { } vm ? vm.RunBusyAsync(x => x.RefreshStates()) : Task.CompletedTask;

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        ClearFilters();
        e.Handled = true;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => Vm?.SelectAllDebloat();
    private void ClearSelection_Click(object sender, RoutedEventArgs e) => Vm?.ClearDebloatSelection();

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.DebloatSearchText = "";
        SearchBox.Focus();
    }

    private void DebloatRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && HasAncestor<CheckBox>(source))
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

    private void Profile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { CommandParameter: string name }
            && Enum.TryParse<DebloatProfileKind>(name, ignoreCase: true, out var kind))
            Vm?.ApplyDebloatProfile(kind);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RunBusyAsync(x => x.RefreshStates());
    }

    private async void RestorePoint_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RunBusyAsync(x => x.CreateRestorePoint());
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;

        var selectedCount = vm.AllTweaks.Count(t =>
            t.Category == TweakCategory.Debloat && t.IsSelected && t.CanApply);
        if (selectedCount == 0)
        {
            vm.AppendLog("No hay operaciones Debloat seleccionadas.", LogLevel.Warning);
            return;
        }

        var answer = ThemedMessageBox.Show(
            L.Tr("Se procesarán {0} componentes seleccionados. Esto puede desinstalar aplicaciones, retirar servicios o bloquear sincronización.\n\nLas desinstalaciones no tienen reversión automática. ¿Deseas continuar?", selectedCount),
            L.Tr("Confirmar desinstalación Debloat"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes) return;
        await vm.RunBusyAsync(x => x.ApplyDebloatSelected());
    }
}
