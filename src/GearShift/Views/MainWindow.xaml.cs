using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GearShift.Models;
using GearShift.Services;
using GearShift.ViewModels;

namespace GearShift.Views;

public partial class MainWindow : Window
{
    private const string WindowTitle = "GearShift";

    private readonly MainViewModel _vm = new();
    private readonly Dictionary<int, UserControl> _pages = new();
    private readonly DispatcherTimer _timer;
    private readonly bool _shotMode;
    private int _currentIndex = -1;
    private int _tickCount;
    private bool _tickRunning;
    private DateTime _tickStartedUtc;

    // El motor ya NO se inicia solo al abrir la ventana: es opt-in (botón «Iniciar motor» o
    // RunAtStartup). Así, por defecto, nada corre en segundo plano hasta que el usuario lo pide.
    public MainWindow(bool startEngine = false)
    {
        InitializeComponent();
        DataContext = _vm;

        _shotMode = Environment.GetCommandLineArgs()
            .Any(argument => argument.StartsWith("--ui-shot", StringComparison.OrdinalIgnoreCase));
        if (!_shotMode) RestorePlacement();

        StateChanged += (_, _) =>
        {
            UpdateMaximizeButtonToolTip();
            WindowIntegration.ApplyTheme(this, ThemeService.Current.IsLight);
        };

        ThemeService.ThemeChanged += OnThemeChanged;
        LocalizationService.LanguageChanged += OnLanguageChanged;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += async (_, _) => await OnTickAsync();
        _timer.Start();
        // Primer muestreo inmediato: Inicio no debe esperar 3 s para mostrar CPU y telemetría.
        _vm.RefreshV2TelemetryTick();

        // Siempre se abre en Inicio: la página GPU hace trabajo NVAPI y no debe cargarse sola.
        Navigate(0, animate: false);
        if (startEngine) _ = _vm.StartEngineAsync();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowIntegration.AttachMaximizedBoundsFix(this);
    }

    // ---------- Ubicación de la ventana ----------

    private void RestorePlacement()
    {
        var settings = _vm.Settings;
        var width = settings.WindowWidth;
        var height = settings.WindowHeight;

        if (settings.WindowLeft is { } left && settings.WindowTop is { } top && IsVisibleOnAnyScreen(left, top, width, height))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }

        Width = width;
        Height = height;
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Evita restaurar la ventana fuera de la pantalla (monitor desconectado, cambio de escala…).</summary>
    private static bool IsVisibleOnAnyScreen(double left, double top, double width, double height)
    {
        var virtualLeft = SystemParameters.VirtualScreenLeft;
        var virtualTop = SystemParameters.VirtualScreenTop;
        var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
        var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

        const double minVisible = 160;
        return left + width > virtualLeft + minVisible
            && left < virtualRight - minVisible
            && top >= virtualTop - 8
            && top + minVisible < virtualBottom;
    }

    private void SavePlacement()
    {
        if (_shotMode) return;
        var settings = _vm.Settings;
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;

        if (bounds.Width > 0 && bounds.Height > 0)
        {
            settings.WindowWidth = bounds.Width;
            settings.WindowHeight = bounds.Height;
            if (bounds.Left > SystemParameters.VirtualScreenLeft - bounds.Width
                && bounds.Top > SystemParameters.VirtualScreenTop - bounds.Height)
            {
                settings.WindowLeft = bounds.Left;
                settings.WindowTop = bounds.Top;
            }
        }

        settings.WindowMaximized = WindowState == WindowState.Maximized;
        // El arranque es siempre Inicio, incluso si el usuario cerró en otra página.
        settings.LastPage = 0;
        // SaveSettings usa el guardado diferido en segundo plano; no bloquea el cierre.
        _vm.SaveSettings(silent: true);
    }

    // ---------- Navegación ----------

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PageHost is null) return; // el XAML aún se está cargando
        if (NavList.SelectedItem is ListBoxItem { Tag: string rawIndex }
            && int.TryParse(rawIndex, out var index) && index != _currentIndex)
            Navigate(index);
    }

    private void Navigate(int index, bool animate = true)
    {
        if (PageHost is null) return;
        UpdatePageHeader(index);
        _currentIndex = index;
        if (!_pages.TryGetValue(index, out var page))
        {
            page = index switch
            {
                0 => new HomeView(),
                1 => new OptimizationsView(),
                2 => new ControlCenterView(),
                3 => new LatencyNetworkView(),
                4 => new MemoryCleanerView(),
                5 => new GpuView(),
                6 => new SettingsView(),
                _ => new HomeView()
            };
            page.DataContext = _vm;
            _pages[index] = page;
        }
        PageHost.Content = page;
        if (animate) PlayPageTransition();

        _ = LoadPageDataAsync(index);
    }

    /// <summary>Entrada suave de la página: respeta la preferencia de animaciones de Windows.</summary>
    private void PlayPageTransition()
    {
        if (!SystemParameters.ClientAreaAnimation || _shotMode) return;

        PageHost.Opacity = 0;
        PageHost.RenderTransform = new TranslateTransform(0, 8);
        var duration = TimeSpan.FromMilliseconds(170);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        PageHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, new Duration(duration)) { EasingFunction = ease });
        ((TranslateTransform)PageHost.RenderTransform).BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(8, 0, new Duration(duration)) { EasingFunction = ease });
    }

    private async System.Threading.Tasks.Task LoadPageDataAsync(int index)
    {
        switch (index)
        {
            case 0:
            case 4:
                _vm.RefreshMemory();
                await _vm.RefreshTopMemoryAsync();
                break;
            case 2:
                await _vm.RefreshProcessesAsync();
                break;
            case 3:
                await _vm.RefreshLatencyAndInterruptsAsync();
                break;
            case 5:
                await _vm.RefreshGpuAsync();
                break;
        }
    }

    /// <summary>Selecciona una página por índice (procedente de accesos directos o de la captura de diagnóstico).</summary>
    public void SelectPage(int index)
    {
        var item = NavList.Items.OfType<ListBoxItem>()
            .FirstOrDefault(candidate => candidate.Tag is string raw
                && int.TryParse(raw, out var pageIndex) && pageIndex == index);
        if (item is null) return;
        NavList.SelectedItem = item;
        UpdateLayout();
    }

    private void UpdatePageHeader(int index)
    {
        // El título y la descripción se generan en código, así que se resuelven al
        // cambiar de página y también cuando cambia el idioma en Ajustes.
        string L(string key, string fallback) => LocalizationService.T(key, fallback);

        var header = index switch
        {
            0 => (L("Str_Page_Home_Title", "Inicio"), L("Str_Page_Home_Desc", "Resumen, diagnóstico Autopilot y Benchmark A/B.")),
            1 => (L("Str_Page_Optimizations_Title", "Optimizaciones"), L("Str_Page_Optimizations_Desc", "Tweaks de Windows, debloat, Defender y restauración.")),
            2 => (L("Str_Page_Processes_Title", "Procesos y Motor"), L("Str_Page_Processes_Desc", "Procesos, topología CPU, Turbo, RevLimiter y arranque.")),
            3 => (L("Str_Page_Latency_Title", "Latencia y Red"), L("Str_Page_Latency_Desc", "Monitor DPC/ISR, Interrupt Affinity (MSI-X) y colas RSS.")),
            4 => (L("Str_Page_Memory_Title", "Memoria y Disco"), L("Str_Page_Memory_Desc", "RAM, vigilante Standby, limpieza y DirectStorage.")),
            5 => (L("Str_Page_Gpu_Title", "GPU NVIDIA"), L("Str_Page_Gpu_Desc", "Telemetría NVAPI, curvas V/F y NvAPI_DRS.")),
            6 => (L("Str_Page_Settings_Title", "Ajustes"), L("Str_Page_Settings_Desc", "Preferencias, perfiles JSON y registro de sesión.")),
            _ => (WindowTitle, L("Str_Page_Default_Desc", "Rendimiento y control de Windows."))
        };

        PageTitleText.Text = header.Item1;
        PageDescriptionText.Text = header.Item2;
    }

    // ---------- Atajos de teclado ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

        if (ctrl && e.Key is >= Key.D1 and <= Key.D7)
        {
            SelectPage(e.Key - Key.D1);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key is >= Key.NumPad1 and <= Key.NumPad7)
        {
            SelectPage(e.Key - Key.NumPad1);
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.F1:
                ShowShortcuts();
                e.Handled = true;
                break;
            case Key.F5:
                _ = RefreshCurrentPageAsync();
                e.Handled = true;
                break;
            case Key.F:
                if (ctrl && CurrentPage is IPageActions searchable)
                {
                    searchable.FocusSearch();
                    e.Handled = true;
                }
                break;
            case Key.L:
                if (ctrl)
                {
                    SelectPage(6);
                    if (CurrentPage is SettingsView sv) sv.OpenLogTab();
                    e.Handled = true;
                }
                break;
            case Key.M:
                if (ctrl)
                {
                    WindowState = WindowState.Minimized;
                    e.Handled = true;
                }
                break;
            case Key.Escape:
                if (CurrentPage is IPageActions page && page.ClearFilters())
                    e.Handled = true;
                break;
        }
    }

    private UserControl? CurrentPage => PageHost.Content as UserControl;

    // Todas las páginas implementan IPageActions: cada una decide qué recargar en F5.
    private async System.Threading.Tasks.Task RefreshCurrentPageAsync()
    {
        if (_vm.IsBusy) return;
        if (CurrentPage is IPageActions page) await page.RefreshAsync();
    }

    private void HelpHint_Click(object sender, MouseButtonEventArgs e) => ShowShortcuts();
    private void HelpButton_Click(object sender, RoutedEventArgs e) => ShowShortcuts();

    private void ShowShortcuts()
    {
        var dialog = new ShortcutsDialog { Owner = this };
        dialog.ShowDialog();
    }

    // ---------- Ciclo de vida ----------

    private void WindowMinimize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void WindowMaximizeRestore_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void WindowClose_Click(object sender, RoutedEventArgs e) => Close();

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        WindowIntegration.ApplyTheme(this, ThemeService.Current.IsLight);

        // Estado local del motor y del Turbo: es instantáneo, se muestra antes del escaneo.
        _vm.RefreshEngineStatus();
        _vm.RefreshTurboStatus();
        _vm.RefreshGameEngineStatus();
        _vm.RefreshResidentStatusFromEngine();

        // El escaneo inicial siempre se ejecuta al abrir la interfaz; no depende del estado previo de IsBusy.
        await _vm.RunBusyAsync(x => x.RefreshStates());

        _vm.RefreshMemory();
        // La telemetría GPU ya se lee una vez durante la inicialización. El sondeo periódico
        // solo continúa si la página GPU está visible o la curva del ventilador está activa.
        await _vm.RefreshTopMemoryAsync();
    }

    /// <summary>
    /// Un ciclo por tic, sin solapar trabajo: si el anterior sigue en curso (equipos lentos,
    /// muchas páginas abiertas) simplemente se descarta este.
    /// </summary>
    private async System.Threading.Tasks.Task OnTickAsync()
    {
        if (_tickRunning)
        {
            // Un controlador NVAPI bloqueado no debe dejar el ciclo marcado como ocupado para
            // siempre: se informa y se fuerza un reinicio del vigilante.
            if (DateTime.UtcNow - _tickStartedUtc > TimeSpan.FromSeconds(6))
            {
                _vm.AppendLog(LocalizationService.Tr("[UI] El ciclo anterior tardó demasiado; se reinicia el vigilante."), LogLevel.Warning);
                _tickRunning = false;
            }
            else return;
        }
        // Sin motor, la curva del ventilador depende de este tic: sigue aunque la ventana esté
        // minimizada u ocupada, porque el ventilador se queda fijo en el último nivel escrito.
        var paused = _vm.IsBusy || !IsVisible || WindowState == WindowState.Minimized;
        if (paused && !_vm.GpuFanCurveEnabled) return;

        _tickRunning = true;
        _tickStartedUtc = DateTime.UtcNow;
        try
        {
            if (paused)
            {
                _vm.RefreshEngineStatus();
                if (!_vm.EngineRunning) await TickGpuWithTimeoutAsync();
                return;
            }

            _tickCount++;
            _vm.RefreshEngineStatus();
            _vm.RefreshTurboStatus();
            _vm.RefreshGameEngineStatus();
            _vm.RefreshResidentStatusFromEngine();
            _vm.RefreshMemory();
            // La telemetría DPC/Standby solo se muestra en Inicio, Latencia y Memoria. No se
            // muestrea en las demás páginas: son llamadas nativas que no aportan nada allí.
            if (_currentIndex is 0 or 3 or 4) _vm.RefreshV2TelemetryTick();
            // Solo se sondea NVAPI si la página GPU está visible o si el motor no puede
            // mantener la curva del ventilador (modo de respaldo).
            if (_currentIndex == 5 || (_vm.GpuFanCurveEnabled && !_vm.EngineRunning))
                await TickGpuWithTimeoutAsync();
            if (_tickCount % 5 == 0 && _currentIndex is 0 or 4) await _vm.RefreshTopMemoryAsync();
            if (_currentIndex == 2) await _vm.RefreshProcessesAsync();
        }
        catch (Exception ex)
        {
            _vm.AppendLog(LocalizationService.Tr("[UI] Error al actualizar los datos: {0}", ex.Message), LogLevel.Warning);
        }
        finally
        {
            _tickRunning = false;
        }
    }

    private async System.Threading.Tasks.Task TickGpuWithTimeoutAsync()
    {
        var gpuTick = _vm.TickGpuAsync();
        if (await System.Threading.Tasks.Task.WhenAny(
                gpuTick, System.Threading.Tasks.Task.Delay(7000)) == gpuTick)
            await gpuTick;
        else
            _vm.AppendLog(LocalizationService.Tr("[GPU] El controlador no respondió en el ciclo de telemetría."), LogLevel.Warning);
    }

    private void OnThemeChanged()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            WindowIntegration.ApplyTheme(this, ThemeService.Current.IsLight);
            // Las páginas guardan pinceles en estilos propios: se recrean para tomar la paleta nueva.
            foreach (var page in _pages.Values) page.InvalidateVisual();
        }));
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_currentIndex >= 0) UpdatePageHeader(_currentIndex);
        UpdateMaximizeButtonToolTip();
    }

    private void UpdateMaximizeButtonToolTip()
    {
        MaximizeButton.ToolTip = WindowState == WindowState.Maximized
            ? LocalizationService.T("Str_MainWindow_022", "Restaurar")
            : LocalizationService.T("Str_MainWindow_010", "Maximizar");
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e) => SavePlacement();

    private void Window_Closed(object? sender, EventArgs e)
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        _timer.Stop();
        _vm.Dispose();
    }
}
