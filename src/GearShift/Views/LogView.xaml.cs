using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using GearShift.Services;
using GearShift.ViewModels;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class LogView : UserControl, IPageActions
{
    public LogView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => HookAutoScroll();
        Loaded += (_, _) =>
        {
            SyncLevelSelection();
            ScrollToEnd();
        };
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void HookAutoScroll()
    {
        if (Vm is not { } vm) return;
        vm.LogEntries.CollectionChanged -= OnLogChanged;
        vm.LogEntries.CollectionChanged += OnLogChanged;
    }

    private void OnLogChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (Vm?.LogAutoScroll == true) ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        if (LogList.Items.Count == 0) return;
        LogList.ScrollIntoView(LogList.Items[^1]);
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public bool ClearFilters()
    {
        if (Vm is not { } vm) return false;
        var hadFilter = !string.IsNullOrWhiteSpace(vm.LogSearchText) || vm.LogLevelFilter != "Todos";
        vm.LogSearchText = "";
        vm.LogLevelFilter = "Todos";
        TodosLevelRadio.IsChecked = true;
        return hadFilter;
    }

    public Task RefreshAsync()
    {
        Vm?.AppendLog("Registro actualizado manualmente.");
        ScrollToEnd();
        return Task.CompletedTask;
    }

    private void Level_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && sender is RadioButton { CommandParameter: string level })
            Vm.LogLevelFilter = level;
    }

    private void SyncLevelSelection()
    {
        var level = Vm?.LogLevelFilter ?? "Todos";
        TodosLevelRadio.IsChecked = level == "Todos";
        InfoLevelRadio.IsChecked = level == "Información";
        WarningLevelRadio.IsChecked = level == "Avisos";
        ErrorLevelRadio.IsChecked = level == "Errores";
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e) => ClearFilters();

    private void OpenCrashLog_Click(object sender, RoutedEventArgs e)
    {
        var crashPath = Path.Combine(AppDataPaths.UserDirectory, "crash.log");
        if (!File.Exists(crashPath))
        {
            ThemedMessageBox.Show(
                LocalizationService.T("Str_Log_NoCrashBody", "No existe ningún archivo crash.log en la carpeta de datos todavía."),
                LocalizationService.T("Str_Log_NoCrashTitle", "Sin fallos registrados"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(crashPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show(L.Tr("No se pudo abrir crash.log: {0}", ex.Message), L.Tr("Registro"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var content = Vm?.FilteredLogText ?? "";
        if (string.IsNullOrWhiteSpace(content)) return;

        try
        {
            Clipboard.SetText(content);
            Vm?.AppendLog("Registro copiado al portapapeles.");
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show(L.Tr("No se pudo copiar el registro: {0}", ex.Message),
                L.Tr("Registro"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var content = Vm?.FilteredLogText ?? "";
        if (string.IsNullOrWhiteSpace(content))
        {
            ThemedMessageBox.Show(L.Tr("No hay eventos que guardar con el filtro actual."), L.Tr("Registro"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = L.Tr("Guardar registro de actividad"),
            FileName = $"gearshift-log-{DateTime.Now:yyyyMMdd-HHmm}.txt",
            Filter = L.Tr("Archivo de texto (*.txt)|*.txt|Todos los archivos (*.*)|*.*"),
            DefaultExt = ".txt",
            AddExtension = true
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, content + Environment.NewLine);
            Vm?.AppendLog(L.Tr("Registro guardado en {0}.", dialog.FileName));
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show(L.Tr("No se pudo guardar el registro: {0}", ex.Message), L.Tr("Registro"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (vm.LogEntries.Count == 0) return;

        var confirm = ThemedMessageBox.Show(
            L.Tr("Se van a borrar {0} eventos de esta sesión. Las acciones ya aplicadas no cambian.\n\n¿Vaciar el registro?", vm.LogEntries.Count),
            L.Tr("Vaciar registro"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm == MessageBoxResult.Yes) vm.ClearLog();
    }

    /// <summary>Ctrl+F y Escape funcionan igual dentro del cuadro de búsqueda.</summary>
    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { ClearFilters(); e.Handled = true; }
    }
}
