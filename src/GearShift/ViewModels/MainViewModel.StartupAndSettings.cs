using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using GearShift.Models;
using GearShift.Services;
using GearShift.Tweaks;
using L = GearShift.Services.LocalizationService;
using ThemeMode = GearShift.Services.ThemeMode;

namespace GearShift.ViewModels;

public sealed partial class MainViewModel
{
    // Ajustes enlazados
    public bool RunAtStartup
    {
        get => Settings.RunAtStartup;
        set
        {
            // En modo portátil no se configuran tareas programadas ni entradas de arranque.
            if (AppMode.IsPortable)
            {
                Settings.RunAtStartup = false;
                _settingsService.ScheduleSave();
                OnPropertyChanged();
                StatusText = "El arranque automático no está disponible en modo portátil.";
                return;
            }

            var request = Interlocked.Increment(ref _startupRequest);
            Settings.RunAtStartup = value;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            _ = ConfigureStartupAsync(value, request);
        }
    }

    /// <summary>Configura la tarea programada sin congelar Ajustes mientras PowerShell trabaja.</summary>
    private async Task ConfigureStartupAsync(bool enabled, int request)
    {
        try
        {
            var configured = await Task.Run(() => StartupService.SetEnabled(enabled));
            if (request != Volatile.Read(ref _startupRequest)) return;
            Settings.RunAtStartup = enabled && configured;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            if (!configured)
                StatusText = "No se pudo configurar el arranque automático del motor.";
        }
        catch (Exception ex)
        {
            if (request != Volatile.Read(ref _startupRequest)) return;
            Settings.RunAtStartup = false;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            StatusText = L.Tr("No se pudo configurar el arranque automático: {0}", ex.Message);
        }
    }
    public bool TurboEnabled
    {
        get => Settings.TurboEnabled;
        set { Settings.TurboEnabled = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }

    /// <summary>Controla si el motor reaplica la personalización de GPU NVIDIA al arrancar.</summary>
    public bool GpuApplyOnStartup
    {
        get => Settings.GpuApplyOnStartup;
        set
        {
            if (Settings.GpuApplyOnStartup == value) return;
            Settings.GpuApplyOnStartup = value;
            if (value) ResetGpuStartupGuard();
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            OnPropertyChanged(nameof(GpuStartupStatusText));
        }
    }

    public ObservableCollection<string> CustomTurboExecutables { get; } = new();

    public void AddCustomTurboExecutable(string? rawName)
    {
        var name = (rawName ?? "").Trim();
        if (name.Length == 0) return;
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        if (name.Length == 0) return;
        if (CustomTurboExecutables.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
            return;

        CustomTurboExecutables.Add(name);
        Settings.CustomTurboExecutables = CustomTurboExecutables.ToList();
        _settingsService.ScheduleSave();
        AppendLog(L.Tr("[TURBO] Ejecutable personalizado añadido: {0}.exe", name), LogLevel.Info);
    }

    public void RemoveCustomTurboExecutable(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var match = CustomTurboExecutables.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        if (match is null) return;
        CustomTurboExecutables.Remove(match);
        Settings.CustomTurboExecutables = CustomTurboExecutables.ToList();
        _settingsService.ScheduleSave();
        AppendLog(L.Tr("[TURBO] Ejecutable personalizado quitado: {0}.exe", match), LogLevel.Info);
    }

    public sealed class Win32PriorityOption : INotifyPropertyChanged
    {
        private readonly string _labelSource;

        public int Value { get; }
        public string Label => L.Tr(_labelSource);

        public Win32PriorityOption(int value, string labelSource)
        {
            Value = value;
            _labelSource = labelSource;
            L.LanguageChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public IReadOnlyList<Win32PriorityOption> Win32PriorityOptions { get; } = new List<Win32PriorityOption>
    {
        new(38, "0x26 (38) · Estándar"),
        new(42, "0x2A (42) · Competitivo / Híbrido"),
        new(22, "0x16 (22) · Quantum largo")
    };

    public int Win32PriorityPreset
    {
        get => Settings.Win32PriorityPreset is 38 or 42 or 22 ? Settings.Win32PriorityPreset : 38;
        set
        {
            var normalized = value is 38 or 42 or 22 ? value : 38;
            if (Settings.Win32PriorityPreset == normalized) return;
            Settings.Win32PriorityPreset = normalized;
            _settingsService.ScheduleSave();
            OnPropertyChanged();

            var tweak = _catalogTweaks.FirstOrDefault(t => t.Id == "perf.win32_priority");
            if (tweak is not null)
            {
                _ = Task.Run(() =>
                {
                    _tweakService.RefreshAppliedStates(new[] { tweak });
                    RunOnUI(() => FilteredTweaks.Refresh());
                });
            }
        }
    }

    /// <summary>Estado real del Modo Turbo, escrito por el motor en segundo plano.</summary>
    public string TurboStatusText
    {
        get => L.Tr(_turboStatusText);
        private set
        {
            if (_turboStatusText == value) return;
            _turboStatusText = value;
            OnPropertyChanged();
        }
    }
    public bool RamAutoEnabled
    {
        get => Settings.RamAutoEnabled;
        set
        {
            if (Settings.RamAutoEnabled == value) return;
            Settings.RamAutoEnabled = value;
            MemoryOptimizer.ResetCooldown();
            StandbyActionText = value ? "Optimización de memoria activa en el motor." : "Optimización de memoria en espera.";
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            SyncResidentServicesLoop();
        }
    }
    public int RamMinAvailableMb
    {
        get => Settings.RamMinAvailableMb;
        set
        {
            Settings.RamMinAvailableMb = Math.Clamp(value, 512, 262144);
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }
    public int RamMaxUsedPercent
    {
        get => Settings.RamMaxUsedPercent;
        set
        {
            Settings.RamMaxUsedPercent = Math.Clamp(value, 70, 99);
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }
    public int RamIntervalSeconds
    {
        get => Math.Max(60, Settings.RamIntervalSeconds);
        set
        {
            Settings.RamIntervalSeconds = Math.Clamp(value, 60, 86400);
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }
    public bool CleanerAutoEnabled
    {
        get => Settings.CleanerAutoEnabled;
        set { Settings.CleanerAutoEnabled = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }
    public int CleanerIntervalHours
    {
        get => Math.Max(1, Settings.CleanerIntervalHours);
        set
        {
            Settings.CleanerIntervalHours = Math.Clamp(value, 1, 720);
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }
    public bool CleanTemp
    {
        get => Settings.CleanTemp;
        set { Settings.CleanTemp = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }
    public bool CleanBrowserCache
    {
        get => Settings.CleanBrowserCache;
        set { Settings.CleanBrowserCache = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }
    public bool CleanRecycleBin
    {
        get => Settings.CleanRecycleBin;
        set { Settings.CleanRecycleBin = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }
    public bool CleanDns
    {
        get => Settings.CleanDns;
        set { Settings.CleanDns = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }
    public bool CleanThumbnails
    {
        get => Settings.CleanThumbnails;
        set { Settings.CleanThumbnails = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }
    public bool CleanCrashDumps
    {
        get => Settings.CleanCrashDumps;
        set { Settings.CleanCrashDumps = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }
    public bool CleanShaderCache
    {
        get => Settings.CleanShaderCache;
        set { Settings.CleanShaderCache = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }
    public bool CleanAppCaches
    {
        get => Settings.CleanAppCaches;
        set { Settings.CleanAppCaches = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }
    public string LastCleanText => Settings.LastCleanUtc is null
        ? L.Tr("Nunca")
        : Settings.LastCleanUtc.Value.ToLocalTime().ToString("g");

    // Apariencia
    public string ThemeSelection => Settings.Theme switch
    {
        "Light" => L.Tr("Claro"),
        "Dark" => L.Tr("Oscuro"),
        _ => L.Tr("Sistema")
    };
    public bool FollowSystemAccent
    {
        get => Settings.FollowSystemAccent;
        set
        {
            Settings.FollowSystemAccent = value;
            _settingsService.ScheduleSave();
            ThemeService.Apply(ThemeService.ParseMode(Settings.Theme), value);
            OnPropertyChanged();
        }
    }
    public string ThemeDescription => ThemeService.Current.IsLight
        ? L.Tr("Tema claro activo")
        : L.Tr("Tema oscuro activo");
    public string AccentHex => $"#{ThemeService.Current.Accent.R:X2}{ThemeService.Current.Accent.G:X2}{ThemeService.Current.Accent.B:X2}";
    public string AccentSummaryText => L.Tr("Color de acento actual: {0}", AccentHex);
    public string LanguageSelection => LocalizationService.Normalize(Settings.Language);

    public void SetLanguage(string lang)
    {
        var normalized = LocalizationService.Normalize(lang);
        if (string.Equals(Settings.Language, normalized, StringComparison.OrdinalIgnoreCase)) return;
        Settings.Language = normalized;
        _settingsService.ScheduleSave();
        LocalizationService.Apply(normalized);
        TweakLocalization.ApplyLanguage(normalized, _catalogTweaks);
        foreach (var tweak in AllTweaks) tweak.RefreshLocalization();
        foreach (var row in Processes) row.RefreshLocalization();
        foreach (var app in StartupApps) app.RefreshLocalization();
        foreach (var rule in ProcessRules) rule.RefreshLocalization();
        foreach (var category in CleanerCategories) category.RefreshLocalization();
        RunOnUI(() =>
        {
            FilteredTweaks.Refresh();
            DebloatTweaks.Refresh();
            RevertibleTweaks.Refresh();
            FilteredLogEntries?.Refresh();
        });
        RefreshSelectedProcessDetails();
        // Un aviso vacío refresca todas las propiedades calculadas del ViewModel (textos,
        // resúmenes y etiquetas) sin tener que enumerarlas una a una.
        OnPropertyChanged(string.Empty);
    }

    private bool _isCheckingUpdates;
    private string _updateStatusText = "";
    private string _updateReleaseUrl = "";
    private bool _hasUpdateAvailable;

    public bool IsCheckingUpdates
    {
        get => _isCheckingUpdates;
        private set { _isCheckingUpdates = value; OnPropertyChanged(); OnPropertyChanged(nameof(CanCheckUpdates)); }
    }

    public bool CanCheckUpdates => !IsCheckingUpdates;

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set { _updateStatusText = value; OnPropertyChanged(); OnPropertyChanged(nameof(UpdateStatusVisibility)); }
    }

    public Visibility UpdateStatusVisibility => string.IsNullOrWhiteSpace(UpdateStatusText) ? Visibility.Collapsed : Visibility.Visible;
    public string UpdateReleaseUrl
    {
        get => _updateReleaseUrl;
        private set { _updateReleaseUrl = value; OnPropertyChanged(); }
    }

    public bool HasUpdateAvailable
    {
        get => _hasUpdateAvailable;
        private set { _hasUpdateAvailable = value; OnPropertyChanged(); OnPropertyChanged(nameof(OpenReleaseVisibility)); }
    }

    public Visibility OpenReleaseVisibility => HasUpdateAvailable ? Visibility.Visible : Visibility.Collapsed;

    public async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdates) return;
        IsCheckingUpdates = true;
        HasUpdateAvailable = false;
        UpdateStatusText = LocalizationService.T("Update_Checking", "Comprobando actualizaciones en GitHub…");
        try
        {
            var result = await UpdateCheckService.CheckAsync();
            UpdateReleaseUrl = result.ReleaseUrl;
            HasUpdateAvailable = result.HasUpdate;
            UpdateStatusText = result.Message;
            AppendLog(L.Tr("[ACTUALIZACIÓN] {0}", result.Message), result.Success ? LogLevel.Info : LogLevel.Warning);
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    // ---------- GPU (NVAPI) ----------
    /// <summary>Confirmación temporal que se muestra tras aplicar o guardar una curva.</summary>

    private readonly StartupAppsService _startupService = new();
    private string _startupResultText = "Pulsa Actualizar para leer los programas de inicio.";
    private bool _startupLoading;

    public ObservableCollection<StartupApp> StartupApps { get; } = new();

    public string StartupResultText
    {
        get => L.Tr(_startupResultText);
        private set { _startupResultText = value; OnPropertyChanged(); }
    }

    public int StartupEnabledCount => StartupApps.Count(app => app.IsEnabled);
    public int StartupTotalCount => StartupApps.Count;
    public string StartupSummary => StartupTotalCount == 0
        ? L.Tr("Sin datos todavía")
        : L.Tr("{0} activos de {1}", StartupEnabledCount, StartupTotalCount);
    public bool HasStartupBackup => _startupService.HasBackupState;

    /// <summary>Lee las claves Run y las carpetas de inicio sin bloquear la interfaz.</summary>
    public async Task RefreshStartupAsync()
    {
        if (_startupLoading) return;
        _startupLoading = true;
        try
        {
            var apps = await Task.Run(() => _startupService.Scan());
            StartupApps.Clear();
            foreach (var app in apps) StartupApps.Add(app);
            RefreshStartupSummary();
            StartupResultText = StartupTotalCount == 0
                ? "No se encontraron programas de inicio."
                : L.Tr("Leídos {0} programas. El impacto usa la memoria de cada proceso en este momento.", StartupTotalCount);
        }
        catch (Exception ex)
        {
            StartupResultText = L.Tr("No se pudo leer la lista: {0}", ex.Message);
            AppendLog(L.Tr("[INICIO] {0}", StartupResultText), LogLevel.Warning);
        }
        finally { _startupLoading = false; }
    }

    /// <summary>
    /// Importa respaldos de una carpeta elegida por el usuario. No sobrescribe archivos
    /// existentes y refresca el estado de los ajustes con el respaldo recién copiado.
    /// </summary>
    public async Task ImportBackupsAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;

        var result = await Task.Run(() => BackupImportService.ImportFrom(folder));
        if (result.Error is not null)
        {
            StatusText = L.Tr("No se pudieron importar los respaldos: {0}", result.Error);
            AppendLog(L.Tr("[RESPALDOS] {0}", StatusText), LogLevel.Warning);
            return;
        }

        if (result.Imported == 0 && result.Existing == 0 && result.Invalid == 0)
        {
            StatusText = "No se encontraron respaldos de GearShift en esa carpeta.";
            AppendLog(L.Tr("[RESPALDOS] {0}", StatusText), LogLevel.Warning);
            return;
        }

        StatusText = L.Tr("Respaldos importados: {0}. Ya existían: {1}. Inválidos: {2}.",
            result.Imported, result.Existing, result.Invalid);
        AppendLog(L.Tr("[RESPALDOS] {0}", StatusText), result.Imported > 0 ? LogLevel.Success : LogLevel.Info);

        if (result.Imported > 0)
        {
            _ = Task.Run(() =>
            {
                _tweakService.ReloadBackups();
                _tweakService.RefreshAppliedStates(_catalogTweaks);
                RunOnUI(() => FilteredTweaks.Refresh());
            });
        }
    }

    public void SetStartupEnabled(StartupApp app, bool enabled)
    {
        var (ok, message) = _startupService.SetEnabled(app, enabled);
        if (ok) app.IsEnabled = enabled;
        StartupResultText = message;
        RefreshStartupSummary();
        AppendLog(L.Tr("[INICIO] {0}: {1}", app.Name, message), ok ? LogLevel.Success : LogLevel.Warning);
    }

    public (bool Ok, int Restored) RestoreStartup()
    {
        var (ok, restored, message) = _startupService.RestoreAll();
        StartupResultText = message;
        AppendLog(L.Tr("[INICIO] {0}", message), ok ? LogLevel.Success : LogLevel.Warning);
        if (ok) _ = RefreshStartupAsync();
        else RefreshStartupSummary();
        return (ok, restored);
    }

    private void RefreshStartupSummary()
    {
        OnPropertyChanged(nameof(StartupEnabledCount));
        OnPropertyChanged(nameof(StartupTotalCount));
        OnPropertyChanged(nameof(StartupSummary));
        OnPropertyChanged(nameof(HasStartupBackup));
    }

    // ---------- Memoria ----------
    /// <summary>Solo lee el estado global de memoria: es una llamada nativa, apta para el hilo de UI.</summary>

    public void SetTheme(ThemeMode mode)
    {
        Settings.Theme = ThemeService.ToSettingValue(mode);
        _settingsService.ScheduleSave();
        ThemeService.Apply(mode, Settings.FollowSystemAccent);
        // Si el tema efectivo no cambió (p. ej. «Sistema» ya era oscuro), ThemeChanged no se
        // dispara; la selección sí debe reflejarse igualmente.
        OnPropertyChanged(nameof(ThemeSelection));
        AppendLog(L.Tr("Tema cambiado a {0}.", ThemeSelection.ToLowerInvariant()));
    }

    /// <summary>Mantiene sincronizados los textos de apariencia al cambiar el tema o el acento.</summary>
    private void OnThemeChanged()
    {
        OnPropertyChanged(nameof(ThemeSelection));
        OnPropertyChanged(nameof(ThemeDescription));
        OnPropertyChanged(nameof(AccentHex));
        OnPropertyChanged(nameof(AccentSummaryText));
    }

    // ---------- Reglas por aplicación ----------

    public void SaveSettings(bool silent = false)
    {
        _settingsService.ScheduleSave();
        if (silent) return;
        StatusText = "Configuración guardada.";
        AppendLog("Configuración guardada.");
    }

    // ---------- Motor ----------
    public void StartEngine() => _ = StartEngineAsync();

    /// <summary>Arranca el motor sin bloquear el hilo de interfaz (puede tardar hasta 6 s).</summary>
    public async Task StartEngineAsync()
    {
        if (AppMode.IsPortable)
        {
            EngineRunning = false;
            StatusText = "Motor residente no disponible en modo portátil.";
            AppendLog("Motor residente no disponible en modo portátil: no se instalan tareas programadas ni procesos en segundo plano.", LogLevel.Warning);
            return;
        }

        StatusText = "Iniciando el motor en segundo plano...";
        // El motor independiente asume las sesiones de juego: se cierran las locales antes
        // de arrancarlo para no dejar perfiles DRS ni afinidad duplicados.
        try { _gameSessionService.EndAll(); } catch { }
        var started = await Task.Run(_engineLauncher.Start);
        EngineRunning = started;
        if (!started) SyncResidentServicesLoop();
        AppendLog(started
            ? "Motor independiente iniciado; seguirá activo al cerrar la ventana."
            : "No se pudo iniciar el motor independiente. Revisa el registro del motor.",
            started ? LogLevel.Success : LogLevel.Error);
        StatusText = started
            ? "Motor activo en segundo plano; puedes cerrar la ventana."
            : "Motor detenido. Consulta el registro del motor.";
    }

    public void StopEngine() => _ = StopEngineAsync();

    /// <summary>Detiene el motor sin bloquear el hilo de interfaz (puede tardar hasta 5 s).</summary>
    public async Task StopEngineAsync()
    {
        var stopped = await Task.Run(_engineLauncher.Stop);
        EngineRunning = !stopped && _engineLauncher.IsRunning;
        AppendLog(stopped ? "Motor en segundo plano detenido." : "No se pudo detener el motor.",
            stopped ? LogLevel.Info : LogLevel.Error);
        StatusText = stopped ? "Motor detenido." : "El motor sigue activo.";
    }

    public void RefreshEngineStatus()
    {
        var running = _engineLauncher.IsRunning;
        if (EngineRunning == running) return;
        EngineRunning = running;
        if (!running)
        {
            StandbyActionText = "Optimización de memoria en espera.";
            MemoryOptimizer.ResetCooldown();
        }
        AppendLog(running ? "Motor detectado en segundo plano." : "Motor ya no está activo.");
    }

    /// <summary>Lee el objetivo actual del Modo Turbo que publica el motor.</summary>
    public void RefreshTurboStatus()
    {
        try
        {
            if (!File.Exists(TurboService.StatusPath))
            {
                TurboStatusText = Settings.TurboEnabled
                    ? "Turbo activo: esperando el motor."
                    : "Turbo desactivado.";
                return;
            }

            // El motor escribe este archivo desde otro proceso. Se abre compartido para no fallar.
            string line;
            using (var stream = new FileStream(TurboService.StatusPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
            {
                line = reader.ReadToEnd().Trim();
            }

            var parts = line.Split('|');
            if (parts.Length < 3)
            {
                TurboStatusText = "Turbo activo.";
                return;
            }

            var target = parts[2].Trim();
            TurboStatusText = parts[1] == "juego"
                ? L.Tr("Turbo: juego {0} · CPU y E/S por delante.", target)
                : L.Tr("Turbo: primer plano {0} · CPU por delante.", target);
        }
        catch
        {
            // Antes se informaba "Turbo activo" ante cualquier error, lo que ocultaba un
            // estado ilegible o un archivo en uso.
            TurboStatusText = "Turbo: estado desconocido.";
        }
    }

    // ---------- GPU (NVAPI) ----------

    /// <summary>Inicializa NVAPI fuera del hilo de UI durante el arranque.</summary>

}
