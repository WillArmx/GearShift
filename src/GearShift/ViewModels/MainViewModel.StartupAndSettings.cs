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
            StatusText = "No se pudo configurar el arranque automático: " + ex.Message;
        }
    }
    public bool TurboEnabled
    {
        get => Settings.TurboEnabled;
        set { Settings.TurboEnabled = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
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
        AppendLog($"[TURBO] Ejecutable personalizado añadido: {name}.exe", LogLevel.Info);
    }

    public void RemoveCustomTurboExecutable(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var match = CustomTurboExecutables.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        if (match is null) return;
        CustomTurboExecutables.Remove(match);
        Settings.CustomTurboExecutables = CustomTurboExecutables.ToList();
        _settingsService.ScheduleSave();
        AppendLog($"[TURBO] Ejecutable personalizado quitado: {match}.exe", LogLevel.Info);
    }

    public sealed record Win32PriorityOption(int Value, string Label);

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
        get => _turboStatusText;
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
        set { Settings.RamAutoEnabled = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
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
        get => Math.Max(120, Settings.RamIntervalSeconds);
        set
        {
            Settings.RamIntervalSeconds = Math.Clamp(value, 120, 86400);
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
        ? "Nunca"
        : Settings.LastCleanUtc.Value.ToLocalTime().ToString("g");

    // Apariencia
    public string ThemeSelection => Settings.Theme switch
    {
        "Light" => "Claro",
        "Dark" => "Oscuro",
        _ => "Sistema"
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
        ? "Tema claro activo"
        : "Tema oscuro activo";
    public string AccentHex => $"#{ThemeService.Current.Accent.R:X2}{ThemeService.Current.Accent.G:X2}{ThemeService.Current.Accent.B:X2}";
    public string LanguageSelection => LocalizationService.Normalize(Settings.Language);

    public void SetLanguage(string lang)
    {
        var normalized = LocalizationService.Normalize(lang);
        if (string.Equals(Settings.Language, normalized, StringComparison.OrdinalIgnoreCase)) return;
        Settings.Language = normalized;
        _settingsService.ScheduleSave();
        LocalizationService.Apply(normalized);
        TweakLocalization.ApplyLanguage(normalized, _catalogTweaks);
        RunOnUI(() =>
        {
            FilteredTweaks.Refresh();
            DebloatTweaks.Refresh();
            RevertibleTweaks.Refresh();
        });
        OnPropertyChanged(nameof(LanguageSelection));
        OnPropertyChanged(nameof(GpuAvailabilityText));
        OnPropertyChanged(nameof(GpuTemperatureStatusText));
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
            AppendLog($"[ACTUALIZACIÓN] {result.Message}", result.Success ? LogLevel.Info : LogLevel.Warning);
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
        get => _startupResultText;
        private set { _startupResultText = value; OnPropertyChanged(); }
    }

    public int StartupEnabledCount => StartupApps.Count(app => app.IsEnabled);
    public int StartupTotalCount => StartupApps.Count;
    public string StartupSummary => StartupTotalCount == 0
        ? "Sin datos todavía"
        : $"{StartupEnabledCount} activos de {StartupTotalCount}";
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
                : $"Leídos {StartupTotalCount} programas. El impacto usa la memoria de cada proceso en este momento.";
        }
        catch (Exception ex)
        {
            StartupResultText = "No se pudo leer la lista: " + ex.Message;
            AppendLog("[INICIO] " + StartupResultText, LogLevel.Warning);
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
            StatusText = "No se pudieron importar los respaldos: " + result.Error;
            AppendLog("[RESPALDOS] " + StatusText, LogLevel.Warning);
            return;
        }

        if (result.Imported == 0 && result.Existing == 0 && result.Invalid == 0)
        {
            StatusText = "No se encontraron respaldos de GearShift en esa carpeta.";
            AppendLog("[RESPALDOS] " + StatusText, LogLevel.Warning);
            return;
        }

        StatusText = $"Respaldos importados: {result.Imported}. Ya existían: {result.Existing}. Inválidos: {result.Invalid}.";
        AppendLog("[RESPALDOS] " + StatusText, result.Imported > 0 ? LogLevel.Success : LogLevel.Info);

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
        AppendLog($"[INICIO] {app.Name}: {message}", ok ? LogLevel.Success : LogLevel.Warning);
    }

    public (bool Ok, int Restored) RestoreStartup()
    {
        var (ok, restored, message) = _startupService.RestoreAll();
        StartupResultText = message;
        AppendLog("[INICIO] " + message, ok ? LogLevel.Success : LogLevel.Warning);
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
        AppendLog($"Tema cambiado a {ThemeSelection.ToLowerInvariant()}.");
    }

    /// <summary>Mantiene sincronizados los textos de apariencia al cambiar el tema o el acento.</summary>
    private void OnThemeChanged()
    {
        OnPropertyChanged(nameof(ThemeSelection));
        OnPropertyChanged(nameof(ThemeDescription));
        OnPropertyChanged(nameof(AccentHex));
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
        var started = await Task.Run(_engineLauncher.Start);
        EngineRunning = started;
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
                ? "Turbo: juego " + target + " · CPU y E/S por delante."
                : "Turbo: primer plano " + target + " · CPU por delante.";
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
