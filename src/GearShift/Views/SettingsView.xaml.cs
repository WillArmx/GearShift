using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GearShift.Services;
using GearShift.ViewModels;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class SettingsView : UserControl, IPageActions
{
    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => SyncThemeSelection();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    public void FocusSearch() { }
    public bool ClearFilters() => false;
    public Task RefreshAsync() => Task.CompletedTask;

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && sender is RadioButton { CommandParameter: string mode })
            vm.SetTheme(ThemeService.ParseMode(mode));
    }

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && sender is RadioButton { CommandParameter: string lang })
            vm.SetLanguage(lang);
    }

    private void SyncThemeSelection()
    {
        var theme = Vm?.Settings.Theme ?? "Dark";
        SystemThemeRadio.IsChecked = theme is not ("Light" or "Dark");
        DarkThemeRadio.IsChecked = theme == "Dark";
        LightThemeRadio.IsChecked = theme == "Light";

        var lang = LocalizationService.Normalize(Vm?.Settings.Language);
        EsLangRadio.IsChecked = lang == "es";
        EnLangRadio.IsChecked = lang == "en";
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.CheckForUpdatesAsync();
    }

    private void OpenRelease_Click(object sender, RoutedEventArgs e)
    {
        var url = Vm?.UpdateReleaseUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show(L.Tr("No se pudo abrir el enlace: {0}", ex.Message), L.Tr("Ajustes"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void StartEngine_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.StartEngineAsync();
    }

    private async void StopEngine_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.StopEngineAsync();
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Vm?.SaveSettings();

    private void SettingsSubTab_Changed(object sender, RoutedEventArgs e)
    {
        if (PrefsScroll is null || LogPanel is null) return;
        PrefsScroll.Visibility = TabPrefs.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LogPanel.Visibility = TabLog.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    public void OpenLogTab()
    {
        TabLog.IsChecked = true;
    }

    private void ExportProfile_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = L.Tr("Perfil GearShift (*.json)|*.json"),
            FileName = "gearshift-profile-v2.json"
        };
        if (dlg.ShowDialog() != true) return;
        var applied = vm.AllTweaks.Where(t => t.IsApplied).Select(t => t.Id);
        GearShift.Services.TelemetryAndBenchmarkService.ExportCommunityProfile(dlg.FileName, vm.Settings, applied);
        vm.StatusText = L.Tr("Perfil exportado en {0}", dlg.FileName);
    }

    private void AddTurboExe_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        Vm.AddCustomTurboExecutable(TurboExeBox.Text);
        TurboExeBox.Text = "";
    }

    private void RemoveTurboExe_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && sender is Button { Tag: string exe })
            vm.RemoveCustomTurboExecutable(exe);
    }

    private void OpenEngineLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.GetDirectoryName(EngineLog.LogPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            if (!File.Exists(EngineLog.LogPath))
                File.WriteAllText(EngineLog.LogPath, L.Tr("Todavía no hay eventos del motor.") + Environment.NewLine);
            Process.Start(new ProcessStartInfo(EngineLog.LogPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show(L.Tr("No se pudo abrir el registro del motor: {0}", ex.Message), L.Tr("Ajustes"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void ImportBackups_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = LocalizationService.T("Str_Settings_ImportBackupsTitle", "Elegir carpeta con respaldos"),
            Multiselect = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await vm.ImportBackupsAsync(dialog.FolderName);
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = AppDataPaths.UserDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show(L.Tr("No se pudo abrir la carpeta de datos: {0}", ex.Message), L.Tr("Ajustes"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Muestra la licencia embebida: el publish no necesita archivos junto al .exe.</summary>
    private void ViewFontLicense_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri("Assets/Fonts/Inter/LICENSE.txt", UriKind.Relative));
            if (resource is null)
            {
                ThemedMessageBox.Show(L.Tr("No se pudo cargar la licencia de la tipografía."), L.Tr("Ajustes"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            using var reader = new StreamReader(resource.Stream);
            var text = reader.ReadToEnd();

            var viewer = new Window
            {
                Title = L.Tr("Licencia · Inter (SIL Open Font License)"),
                Owner = Window.GetWindow(this),
                Width = 720,
                Height = 560,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = (System.Windows.Media.Brush)FindResource("BgBrush")
            };
            viewer.Content = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"),
                FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont"),
                FontSize = 12,
                Padding = new Thickness(18),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            viewer.ShowDialog();
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show(L.Tr("No se pudo mostrar la licencia: {0}", ex.Message), L.Tr("Ajustes"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
