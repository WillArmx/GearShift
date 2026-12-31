using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GearShift.Services;
using GearShift.Views;

namespace GearShift;

public partial class App : Application
{
    private const string UiMutexName = @"Local\GearShiftUi";
    private EngineService? _engine;
    private EventWaitHandle? _engineStopEvent;
    private Thread? _engineStopThread;
    private bool _engineMode;
    private Mutex? _uiMutex;

    public App()
    {
        // Si la UI explota con un error no controlado, el proceso se cierra de golpe.
        // Lo registramos, le avisamos al usuario y lo marcamos como manejado para que la app siga viva.
        DispatcherUnhandledException += (_, e) =>
        {
            LogCrash(e.Exception);
            if (!_engineMode)
            {
                try
                {
                    MessageBox.Show(
                        LocalizationService.Tr("Ocurrió un error inesperado. Los cambios ya aplicados no se pierden.\n\n{0}", e.Exception.Message),
                        "GearShift",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                catch { }
            }
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash(e.Exception);
            e.SetObserved();
        };
    }

    private static bool _bindingTraceEnabled;

    /// <summary>
    /// Escribe en «binding-errors.log» los avisos de enlace de WPF. Solo se activa con
    /// GEARSHIFT_UI_DIAG_DIR (diagnóstico) o en el modo de captura de pantallas.
    /// </summary>
    private static void EnableBindingDiagnostics(string directory)
    {
        if (_bindingTraceEnabled) return;
        try
        {
            Directory.CreateDirectory(directory);
            var listener = new TextWriterTraceListener(Path.Combine(directory, "binding-errors.log"));
            // La cabecera crea el archivo aunque no haya avisos: así se distingue «sin errores»
            // de «diagnóstico no activo».
            listener.WriteLine($"[{DateTime.Now:O}] Diagnóstico de enlaces WPF activo (nivel Warning).");
            listener.Flush();
            PresentationTraceSources.Refresh();
            var source = PresentationTraceSources.DataBindingSource;
            source.Listeners.Add(listener);
            source.Switch.Level = SourceLevels.Warning;
            Trace.AutoFlush = true;
            _bindingTraceEnabled = true;
        }
        catch { }
    }

    private static void LogCrash(Exception? ex)
    {
        if (ex is null) return;
        try
        {
            var dir = AppDataPaths.UserDirectory;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "crash.log");
            var file = new FileInfo(path);
            if (file.Exists && file.Length > 256 * 1024)
            {
                var previous = Path.Combine(dir, "crash.previous.log");
                if (File.Exists(previous)) File.Delete(previous);
                File.Move(path, previous);
            }
            File.AppendAllText(path, $"{DateTime.Now:O}\n{ex}\n\n");
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Los StringFormat de los bindings usan el idioma del XAML (en-US) y el código usa la
        // cultura del sistema: los importes se veían con separadores distintos. Se unifican.
        try
        {
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            FrameworkElement.LanguageProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage(culture.IetfLanguageTag)));
        }
        catch { }

        // Detecta el modo de entrega (portátil / instalado) antes de cualquier servicio
        // que dependa de la ubicación de la configuración o del motor residente.
        AppMode.Initialize(e.Args);
        if (!AppDataPaths.SecureSharedDirectory())
        {
            if (!e.Args.Contains("--engine", StringComparer.OrdinalIgnoreCase))
                MessageBox.Show(LocalizationService.Tr("La carpeta de datos {0} no es de confianza (es un enlace o tiene permisos ajenos) y no se pudo reemplazar. GearShift no la usará por seguridad: elimínala y vuelve a abrir la aplicación.",
                    AppDataPaths.SharedDirectory), "GearShift", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(8);
            return;
        }

        // Diagnóstico opcional: registra los errores de enlace de WPF en un archivo.
        var diagnosticDirectory = Environment.GetEnvironmentVariable("GEARSHIFT_UI_DIAG_DIR");
        if (!string.IsNullOrWhiteSpace(diagnosticDirectory))
            EnableBindingDiagnostics(diagnosticDirectory);

        // El desinstalador ejecuta una preparación silenciosa ANTES de borrar el programa.
        // --revert-tweaks se conserva como alias compatible con instaladores anteriores.
        var uninstallFull = e.Args.Any(a =>
            a.Equals("--uninstall-full", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--revert-tweaks", StringComparison.OrdinalIgnoreCase));
        var uninstallKeep = e.Args.Any(a => a.Equals("--uninstall-keep", StringComparison.OrdinalIgnoreCase));
        if (uninstallFull || uninstallKeep)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = UninstallAndExitAsync(uninstallFull);
            return;
        }

        if (e.Args.Any(a => a.Equals("--engine", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _engineMode = true;
            // Apagar o reiniciar Windows es un cierre ordenado, aunque el proceso termine enseguida.
            SessionEnding += (_, _) => { try { _engine?.MarkCleanStop(); } catch { } };
            StartEngineMode(!e.Args.Contains(EngineLauncher.StartedFromUiArgument, StringComparer.OrdinalIgnoreCase));
            return;
        }

        var isShot = e.Args.Any(a => a.StartsWith("--ui-shot", StringComparison.OrdinalIgnoreCase));
        if (!isShot && !AcquireUiMutex())
        {
            WindowIntegration.ActivateExistingWindow("GearShift");
            Shutdown();
            return;
        }

        // El tema se aplica antes de crear la primera ventana para que no haya destello de color.
        ApplyStartupTheme(e.Args);
        ThemeService.StartWatching();

        var shot = e.Args.FirstOrDefault(a => a.StartsWith("--ui-shot=", StringComparison.OrdinalIgnoreCase));
        if (shot is not null)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunShotMode(shot["--ui-shot=".Length..]);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private static void ApplyStartupTheme(string[] args)
    {
        var settings = new SettingsService().Current;
        var overrideArg = args.FirstOrDefault(a => a.StartsWith("--theme=", StringComparison.OrdinalIgnoreCase));
        var mode = overrideArg is null
            ? ThemeService.ParseMode(settings.Theme)
            : overrideArg["--theme=".Length..].ToLowerInvariant() switch
            {
                // Se califica el tipo: .NET 11 añade también System.Windows.Application.ThemeMode.
                "light" or "claro" => GearShift.Services.ThemeMode.Light,
                "dark" or "oscuro" => GearShift.Services.ThemeMode.Dark,
                _ => GearShift.Services.ThemeMode.Auto
            };
        ThemeService.Apply(mode, settings.FollowSystemAccent);
    }

    private bool AcquireUiMutex()
    {
        try
        {
            _uiMutex = new Mutex(true, UiMutexName, out var createdNew);
            if (createdNew) return true;
            _uiMutex.Dispose();
            _uiMutex = null;
            return false;
        }
        catch
        {
            return true; // ante la duda, permitir abrir la interfaz
        }
    }

    /// <summary>Captura cada página renderizando solo la ventana de la app (diagnóstico de UI).</summary>
    private async Task RunShotMode(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            EnableBindingDiagnostics(directory);
            var width = ReadShotDimension("--ui-shot-width=", "GEARSHIFT_UI_SHOT_WIDTH", "", 1320);
            var height = ReadShotDimension("--ui-shot-height=", "GEARSHIFT_UI_SHOT_HEIGHT", "", 820);
            var maximize = Environment.GetCommandLineArgs().Any(argument =>
                string.Equals(argument, "--ui-shot-maximized", StringComparison.OrdinalIgnoreCase))
                || string.Equals(Environment.GetEnvironmentVariable("GEARSHIFT_UI_SHOT_MAXIMIZED"), "1",
                    StringComparison.Ordinal);
            var window = new MainWindow(startEngine: false) { Width = width, Height = height };
            if (maximize) window.WindowState = WindowState.Maximized;
            MainWindow = window;
            window.Show();
            if (maximize) window.WindowState = WindowState.Maximized;
            await Task.Delay(2600);

            if (window.Content is FrameworkElement content)
            {
                var dpi = VisualTreeHelper.GetDpi(content);
                File.WriteAllText(Path.Combine(directory, "layout-dimensions.txt"),
                    $"Requested={width:0}x{height:0}; Maximized={maximize}; " +
                    $"Window={window.ActualWidth:0}x{window.ActualHeight:0}; " +
                    $"Client={content.ActualWidth:0}x{content.ActualHeight:0}; " +
                    $"Theme={(ThemeService.Current.IsLight ? "light" : "dark")}; " +
                    $"Accent={ThemeService.Current.Accent}; " +
                    $"DPI={dpi.DpiScaleX:0.##}x{dpi.DpiScaleY:0.##}");
            }

            for (int i = 0; i < 7; i++)
            {
                window.SelectPage(i);
                await Task.Delay(400);
                window.UpdateLayout();
                if (i == 5 && window.Content is DependencyObject root)
                {
                    SaveWindow(window, Path.Combine(directory, "page-5-top.png"));
                    // Diagnóstico de la página GPU: desplazar hasta la perilla inferior.
                    var scroller = FindScrollViewer(root);
                    if (scroller is not null)
                    {
                        scroller.ScrollToEnd();
                        window.UpdateLayout();
                        await Task.Delay(250);
                    }
                }
                SaveWindow(window, Path.Combine(directory, $"page-{i}.png"));
            }

            // Lista de Tweaks desplazada al final: ahí aparecen los ajustes Moderado y Avanzado.
            window.SelectPage(1);
            await Task.Delay(400);
            window.UpdateLayout();
            if (window.Content is DependencyObject tweaksRoot && FindScrollViewer(tweaksRoot) is { } tweaksScroller)
            {
                tweaksScroller.ScrollToVerticalOffset(tweaksScroller.ScrollableHeight * 0.6);
                window.UpdateLayout();
                await Task.Delay(250);
                SaveWindow(window, Path.Combine(directory, "page-1-risk.png"));
            }

            // Subpestañas secundarias: cada una tiene su propio estado vacío, tabla o acciones.
            window.SelectPage(0);
            await Task.Delay(350);
            if (await SelectSubTabAsync(window, "TabTelemetry"))
                SaveWindow(window, Path.Combine(directory, "page-0-telemetry.png"));

            window.SelectPage(1);
            await Task.Delay(350);
            if (await SelectSubTabAsync(window, "TabDebloat"))
                SaveWindow(window, Path.Combine(directory, "page-1-debloat.png"));
            if (await SelectSubTabAsync(window, "TabRevert"))
                SaveWindow(window, Path.Combine(directory, "page-1-revert.png"));

            window.SelectPage(2);
            await Task.Delay(350);
            foreach (var (tab, file) in new[]
            {
                ("TabTurboPro", "page-2-turbo.png"),
                ("TabGame", "page-2-game.png"),
                ("TabStartup", "page-2-startup.png")
            })
                if (await SelectSubTabAsync(window, tab))
                    SaveWindow(window, Path.Combine(directory, file));
            if (await SelectSubTabAsync(window, "TabGame")
                && FindNamed<GameEngineView>(window, "GamePanel") is { } gamePanel
                && FindNamed<ScrollViewer>(gamePanel, "PageScroll") is { } gameScroll)
            {
                gameScroll.ScrollToEnd();
                await Task.Delay(250);
                window.UpdateLayout();
                SaveWindow(window, Path.Combine(directory, "page-2-game-bottom.png"));
                gameScroll.ScrollToTop();
            }
            if (await SelectSubTabAsync(window, "TabProcesses")
                && FindNamed<DataGrid>(window, "ProcessGrid") is { } processGrid && processGrid.Items.Count > 0)
            {
                processGrid.SelectedIndex = 0;
                await Task.Delay(300);
                window.UpdateLayout();
                SaveWindow(window, Path.Combine(directory, "page-2-selected.png"));
            }

            window.SelectPage(3);
            await Task.Delay(350);
            foreach (var (tab, file) in new[]
            {
                ("TabIrq", "page-3-irq.png"),
                ("TabRss", "page-3-rss.png")
            })
                if (await SelectSubTabAsync(window, tab))
                    SaveWindow(window, Path.Combine(directory, file));

            window.SelectPage(4);
            await Task.Delay(350);
            if (await SelectSubTabAsync(window, "TabCleaner"))
                SaveWindow(window, Path.Combine(directory, "page-4-cleaner.png"));

            window.SelectPage(5);
            await Task.Delay(350);
            if (await SelectSubTabAsync(window, "TabNvDrs"))
                SaveWindow(window, Path.Combine(directory, "page-5-drs.png"));

            window.SelectPage(6);
            await Task.Delay(350);
            if (await SelectSubTabAsync(window, "TabLog"))
                SaveWindow(window, Path.Combine(directory, "page-6-log.png"));
            if (await SelectSubTabAsync(window, "TabPrefs")
                && FindNamed<ScrollViewer>(window, "PrefsScroll") is { } prefs)
            {
                prefs.ScrollToEnd();
                await Task.Delay(250);
                window.UpdateLayout();
                SaveWindow(window, Path.Combine(directory, "page-6-bottom.png"));
                prefs.ScrollToTop();
            }

            // Diálogos con el tema propio: una confirmación destructiva y un aviso informativo.
            var samples = new (string File, string Text, string Caption, MessageBoxButton Buttons, MessageBoxImage Image, MessageBoxResult Default)[]
            {
                ("dialog-confirm.png",
                    "Se restaurará el estado anterior de 12 ajustes con respaldo y los ajustes de GPU.\n\nEl motor en segundo plano se detendrá. Las aplicaciones desinstaladas desde Debloat no se recuperan aquí.\n\n¿Deshacer todo?",
                    "Deshacer todos los cambios", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No),
                ("dialog-info.png", "Limpieza completada.", "GearShift", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK)
            };
            foreach (var sample in samples)
            {
                var dialog = ThemedMessageBox.Create(sample.Text, sample.Caption, sample.Buttons, sample.Image, sample.Default);
                dialog.Owner = window;
                dialog.Show();
                await Task.Delay(400);
                dialog.UpdateLayout();
                SaveWindow(dialog, Path.Combine(directory, sample.File));
                dialog.Close();
            }

            var shortcuts = new ShortcutsDialog { Owner = window };
            shortcuts.Show();
            await Task.Delay(400);
            shortcuts.UpdateLayout();
            SaveWindow(shortcuts, Path.Combine(directory, "dialog-shortcuts.png"));
            shortcuts.Close();

            window.Close();
        }
        catch (Exception ex)
        {
            LogCrash(ex);
        }
        finally
        {
            Shutdown();
        }
    }

    private static double ReadShotDimension(string argumentPrefix, string variable, string legacyVariable, double fallback)
    {
        var argument = Environment.GetCommandLineArgs()
            .FirstOrDefault(value => value.StartsWith(argumentPrefix, StringComparison.OrdinalIgnoreCase));
        var rawValue = argument is null
            ? Environment.GetEnvironmentVariable(variable) ?? Environment.GetEnvironmentVariable(legacyVariable)
            : argument[argumentPrefix.Length..];

        return double.TryParse(
            rawValue,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var value) && value is >= 600 and <= 5000
                ? value
                : fallback;
    }

    private static async Task<bool> SelectSubTabAsync(MainWindow window, string radioName)
    {
        if (FindNamed<RadioButton>(window, radioName) is not { } radio) return false;
        radio.IsChecked = true;
        await Task.Delay(350);
        window.UpdateLayout();
        return true;
    }

    private static T? FindNamed<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        if (root is T match && match.Name == name) return match;
        foreach (var child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependency && FindNamed<T>(dependency, name) is { } found)
                return found;
        return null;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        ScrollViewer? best = null;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scroll && scroll.ScrollableHeight > (best?.ScrollableHeight ?? 0))
                best = scroll;
            var descendant = FindScrollViewer(child);
            if (descendant is not null && descendant.ScrollableHeight > (best?.ScrollableHeight ?? 0))
                best = descendant;
        }
        return best;
    }

    private static void SaveWindow(Window window, string path)
    {
        if (window.Content is not FrameworkElement root) return;
        var width = (int)Math.Ceiling(root.ActualWidth);
        var height = (int)Math.Ceiling(root.ActualHeight);
        if (width <= 0 || height <= 0) return;

        // El fondo se pinta primero: RenderTargetBitmap no incluye el fondo de la ventana.
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>
    /// Modo motor: sin ventana, sin icono de bandeja y sin interacción. Permanece vivo
    /// hasta que la UI envía la señal de parada o el usuario cierra sesión.
    /// </summary>
    private void StartEngineMode(bool loadStartupProfile)
    {
        try
        {
            var settings = new SettingsService();
            _engine = new EngineService(settings, new MemoryService(), new CleanerService(), new ProcessManagerService())
            {
                LoadStartupProfile = loadStartupProfile
            };
            if (!_engine.Start())
            {
                EngineLog.Write("No se pudo iniciar el motor: otra instancia ya controla el semáforo.");
                _engine.Dispose();
                _engine = null;
                Shutdown();
                return;
            }

            EngineLog.Write($"Motor iniciado. PID={Environment.ProcessId}.");
            EngineLauncher.WritePidFile();

            // El motor corre elevado: puede corregir su propia tarea programada para que
            // el programador de tareas no lo detenga al terminar el tiempo de inactividad.
            var taskStatus = StartupService.EnsureTaskPersists();
            if (taskStatus == "FIXED")
                EngineLog.Write("Tarea programada actualizada: ya no se detiene el motor por inactividad.");
            else if (taskStatus == "ERROR")
                EngineLog.Write("No se pudo revisar la tarea programada del motor.");

            _engineStopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, EngineLauncher.StopEventName);
            _engineStopEvent.Reset();
            _engineStopThread = new Thread(() =>
            {
                try { _engineStopEvent.WaitOne(); } catch { }
                EngineLog.Write("Señal de parada recibida. Cerrando el motor.");
                try { Dispatcher.BeginInvoke(new Action(Shutdown)); } catch { }
            })
            {
                IsBackground = true,
                Name = "GearShiftEngineStop"
            };
            _engineStopThread.Start();
        }
        catch (Exception ex)
        {
            EngineLog.Write("Error al iniciar el motor: " + ex);
            try { _engine?.Dispose(); } catch { }
            _engine = null;
            Shutdown();
        }
    }

    /// <summary>Prepara la desinstalación y devuelve un código distinto de cero si no es seguro continuar.</summary>
    private async Task UninstallAndExitAsync(bool fullRemove)
    {
        var exitCode = 1;
        try
        {
            exitCode = await Task.Run(() => PrepareForUninstall(fullRemove));
        }
        catch (Exception ex)
        {
            EngineLog.Write("[UNINSTALL] Error inesperado durante la preparación: " + ex);
        }
        finally
        {
            Shutdown(exitCode);
        }
    }

    private static int PrepareForUninstall(bool fullRemove)
    {
        var settings = new SettingsService();
        settings.Current.RunAtStartup = false;
        if (!settings.TrySave(out var saveError))
        {
            EngineLog.Write("[UNINSTALL] No se pudo desactivar el motor en la configuración: " + saveError);
            return 2;
        }

        // Primero se detiene el proceso residente; así no puede volver a escribir en la GPU
        // ni en los ajustes mientras se restauran. Después se retiran ambos arranques.
        var launcher = new EngineLauncher();
        if (!launcher.Stop())
        {
            EngineLog.Write("[UNINSTALL] El motor sigue en ejecución. Desinstalación cancelada.");
            return 3;
        }
        if (!StartupService.SetEnabled(false))
        {
            EngineLog.Write("[UNINSTALL] No se pudo retirar el arranque automático. Desinstalación cancelada.");
            return 4;
        }
        EngineLog.Write("[UNINSTALL] Motor detenido y arranque automático retirado.");
        if (!fullRemove)
        {
            EngineLog.Write("[UNINSTALL] Keep: se conservan los ajustes y las copias de seguridad.");
            return 0;
        }

        var tweakService = new TweakService(new BackupService(), new SystemInfoService());
        var locationRestored = tweakService.RestoreRemovedLocationTweak(out var locationMessage);
        if (!string.IsNullOrWhiteSpace(locationMessage))
            EngineLog.Write("[UNINSTALL] Ubicación: " + locationMessage);
        var summary = tweakService.RevertAllAvailable(GearShift.Tweaks.TweakCatalog.CreateAll(), EngineLog.Write);
        EngineLog.Write($"[UNINSTALL] Ajustes: {summary.Restored} restaurados, {summary.Failed} con error, "
            + $"{summary.Unavailable} sin restauración automática.");

        using var latency = new LatencyAndInterruptService();
        var (irqRestored, irqFailed) = latency.RestoreAllStored(EngineLog.Write);
        if (irqRestored > 0 || irqFailed > 0)
            EngineLog.Write($"[UNINSTALL] MSI-X/IRQ/RSS: {irqRestored} restaurados, {irqFailed} con error.");

        var gpuRestored = RestoreAllGpuBackups(settings);
        if (gpuRestored)
        {
            settings.Current.GpuFanCurveEnabled = false;
            settings.Current.GpuTuningApplied = false;
            settings.Current.GpuVfEnabled = false;
            settings.Current.GpuVfApplied = false;
            settings.Current.GpuAppliedCoreOffsetMhz = 0;
            settings.Current.GpuAppliedMemoryOffsetMhz = 0;
            settings.Current.GpuAppliedVoltageOffsetMv = 0;
            if (!settings.TrySave(out saveError))
            {
                EngineLog.Write("[UNINSTALL] No se pudo guardar el estado GPU restaurado: " + saveError);
                return 5;
            }
        }

        // MPO, Core Parking, exclusiones de Defender y perfil global NVIDIA: el instalador borra
        // después la carpeta de respaldos, así que un fallo aquí debe detener la desinstalación.
        var (systemRestored, systemFailed, exclusionsLeft) = DefenderAndStorageService.RestoreAllStored(EngineLog.Write);
        if (systemRestored > 0 || systemFailed > 0)
            EngineLog.Write($"[UNINSTALL] MPO/Core Parking/Defender/NVIDIA: {systemRestored} restaurados, {systemFailed} con error.");

        // Los programas de inicio desactivados desde GearShift también vuelven a su estado original.
        var startupRestored = true;
        try
        {
            var startup = new StartupAppsService();
            if (startup.HasBackupState)
            {
                var (startupOk, _, startupMessage) = startup.RestoreAll();
                EngineLog.Write("[UNINSTALL] Programas de inicio: " + startupMessage);
                startupRestored = startupOk;
            }
        }
        catch (Exception ex)
        {
            EngineLog.Write("[UNINSTALL] No se pudieron restaurar los programas de inicio: " + ex.Message);
            startupRestored = false;
        }

        if (summary.Failed > 0 || irqFailed > 0 || systemFailed > 0 || !gpuRestored || !locationRestored || !startupRestored)
        {
            EngineLog.Write("[UNINSTALL] Full Remove incompleto; se conservan los datos de recuperación.");
            return 6;
        }
        if (exclusionsLeft.Count > 0)
        {
            // El registro se borra con la carpeta: es la última ocasión de avisar.
            LocalizationService.SetLanguageCode(settings.Current.Language);
            MessageBox.Show(LocalizationService.Tr("Windows Defender está desactivado y GearShift no pudo retirar estas exclusiones:\n\n{0}\n\nLa desinstalación continúa. Si vuelves a usar Defender, quítalas desde Seguridad de Windows.",
                string.Join("\n", exclusionsLeft)), "GearShift", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        EngineLog.Write("[UNINSTALL] Full Remove preparado correctamente.");
        return 0;
    }

    private static bool RestoreAllGpuBackups(SettingsService settings)
    {
        var activeSelection = settings.Current.GpuFanCurveEnabled || settings.Current.GpuTuningApplied
            || settings.Current.GpuVfApplied || settings.Current.GpuVfEnabled;
        var hasBackups = HasGpuBackupFiles();
        if (!activeSelection && !hasBackups) return true;

        using var gpu = new GpuControlService();
        gpu.Log += (_, message) => EngineLog.Write(message);
        if (!gpu.Initialize())
        {
            EngineLog.Write("[UNINSTALL] NVAPI no disponible; no se pueden confirmar las restauraciones GPU: " + gpu.Status);
            return false;
        }

        var success = true;
        var selectedRestored = !activeSelection;
        for (var index = 0; index < gpu.GpuCount; index++)
        {
            if (index != gpu.SelectedGpuIndex && !gpu.SelectGpu(index))
            {
                EngineLog.Write($"[UNINSTALL] No se pudo seleccionar la GPU {index}.");
                success = false;
                continue;
            }

            var isConfiguredSelection = index == settings.Current.GpuSelectedIndex;
            if (!gpu.HasRestoreData())
            {
                if (isConfiguredSelection && activeSelection)
                {
                    EngineLog.Write("[UNINSTALL] La GPU configurada no tiene una línea base válida.");
                    selectedRestored = false;
                    success = false;
                }
                continue;
            }

            var result = gpu.RestoreDefaults();
            EngineLog.Write($"[UNINSTALL] GPU {index} ({gpu.SelectedGpuName}): {result.Message}");
            if (!result.Success) success = false;
            if (isConfiguredSelection) selectedRestored = result.Success;
        }

        if (!selectedRestored) success = false;
        if (HasGpuBackupFiles())
        {
            EngineLog.Write("[UNINSTALL] Aún quedan respaldos GPU sin restaurar o retirar.");
            success = false;
        }
        return success;
    }

    private static bool HasGpuBackupFiles()
    {
        try
        {
            return Directory.Exists(AppDataPaths.SharedDirectory)
                && Directory.EnumerateFiles(AppDataPaths.SharedDirectory, "gpu-backup*.json", SearchOption.TopDirectoryOnly).Any();
        }
        catch { return true; }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeService.StopWatching();

        if (_engineMode)
        {
            EngineLog.Write("Motor detenido.");
            try { _engine?.Dispose(); } catch { }
            _engineStopEvent?.Dispose();
            EngineLauncher.DeletePidFile();
        }
        else
        {
            try { _uiMutex?.ReleaseMutex(); } catch { }
            _uiMutex?.Dispose();
        }
        base.OnExit(e);
    }
}
