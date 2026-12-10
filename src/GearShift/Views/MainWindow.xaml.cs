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

    public MainWindow(bool startEngine = true)
    {
        InitializeComponent();
        DataContext = _vm;

        _shotMode = Environment.GetCommandLineArgs()
            .Any(argument => argument.StartsWith("--ui-shot", StringComparison.OrdinalIgnoreCase));
        if (!_shotMode) RestorePlacement();

        StateChanged += (_, _) =>
        {
            MaximizeButton.ToolTip = WindowState == WindowState.Maximized ? "Restaurar" : "Maximizar";
            WindowIntegration.ApplyTheme(this, ThemeService.Current.IsLight);
        };

        ThemeService.ThemeChanged += OnThemeChanged;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += async (_, _) => await OnTickAsync();
        _timer.Start();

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
                1 => new TweaksView(),
                2 => new DebloatView(),
                3 => new ControlCenterView(),
                4 => new RamView(),
                5 => new GpuView(),
                6 => new CleanerView(),
                7 => new SettingsView(),
                8 => new RevertView(),
                9 => new LogView(),
                10 => new StartupView(),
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
            case 3:
                await _vm.RefreshProcessesAsync();
                break;
            case 5:
                await _vm.RefreshGpuAsync();
                break;
            case 10:
                await _vm.RefreshStartupAsync();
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
        var header = index switch
        {
            0 => ("Inicio", "Resumen del equipo y accesos rápidos."),
            1 => ("Tweaks", "Ajustes de Windows con estado real y reversión."),
            2 => ("Debloat", "Aplicaciones y componentes opcionales."),
            3 => ("Centro de control", "Procesos y recursos en tiempo real."),
            4 => ("Memoria RAM", "Memoria, presión y limpieza segura."),
            5 => ("GPU NVIDIA", "NVAPI: telemetría, relojes, voltaje y ventilador."),
            6 => ("Limpiador", "Cachés y archivos temporales."),
            7 => ("Ajustes", "Apariencia, motor y preferencias."),
            8 => ("Revertir", "Cambios con restauración disponible."),
            9 => ("Registro", "Historial de esta sesión."),
            10 => ("Arranque", "Programas que se abren al iniciar sesión, con reversión."),
            _ => (WindowTitle, "Rendimiento y control de Windows.")
        };

        PageTitleText.Text = header.Item1;
        PageDescriptionText.Text = header.Item2;
        PageNumberText.Text = $"{index + 1:00}";
    }

    // ---------- Atajos de teclado ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

        if (ctrl && e.Key is >= Key.D1 and <= Key.D9)
        {
            SelectPage(e.Key - Key.D1);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key is >= Key.NumPad1 and <= Key.NumPad9)
        {
            SelectPage(e.Key - Key.NumPad1);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key is Key.D0 or Key.NumPad0)
        {
            SelectPage(9);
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
                    SelectPage(9);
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

    private async System.Threading.Tasks.Task RefreshCurrentPageAsync()
    {
        if (_vm.IsBusy) return;
        if (CurrentPage is IPageActions page)
        {
            await page.RefreshAsync();
            return;
        }

        switch (_currentIndex)
        {
            case 0:
                _vm.RefreshMemory();
                break;
            case 3:
                await _vm.RefreshProcessesAsync();
                break;
            case 4:
                _vm.RefreshMemory();
                await _vm.RefreshTopMemoryAsync();
                break;
            case 5:
                await _vm.RefreshGpuAsync();
                break;
        }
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

        // El escaneo inicial siempre se ejecuta al abrir la interfaz; no depende del estado previo de IsBusy.
        await _vm.RunBusyAsync(x => x.RefreshStates());

        _vm.RefreshMemory();
        // La telemetría GPU ya se lee una vez durante la inicialización. El sondeo periódico
        // solo continúa si la página GPU está visible o la curva del ventilador está activa.
        await _vm.RefreshTopMemoryAsync();
        if (_currentIndex == 3) await _vm.RefreshProcessesAsync();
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
                _vm.AppendLog("[UI] El ciclo anterior tardó demasiado; se reinicia el vigilante.", LogLevel.Warning);
                _tickRunning = false;
            }
            else return;
        }
        if (_vm.IsBusy) return;
        if (!IsVisible || WindowState == WindowState.Minimized) return;

        _tickRunning = true;
        _tickStartedUtc = DateTime.UtcNow;
        try
        {
            _tickCount++;
            _vm.RefreshEngineStatus();
            _vm.RefreshTurboStatus();
            _vm.RefreshMemory();
            // Solo se sondea NVAPI si la página GPU está visible o si el motor no puede
            // mantener la curva del ventilador (modo de respaldo).
            if (_currentIndex == 5 || (_vm.GpuFanCurveEnabled && !_vm.EngineRunning))
            {
                var gpuTick = _vm.TickGpuAsync();
                if (await System.Threading.Tasks.Task.WhenAny(
                        gpuTick, System.Threading.Tasks.Task.Delay(7000)) == gpuTick)
                    await gpuTick;
                else
                    _vm.AppendLog("[GPU] El controlador no respondió en el ciclo de telemetría.", LogLevel.Warning);
            }
            if (_tickCount % 5 == 0) await _vm.RefreshTopMemoryAsync();
            if (_currentIndex == 3) await _vm.RefreshProcessesAsync();
        }
        catch (Exception ex)
        {
            _vm.AppendLog("[UI] Error al actualizar los datos: " + ex.Message, LogLevel.Warning);
        }
        finally
        {
            _tickRunning = false;
        }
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

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e) => SavePlacement();

    private void Window_Closed(object? sender, EventArgs e)
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        _timer.Stop();
        _vm.Dispose();
    }
}
