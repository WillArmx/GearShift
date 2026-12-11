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
            Settings.RamMinAvailableMb = Math.Clamp(value, 128, 262144);
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }
    public int RamMaxUsedPercent
    {
        get => Settings.RamMaxUsedPercent;
        set
        {
            Settings.RamMaxUsedPercent = Math.Clamp(value, 50, 99);
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }
    public int RamIntervalSeconds
    {
        get => Math.Max(30, Settings.RamIntervalSeconds);
        set
        {
            Settings.RamIntervalSeconds = Math.Clamp(value, 30, 86400);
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
        OnPropertyChanged(nameof(ThemeSelection));
        OnPropertyChanged(nameof(ThemeDescription));
        OnPropertyChanged(nameof(AccentHex));
        AppendLog($"Tema cambiado a {ThemeSelection.ToLowerInvariant()}.");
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

            // El motor escribe este archivo: se abre con acceso compartido para no fallar
            // si lo tiene abierto en ese instante.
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
