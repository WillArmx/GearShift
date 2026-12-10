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
// .NET 11 añade System.Windows.ThemeMode: el alias deja claro que se usa el de la app.
using ThemeMode = GearShift.Services.ThemeMode;

namespace GearShift.ViewModels;

/// <summary>Resultado de restaurar la GPU dentro de «Deshacer todo».</summary>
public enum GpuUndoOutcome
{
    /// <summary>No había valores aplicados ni línea base guardada.</summary>
    Nothing,
    Restored,
    /// <summary>Hay ajustes aplicados pero falta una línea base válida.</summary>
    NoBaseline,
    Failed
}

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly BackupService _backup = new();
    private readonly SystemInfoService _systemInfo = new();
    private readonly SettingsService _settingsService = new();
    private readonly MemoryService _memoryService = new();
    private readonly CleanerService _cleanerService = new();
    private readonly ProcessManagerService _processService = new();
    private readonly ProcessRulesService _processRules = new();
    private readonly GpuControlService _gpuControl = new();
    private readonly TweakService _tweakService;
    private readonly EngineLauncher _engineLauncher;
    private readonly List<Tweak> _catalogTweaks;
    private readonly DateTime _sessionStart = DateTime.Now;

    private string _selectedCategory = "Todos";
    private string _tweakSearchText = "";
    private string _selectedRiskFilter = "Todos los niveles";
    private string _debloatSearchText = "";
    private string _revertSearchText = "";
    private string _logSearchText = "";
    private string _logLevelFilter = "Todos";
    private bool _logAutoScroll = true;
    private string _statusText = "Listo.";
    private string _turboStatusText = "El motor aplica el Modo Turbo.";
    private bool _isBusy;
    private long _memoryTotalMb;
    private long _memoryAvailableMb;
    private long _memoryUsedMb;
    private double _memoryUsedPercent;
    private string _cleanResultText = "Sin ejecuciones todavía.";
    private bool _engineRunning;
    private ProcessRow? _selectedProcess;
    private string _selectedPriority = "Normal";
    private string _ramCleanResultText = "Sin limpiezas manuales en esta sesión.";
    private string _selectedProcessDetails = "Selecciona un proceso para ver su ruta y detalles.";
    private string _cleanerScanText = "Pulsa Analizar para previsualizar qué se puede liberar.";
    private readonly List<double> _memoryHistory = new();
    private int _memoryRefreshTicks;
    private double? _systemCpuPercent;
    private string _processFilter = "";
    private bool _showSystemProcesses = true;
    private bool _processRefreshRunning;
    private bool _topMemoryRefreshRunning;

    private GpuSnapshot _gpuStatus = new();
    private string _gpuResultText = "Sin cambios aplicados en esta sesión.";
    private string _gpuVfStatusText = "Activa la curva V/F para leerla desde la GPU.";
    private int _gpuCoreOffsetMhz;
    private int _gpuMemoryOffsetMhz;
    private int _gpuVoltageOffsetMv;
    private int _gpuVfFrequencyOffsetMhz;
    private bool _gpuFanCurveEnabled;
    private bool _gpuVfEnabled;
    private bool _gpuRefreshRunning;
    private int _fanAutoRequest;
    private int _startupRequest;
    private int _fanApplyRunning;
    private int _vfToggleRequest;
    private int _vfReadRunning;
    private int _confirmationRequest;
    private string _gpuSaveConfirmationText = "";
    private bool _gpuLaptop;

    private const int GpuReadTimeoutMs = 4000;
    private const int GpuWriteTimeoutMs = 6000;

    public SystemSnapshot System { get; }
    public AppSettings Settings => _settingsService.Current;
    public ObservableCollection<Tweak> AllTweaks { get; } = new();
    public ICollectionView FilteredTweaks { get; }
    public ICollectionView DebloatTweaks { get; }
    public ICollectionView RevertibleTweaks { get; }
    public ObservableCollection<string> Categories { get; } = new(new[]
    {
        "Todos", "Recomendados", "Privacidad", "Rendimiento", "Red", "Gaming", "Sistema", "Apariencia"
    });
    public IReadOnlyList<string> RiskFilters { get; } = new[]
    {
        "Todos los niveles", "Seguro", "Moderado", "Avanzado"
    };

    public IReadOnlyList<ProfileDefinition> HomeProfiles => ProfileCatalog.All;
    public IReadOnlyList<DebloatProfileDefinition> DebloatProfiles => DebloatProfileCatalog.All;
    public IReadOnlyList<ShortcutInfo> Shortcuts => Models.Shortcuts.All;

    public string TweakSelectionSummary
    {
        get
        {
            var selected = AllTweaks.Count(t => t.Category != TweakCategory.Debloat && t.IsSelected);
            var visible = FilteredTweaks is null ? 0 : FilteredTweaks.Cast<Tweak>().Count();
            return $"{selected} seleccionados  ·  {visible} visibles";
        }
    }
    public bool HasTweakSelection => AllTweaks.Any(t => t.Category != TweakCategory.Debloat && t.IsSelected);
    public string TweakSummaryShort
    {
        get
        {
            var applied = AllTweaks.Count(t => t.IsStateVerified && t.IsApplied && t.Category != TweakCategory.Debloat);
            return $"{applied} ajustes aplicados";
        }
    }
    public int DebloatVisibleCount => DebloatTweaks.Cast<Tweak>().Count();
    public string DebloatSelectionSummary
        => $"{AllTweaks.Count(t => t.Category == TweakCategory.Debloat && t.IsSelected && t.CanApply)} marcados · {DebloatVisibleCount} visibles";
    public bool HasDebloatSelection => AllTweaks.Any(t => t.Category == TweakCategory.Debloat && t.IsSelected && t.CanApply);
    public int RevertibleCount => AllTweaks.Count(t => t.CanRevert);
    public int RevertibleVisibleCount => RevertibleTweaks.Cast<Tweak>().Count();
    public string RevertibleSelectionSummary
        => $"{AllTweaks.Count(t => t.CanRevert && t.IsSelected)} marcados · {RevertibleVisibleCount} visibles";
    public bool HasRevertSelection => AllTweaks.Any(t => t.CanRevert && t.IsSelected);
    public string DebloatSearchText
    {
        get => _debloatSearchText;
        set
        {
            _debloatSearchText = value ?? "";
            OnPropertyChanged();
            RunOnUI(() => DebloatTweaks.Refresh());
            OnPropertyChanged(nameof(DebloatVisibleCount));
            OnPropertyChanged(nameof(DebloatSelectionSummary));
        }
    }
    public string RevertSearchText
    {
        get => _revertSearchText;
        set
        {
            _revertSearchText = value ?? "";
            OnPropertyChanged();
            RunOnUI(() => RevertibleTweaks.Refresh());
            OnPropertyChanged(nameof(RevertibleVisibleCount));
            OnPropertyChanged(nameof(RevertibleSelectionSummary));
        }
    }
    public string LogSearchText
    {
        get => _logSearchText;
        set
        {
            _logSearchText = value ?? "";
            OnPropertyChanged();
            RunOnUI(() => FilteredLogEntries.Refresh());
            OnPropertyChanged(nameof(FilteredLogText));
            OnPropertyChanged(nameof(LogSummary));
            OnPropertyChanged(nameof(IsLogFilterEmpty));
        }
    }
    public string LogLevelFilter
    {
        get => _logLevelFilter;
        set
        {
            _logLevelFilter = value ?? "Todos";
            OnPropertyChanged();
            RunOnUI(() => FilteredLogEntries.Refresh());
            OnPropertyChanged(nameof(FilteredLogText));
            OnPropertyChanged(nameof(LogSummary));
            OnPropertyChanged(nameof(IsLogFilterEmpty));
        }
    }
    public IReadOnlyList<string> LogLevelFilters { get; } = new[] { "Todos", "Información", "Avisos", "Errores" };
    public bool LogAutoScroll
    {
        get => _logAutoScroll;
        set { _logAutoScroll = value; OnPropertyChanged(); }
    }
    public ObservableCollection<LogEntry> LogEntries { get; } = new();
    public ICollectionView FilteredLogEntries { get; }
    public string FilteredLogText => string.Join(Environment.NewLine,
        FilteredLogEntries.Cast<LogEntry>().Select(entry => entry.ToText()));
    public string LogSummary
    {
        get
        {
            var visible = FilteredLogEntries.Cast<LogEntry>().Count();
            return visible == LogEntries.Count
                ? $"{LogEntries.Count} eventos desde las {_sessionStart:HH:mm}"
                : $"{visible} de {LogEntries.Count} eventos desde las {_sessionStart:HH:mm}";
        }
    }
    public bool IsLogEmpty => LogEntries.Count == 0;
    public bool IsLogFilterEmpty => LogEntries.Count > 0 && !FilteredLogEntries.Cast<LogEntry>().Any();
    public IReadOnlyList<NetworkAdapterInfo> NetworkAdapters { get; }
    public string NetworkSummary => NetworkAdapters.Count == 1
        ? "1 adaptador detectado"
        : $"{NetworkAdapters.Count} adaptadores detectados";

    public ObservableCollection<ProcessRow> Processes { get; } = new();
    public ObservableCollection<ProcessRow> TopMemoryProcesses { get; } = new();
    public ObservableCollection<CleanCategory> CleanerCategories { get; } = new();
    public PointCollection MemoryHistoryPoints { get; private set; } = new();
    public PointCollection MemoryHistoryAreaPoints { get; private set; } = new();
    public string MemoryHistorySummary { get; private set; } = "Recopilando muestras...";
    public ICollectionView FilteredProcesses { get; }
    public ObservableCollection<CoreOption> Cores { get; } = new();
    public IReadOnlyList<string> PriorityOptions => ProcessManagerService.PriorityNames;

    public string VersionLine { get; }
    public string AppVersion { get; }

    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (_selectedCategory == value) return;
            _selectedCategory = value;
            OnPropertyChanged();
            RunOnUI(() => FilteredTweaks.Refresh());
            OnPropertyChanged(nameof(TweakSelectionSummary));
        }
    }
    public string TweakSearchText
    {
        get => _tweakSearchText;
        set
        {
            _tweakSearchText = value ?? "";
            OnPropertyChanged();
            RunOnUI(() => FilteredTweaks.Refresh());
            OnPropertyChanged(nameof(TweakSelectionSummary));
            OnPropertyChanged(nameof(VisibleTweakCount));
        }
    }
    public int VisibleTweakCount => FilteredTweaks?.Cast<Tweak>().Count() ?? 0;
    public string SelectedRiskFilter
    {
        get => _selectedRiskFilter;
        set
        {
            _selectedRiskFilter = value ?? "Todos los niveles";
            OnPropertyChanged();
            RunOnUI(() => FilteredTweaks.Refresh());
            OnPropertyChanged(nameof(TweakSelectionSummary));
            OnPropertyChanged(nameof(VisibleTweakCount));
        }
    }
    public string StatusText { get => _statusText; set { _statusText = value; OnPropertyChanged(); } }
    public bool IsBusy { get => _isBusy; set { _isBusy = value; OnPropertyChanged(); } }

    public long MemoryTotalMb
    {
        get => _memoryTotalMb;
        private set
        {
            _memoryTotalMb = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MemoryCompactText));
            OnPropertyChanged(nameof(MemorySummary));
        }
    }
    public long MemoryAvailableMb
    {
        get => _memoryAvailableMb;
        private set
        {
            _memoryAvailableMb = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MemoryCompactText));
            OnPropertyChanged(nameof(MemorySummary));
        }
    }
    public long MemoryUsedMb { get => _memoryUsedMb; private set { _memoryUsedMb = value; OnPropertyChanged(); } }
    public double MemoryUsedPercent
    {
        get => _memoryUsedPercent;
        private set
        {
            _memoryUsedPercent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MemoryPressureText));
            OnPropertyChanged(nameof(MemorySummary));
        }
    }
    public string MemorySummary => $"{MemoryAvailableMb:N0} MB disponibles de {MemoryTotalMb:N0} MB ({MemoryUsedPercent:0.#}% en uso)";
    /// <summary>Versión corta para la tira de indicadores de Inicio.</summary>
    public string MemoryCompactText => $"{MemoryAvailableMb:N0} de {MemoryTotalMb:N0} MB libres";
    public string MemoryPressureText => MemoryUsedPercent switch
    {
        >= 90 => "Crítica",
        >= 80 => "Alta",
        >= 60 => "Moderada",
        _ => "Holgada"
    };
    public string RamCleanResultText { get => _ramCleanResultText; set { _ramCleanResultText = value; OnPropertyChanged(); } }
    public string CleanResultText { get => _cleanResultText; set { _cleanResultText = value; OnPropertyChanged(); } }
    public string CleanerScanText { get => _cleanerScanText; set { _cleanerScanText = value; OnPropertyChanged(); } }
    public bool HasCleanerScan { get; private set; }
    public string SystemCpuText => _systemCpuPercent is null ? "—" : $"{_systemCpuPercent:0.#} %";
    public bool EngineRunning { get => _engineRunning; set { _engineRunning = value; OnPropertyChanged(); OnPropertyChanged(nameof(EngineStatusText)); } }
    public string EngineStatusText => EngineRunning ? "Motor activo en segundo plano" : "Motor detenido";

    /// <summary>true cuando la aplicación se ejecuta en modo portátil (sin motor residente).</summary>
    public bool IsPortable => AppMode.IsPortable;

    /// <summary>Texto de estado del motor: indica si no está disponible por modo portátil.</summary>
    public string EngineStatusTextExtended
    {
        get
        {
            if (AppMode.IsPortable) return "Motor residente no disponible en modo portátil.";
            return EngineRunning ? "Motor activo en segundo plano" : "Motor detenido";
        }
    }

    public ProcessRow? SelectedProcess
    {
        get => _selectedProcess;
        set
        {
            _selectedProcess = value;
            _selectedProcessDetails = value is null
                ? "Selecciona un proceso para ver su ruta y detalles."
                : _processService.GetProcessDetails(value.Id);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedProcessDetails));
            NotifyRuleState();
        }
    }
    public string SelectedProcessDetails => _selectedProcessDetails;
    public string SelectedPriority
    {
        get => _selectedPriority;
        set
        {
            if (_selectedPriority == value) return;
            _selectedPriority = value;
            OnPropertyChanged();
            NotifyRuleState();
        }
    }
    public string ProcessFilter
    {
        get => _processFilter;
        set
        {
            _processFilter = value ?? "";
            OnPropertyChanged();
            RunOnUI(() => FilteredProcesses.Refresh());
            OnPropertyChanged(nameof(ProcessCountText));
        }
    }
    public bool ShowSystemProcesses
    {
        get => _showSystemProcesses;
        set
        {
            _showSystemProcesses = value;
            OnPropertyChanged();
            RunOnUI(() => FilteredProcesses.Refresh());
            OnPropertyChanged(nameof(ProcessCountText));
        }
    }
    public string ProcessCountText => $"{Processes.Count(MatchesProcess)} de {Processes.Count}";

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
    public string GpuSaveConfirmationText
    {
        get => _gpuSaveConfirmationText;
        private set { _gpuSaveConfirmationText = value; OnPropertyChanged(); }
    }

    /// <summary>Estado de degradación cuando una llamada NVAPI excede su plazo.</summary>
    public string GpuFaultText => _gpuControl.IsFaulted ? _gpuControl.FaultMessage : "";
    public Visibility GpuFaultVisibility => _gpuControl.IsFaulted ? Visibility.Visible : Visibility.Collapsed;

    private void MarkGpuFault(string message)
    {
        _gpuControl.MarkFaulted(message);
        OnPropertyChanged(nameof(GpuFaultText));
        OnPropertyChanged(nameof(GpuFaultVisibility));
    }

    public GpuSnapshot GpuStatus
    {
        get => _gpuStatus;
        private set
        {
            _gpuStatus = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(GpuAvailabilityText));
            OnPropertyChanged(nameof(GpuNameText));
            OnPropertyChanged(nameof(GpuTemperatureText));
            OnPropertyChanged(nameof(GpuTemperatureValueText));
            OnPropertyChanged(nameof(GpuTemperatureStatusText));
            OnPropertyChanged(nameof(GpuFanPercentText));
            OnPropertyChanged(nameof(GpuFanRpmText));
            OnPropertyChanged(nameof(GpuDriverText));
            OnPropertyChanged(nameof(GpuFanSpeedText));
            OnPropertyChanged(nameof(GpuFanCapabilityText));
            OnPropertyChanged(nameof(GpuCoreClockText));
            OnPropertyChanged(nameof(GpuMemoryClockText));
            OnPropertyChanged(nameof(GpuVoltageText));
            OnPropertyChanged(nameof(GpuModeText));
            OnPropertyChanged(nameof(GpuTelemetryDetail));
        }
    }

    public ObservableCollection<GpuFanPoint> GpuFanPoints { get; } = new();
    public ObservableCollection<GpuVfPoint> GpuVfPoints { get; } = new();
    public string GpuVfStatusText { get => _gpuVfStatusText; set { _gpuVfStatusText = value; OnPropertyChanged(); } }
    public string GpuNameText => GpuStatus.IsAvailable ? GpuStatus.Name : "GPU NVIDIA no detectada";
    public string GpuAvailabilityText => !GpuStatus.IsAvailable
        ? "Solo lectura / no disponible"
        : System.IsAdministrator
            ? "NVAPI activa · administrador"
            : "NVAPI activa · se requiere administrador para aplicar";
    public string GpuTemperatureText => GpuStatus.IsAvailable ? $"{GpuStatus.TemperatureC} °C" : "—";
    public string GpuTemperatureValueText => GpuStatus.IsAvailable ? GpuStatus.TemperatureC.ToString() : "—";
    public string GpuTemperatureStatusText => !GpuStatus.IsAvailable ? "Sin datos"
        : GpuStatus.TemperatureC >= 90 ? "Crítica"
        : GpuStatus.TemperatureC >= 83 ? "Alta"
        : GpuStatus.TemperatureC >= 75 ? "Elevada" : "Estable";
    public string GpuFanPercentText => GpuStatus.IsAvailable ? GpuStatus.FanPercent.ToString() : "—";
    public string GpuFanRpmText => GpuStatus.IsAvailable ? $"{GpuStatus.FanRpm:N0} RPM" : "Sin datos";
    public string GpuDriverText => !GpuStatus.IsAvailable ? "Controlador NVIDIA no disponible"
        : string.IsNullOrWhiteSpace(GpuStatus.DriverVersion) ? "NVAPI conectada"
        : $"Controlador {GpuStatus.DriverVersion}";
    public string GpuFanSpeedText => GpuStatus.IsAvailable
        ? $"{GpuStatus.FanPercent}% · {GpuStatus.FanRpm:N0} RPM" : "—";
    public string GpuFanCapabilityText => !GpuStatus.IsAvailable
        ? "Capacidad del ventilador: desconocida (NVAPI no disponible)."
        : GpuStatus.CanStopFanAtIdle
            ? "Esta GPU admite parada del ventilador en reposo: la curva puede bajar hasta 0%."
            : $"El controlador exige un giro mínimo del {GpuStatus.FanMinimumLevel}%; la curva no bajará de ahí.";
    public string GpuCoreClockText => GpuStatus.IsAvailable ? $"{GpuStatus.CoreClockMhz:N0} MHz" : "—";
    public string GpuMemoryClockText => GpuStatus.IsAvailable ? $"{GpuStatus.MemoryClockMhz:N0} MHz" : "—";
    public string GpuVoltageText => !GpuStatus.IsAvailable || GpuStatus.VoltageMv <= 0
        ? "No soportado" : $"{GpuStatus.VoltageMv:N0} mV";
    public string GpuModeText => GpuStatus.IsAvailable ? GpuStatus.FanMode : "—";
    public string GpuTelemetryDetail => string.IsNullOrWhiteSpace(GpuStatus.LastError)
        ? "Telemetría NVAPI en tiempo real."
        : GpuStatus.LastError;

    public string GpuResultText { get => _gpuResultText; private set { _gpuResultText = value; OnPropertyChanged(); } }
    public bool GpuCanControl => GpuStatus.IsAvailable && !_gpuLaptop;

    /// <summary>Indica si el equipo es un portátil. En portátiles el control manual del
    /// ventilador permanece bloqueado por política de seguridad térmica OEM.</summary>
    public bool GpuIsLaptop
    {
        get => _gpuLaptop;
        private set
        {
            if (_gpuLaptop == value) return;
            _gpuLaptop = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(GpuFanControlAvailable));
            OnPropertyChanged(nameof(GpuCanControl));
        }
    }

    /// <summary>El control manual del ventilador y de la curva está disponible (solo sobremesa).</summary>
    public bool GpuFanControlAvailable => GpuStatus.IsAvailable && !_gpuLaptop;

    /// <summary>Visibilidad del gráfico y editor de la curva del ventilador (solo en modo manual).</summary>
    public Visibility GpuFanCurveEditorVisible => _gpuFanCurveEnabled
        ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Visibilidad del mensaje de estado automático (solo en modo automático).</summary>
    public Visibility GpuFanCurveAutoVisible => _gpuFanCurveEnabled
        ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Número de GPU NVIDIA físicas detectadas.</summary>
    public int GpuCount => _gpuControl.GpuCount;

    /// <summary>Índice de la GPU seleccionada para control.</summary>
    public int GpuSelectedIndex
    {
        get => _gpuControl.SelectedGpuIndex;
        set
        {
            if (value < 0 || value >= _gpuControl.GpuCount || value == _gpuControl.SelectedGpuIndex) return;
            if (Settings.GpuFanCurveEnabled || Settings.GpuTuningApplied || Settings.GpuVfEnabled
                || Settings.GpuVfApplied || _gpuControl.IsFanManual)
            {
                GpuResultText = "Restaura los valores predeterminados antes de cambiar de GPU. "
                    + "Así el motor no puede redirigir una configuración activa a otro adaptador.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                OnPropertyChanged();
                return;
            }
            if (!_gpuControl.SelectGpu(value))
            {
                GpuResultText = "No se pudo seleccionar esa GPU. Actualiza la lista e inténtalo de nuevo.";
                OnPropertyChanged();
                return;
            }
            Settings.GpuSelectedIndex = value;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            OnPropertyChanged(nameof(GpuSelectedGpuName));
            GpuFanPoints.Clear();
            GpuVfPoints.Clear();
            _ = RefreshGpuAsync();
        }
    }

    /// <summary>Nombre de la GPU seleccionada.</summary>
    public string GpuSelectedGpuName => _gpuControl.SelectedGpuName;

    /// <summary>Nombres de todas las GPU NVIDIA detectadas.</summary>
    public IReadOnlyList<string> GpuNames => _gpuControl.GpuNames;

    /// <summary>Visibilidad del selector de GPU (solo cuando hay más de una detectada).</summary>
    public Visibility GpuSelectorVisible => GpuCount > 1
        ? Visibility.Visible : Visibility.Collapsed;

    public int GpuCoreOffsetMhz
    {
        get => _gpuCoreOffsetMhz;
        set
        {
            _gpuCoreOffsetMhz = Math.Clamp(value, -300, 300);
            Settings.GpuCoreOffsetMhz = _gpuCoreOffsetMhz;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }

    public int GpuMemoryOffsetMhz
    {
        get => _gpuMemoryOffsetMhz;
        set
        {
            _gpuMemoryOffsetMhz = Math.Clamp(value, -1000, 1500);
            Settings.GpuMemoryOffsetMhz = _gpuMemoryOffsetMhz;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }

    public int GpuVoltageOffsetMv
    {
        get => _gpuVoltageOffsetMv;
        set
        {
            _gpuVoltageOffsetMv = Math.Clamp(value, -200, 100);
            Settings.GpuVoltageOffsetMv = _gpuVoltageOffsetMv;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }

    /// <summary>Desplazamiento global de frecuencia de la curva V/F, anulado al editar la gráfica a mano.</summary>
    public int GpuVfFrequencyOffsetMhz
    {
        get => _gpuVfFrequencyOffsetMhz;
        set
        {
            var clamped = Math.Clamp(value, -300, 300);
            // El controlador solo admite desplazamientos de la rejilla de la curva.
            var step = GpuVfCurveMath.GetFrequencyStepMhz(GpuVfPoints);
            if (step > 1) clamped = GpuVfCurveMath.SnapToFrequencyStep(clamped, step);
            if (_gpuVfFrequencyOffsetMhz == clamped) return;
            _gpuVfFrequencyOffsetMhz = clamped;
            Settings.GpuVfFrequencyOffsetMhz = _gpuVfFrequencyOffsetMhz;
            // La curva guardada ya no coincide con lo que se aplicará la próxima vez.
            InvalidateGpuVfApplied();
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Marca la curva V/F guardada como no aplicada y descarta los deltas antiguos. Sin esto,
    /// apagar y volver a encender el toggle reaplicaría una curva distinta a la editada.
    /// </summary>
    private void InvalidateGpuVfApplied()
    {
        Settings.GpuVfApplied = false;
        if (Settings.GpuVfTargets.Count > 0) Settings.GpuVfTargets.Clear();
        if (Settings.GpuVfDeltas.Count > 0) Settings.GpuVfDeltas.Clear();
    }

    /// <summary>Guarda los puntos visibles de la curva V/F (máximo ocho).</summary>
    public void SetGpuVfControlPoints(IReadOnlyList<GpuVfControlPoint> points)
    {
        Settings.GpuVfControlPoints = GpuVfCurveMath.Normalize(points);
        InvalidateGpuVfApplied();
        _settingsService.ScheduleSave();
    }

    /// <summary>Guarda la cantidad de controles V/F distribuidos sobre los voltajes reales.</summary>
    public void SetGpuVfPointCount(int count)
    {
        var normalized = Math.Clamp(count, 2, GpuVfCurveMath.MaxControlPoints);
        if (Settings.GpuVfPointCount == normalized) return;
        Settings.GpuVfPointCount = normalized;
        InvalidateGpuVfApplied();
        _settingsService.ScheduleSave();
    }

    /// <summary>
    /// Registra si la forma de la curva se editó manualmente. El desplazamiento global se
    /// mantiene y se suma a los puntos, lo que permite combinar undervolt y overclock.
    /// </summary>
    public void SetGpuVfManualEdited(bool edited)
    {
        if (Settings.GpuVfManualEdited == edited) return;
        Settings.GpuVfManualEdited = edited;
        if (edited) InvalidateGpuVfApplied();
        _settingsService.ScheduleSave();
    }

    public bool GpuFanCurveEnabled
    {
        get => _gpuFanCurveEnabled;
        set
        {
            if (_gpuFanCurveEnabled == value) return;
            if (value && _gpuLaptop)
            {
                // En portátiles el control manual del ventilador permanece bloqueado:
                // la refrigeración pertenece al sistema térmico OEM compartido CPU/GPU.
                GpuResultText = "El control manual del ventilador está bloqueado en este portátil.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                return;
            }
            _gpuFanCurveEnabled = value;
            Settings.GpuFanCurveEnabled = value;
            // El ventilador pasa a control manual: el motor deberá liberarlo al arrancar si la
            // sesión termina antes de volver al automático.
            if (value) Settings.GpuFanManualActive = true;
            OnPropertyChanged();
            OnPropertyChanged(nameof(GpuCurveStateText));
            OnPropertyChanged(nameof(GpuFanCurveEditorVisible));
            OnPropertyChanged(nameof(GpuFanCurveAutoVisible));
            // Ni el guardado del JSON ni NVAPI se ejecutan en el hilo de UI. File.Replace puede
            // esperar a otro proceso (el motor) y cada conmutación invalida la anterior.
            // El token avisa al motor de que el usuario reanudó la curva tras una parada térmica.
            Settings.GpuFanCurveToken++;
            GpuRuntimeState.ClearFanCurveSuspension();
            var request = Interlocked.Increment(ref _fanAutoRequest);
            _ = SaveSettingsAsync(request);
            if (value)
            {
                _gpuControl.ResumeCurve();
                GpuResultText = "Curva activa: se evaluará en cada actualización de telemetría.";
            }
            else
            {
                GpuResultText = "Devolviendo el ventilador al modo automático...";
                _ = SetFanAutoAsync(request);
            }
        }
    }


    /// <summary>Guarda los ajustes sin bloquear la interfaz.</summary>
    private async Task SaveSettingsAsync(int request)
    {
        try
        {
            await Task.Run(_settingsService.Save);
        }
        catch (Exception ex)
        {
            if (request != Volatile.Read(ref _fanAutoRequest)) return;
            AppendLog("[GPU] No se pudo guardar la configuración: " + ex.Message, LogLevel.Warning);
        }
    }

    private async Task SetFanAutoAsync(int request)
    {
        try
        {
            var restore = Task.Run(_gpuControl.SetFanAuto);
            if (await Task.WhenAny(restore, Task.Delay(2500)) != restore)
            {
                if (request != Volatile.Read(ref _fanAutoRequest)) return;
                GpuResultText = "El controlador tardó demasiado; no se pudo confirmar el modo automático.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                return;
            }

            var result = await restore;
            if (request != Volatile.Read(ref _fanAutoRequest)) return; // el usuario ya cambió de estado
            if (result.Success && Settings.GpuFanManualActive)
            {
                Settings.GpuFanManualActive = false;
                _settingsService.ScheduleSave();
            }
            GpuResultText = result.Message;
            AppendLog("[GPU] " + result.Message,
                result.Success ? LogLevel.Info : LogLevel.Warning);
        }
        catch (Exception ex)
        {
            if (request != Volatile.Read(ref _fanAutoRequest)) return;
            GpuResultText = "No se pudo devolver el ventilador al automático: " + ex.Message;
            AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
        }
    }

    public string GpuCurveStateText => _gpuControl.CurveSuspended
        || (_gpuFanCurveEnabled && GpuRuntimeState.IsFanCurveSuspended)
        ? "Detenida por seguridad · pulsa Aplicar curva para reanudar"
        : _gpuFanCurveEnabled ? "Manual · curva activa" : "Automático · control del controlador";

    /// <summary>
    /// Toggle de la curva V/F. Guardar, leer y escribir NVAPI siempre en segundo plano;
    /// conmutarlo no pone IsBusy ni deshabilita ningún control de la ventana.
    /// </summary>
    public bool GpuVfEnabled
    {
        get => _gpuVfEnabled;
        set
        {
            if (_gpuVfEnabled == value) return;
            _gpuVfEnabled = value;
            Settings.GpuVfEnabled = value;
            // GpuVfApplied solo se borra después de una restauración NVAPI confirmada.
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            OnPropertyChanged(nameof(GpuVfCurveVisible));

            var request = Interlocked.Increment(ref _vfToggleRequest);
            if (value)
                _ = ActivateGpuVfAsync(request);
            else
                _ = DeactivateGpuVfAsync(request);
        }
    }

    public Visibility GpuVfCurveVisible => _gpuVfEnabled ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Se dispara cuando la curva V/F ha sido publicada y el gráfico debe sincronizarse.</summary>
    public event Action? GpuVfCurveUpdated;

    /// <summary>Cargas de GPU con un plazo máximo: una llamada nativa colgada no congela la UI.</summary>
    private static async Task<(bool Completed, T? Result)> WaitWithTimeout<T>(Task<T> task, int timeoutMs)
    {
        if (await Task.WhenAny(task, Task.Delay(timeoutMs)) != task) return (false, default);
        return (true, await task);
    }

    private void ShowGpuConfirmation(string message)
    {
        var request = Interlocked.Increment(ref _confirmationRequest);
        GpuSaveConfirmationText = message;
        _ = Task.Run(async () =>
        {
            await Task.Delay(2500);
            if (request != Volatile.Read(ref _confirmationRequest)) return;
            RunOnUI(() => GpuSaveConfirmationText = "");
        });
    }

    public MainViewModel()
    {
        var version = Assembly.GetEntryAssembly()?.GetName().Version;
        AppVersion = version is null ? "0.4.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        VersionLine = $"v{AppVersion}  ·  Windows 10 / 11";

        System = _systemInfo.GetSnapshot();
        NetworkAdapters = NetworkInfoService.GetAdapters();
        _engineLauncher = new EngineLauncher();
        _tweakService = new TweakService(_backup, _systemInfo);
        var isUiShot = Environment.GetCommandLineArgs().Any(argument =>
            argument.StartsWith("--ui-shot", StringComparison.OrdinalIgnoreCase));

        if (!isUiShot)
        {
            // El tweak de ubicación fue retirado. Si una versión anterior dejó un respaldo,
            // se recupera únicamente ese valor guardado por GearShift; nunca se pisa una
            // preferencia ajena a la aplicación.
            _ = Task.Run(() =>
            {
                try
                {
                    if (_tweakService.RestoreRemovedLocationTweak(out var message)
                        && !string.IsNullOrWhiteSpace(message))
                        AppendLog("[PRIVACIDAD] " + message, LogLevel.Success);
                    else if (!string.IsNullOrWhiteSpace(message))
                        AppendLog("[PRIVACIDAD] " + message, LogLevel.Warning);
                }
                catch (Exception ex)
                {
                    AppendLog("[PRIVACIDAD] No se pudo migrar el tweak de ubicación retirado: " + ex.Message,
                        LogLevel.Warning);
                }
            });
        }

        if (!isUiShot && !AppMode.IsPortable)
        {
            // Puede invocar PowerShell para migrar la tarea programada: nunca en el hilo de UI.
            _ = Task.Run(() =>
            {
                try
                {
                    // El arranque configurado con la denominación anterior pasa a la vigente.
                    if (StartupService.MigrateLegacyStartup())
                    {
                        Settings.RunAtStartup = true;
                        _settingsService.ScheduleSave();
                        // Sin nombre no se avisa a ninguna vinculación: la casilla de
                        // arranque automático se quedaría desincronizada. El aviso sale
                        // del hilo de fondo, así que se entrega al hilo de la interfaz.
                        RunOnUI(() => OnPropertyChanged(nameof(RunAtStartup)));
                    }

                    if (Settings.RunAtStartup)
                    {
                        var status = StartupService.EnsureTaskPersists();
                        if (status == "FIXED")
                            AppendLog("[ARRANQUE] La tarea programada del motor ya no se detiene por inactividad.",
                                LogLevel.Success);
                    }
                }
                catch (Exception ex) { AppendLog("[ARRANQUE] " + ex.Message, LogLevel.Warning); }
            });
        }

        // Se conservan todos los ajustes y se marca cuáles admite este equipo. Los que no
        // corresponden a su versión o build no se pueden aplicar, pero siguen disponibles
        // para revertir si ya estaban aplicados.
        _catalogTweaks = TweakCatalog.CreateAll();
        foreach (var tweak in _catalogTweaks) tweak.IsSupported = IsTargetSupported(tweak, System);
        foreach (var t in _catalogTweaks.Where(t => !t.IsAction))
        {
            t.PropertyChanged += Tweak_PropertyChanged;
            AllTweaks.Add(t);
        }

        FilteredTweaks = CollectionViewSource.GetDefaultView(AllTweaks);
        FilteredTweaks.Filter = Filter;
        DebloatTweaks = new ListCollectionView(AllTweaks);
        DebloatTweaks.Filter = item => item is Tweak tweak
            && tweak.Category == TweakCategory.Debloat
            && tweak.IsSupported
            && MatchesListSearch(tweak, DebloatSearchText);
        RevertibleTweaks = new ListCollectionView(AllTweaks);
        RevertibleTweaks.Filter = item => item is Tweak tweak
            && tweak.CanRevert
            && MatchesListSearch(tweak, RevertSearchText);

        FilteredLogEntries = new ListCollectionView(LogEntries);
        FilteredLogEntries.Filter = item => item is LogEntry entry && MatchesLogFilter(entry);

        _tweakService.LoadSavedStates(AllTweaks);
        FilteredProcesses = CollectionViewSource.GetDefaultView(Processes);
        FilteredProcesses.Filter = o => o is ProcessRow row && MatchesProcess(row);
        FilteredProcesses.SortDescriptions.Add(new SortDescription(nameof(ProcessRow.MemoryMb), ListSortDirection.Descending));

        RefreshMemory();

        _gpuControl.Log += (level, message) => AppendLog(message, level switch
        {
            GpuLogLevel.Warning => LogLevel.Warning,
            GpuLogLevel.Error => LogLevel.Error,
            _ => LogLevel.Info
        });
        _gpuCoreOffsetMhz = Settings.GpuCoreOffsetMhz;
        _gpuMemoryOffsetMhz = Settings.GpuMemoryOffsetMhz;
        _gpuVoltageOffsetMv = Settings.GpuVoltageOffsetMv;
        _gpuVfFrequencyOffsetMhz = Settings.GpuVfFrequencyOffsetMhz;
        foreach (var point in Settings.GpuFanPoints)
            GpuFanPoints.Add(new GpuFanPoint(point.TemperatureC, point.FanPercent));
        foreach (var rule in Settings.ProcessRules) ProcessRules.Add(rule);
        foreach (var profile in Settings.GpuProfiles) GpuProfiles.Add(profile);
        SelectedGpuProfile = GpuProfiles.FirstOrDefault();
        _gpuFanCurveEnabled = Settings.GpuFanCurveEnabled;
        _gpuVfEnabled = Settings.GpuVfEnabled;
        if (_gpuVfEnabled)
        {
            _gpuVfStatusText = Settings.GpuVfApplied
                ? "Curva V/F activa en segundo plano. Pulsa «Cargar curva» para editarla."
                : "Modo manual sin curva leída. Pulsa «Cargar curva» para empezar.";
        }

        // Política de seguridad: en portátiles el control manual del ventilador queda bloqueado.
        // Forzarlo a false también si la configuración trae un valor heredado de un sobremesa.
        _gpuControl.IsLaptop = System.IsLaptop;
        GpuIsLaptop = System.IsLaptop;
        if (System.IsLaptop && _gpuFanCurveEnabled)
        {
            _gpuFanCurveEnabled = false;
            Settings.GpuFanCurveEnabled = false;
            Settings.GpuFanManualActive = false;
        }

        _ = InitializeGpuAsync();

        AppendLog($"Sistema detectado: {System.Summary}. Admin: {(System.IsAdministrator ? "sí" : "no")}.");
        if (!System.IsSupported) AppendLog("Advertencia: versión de Windows no reconocida como Windows 10/11; algunos ajustes pueden no aplicar.", LogLevel.Warning);
        AppendLog($"Equipo detectado: {System.DeviceType}. Perfil sugerido: {ProfileCatalog.Get(ProfileCatalog.Suggest(System)).Name}.");
        AppendLog("Detectando estado real de los ajustes en segundo plano...");
    }

    private static bool MatchesListSearch(Tweak tweak, string search)
    {
        var query = search.Trim();
        if (query.Length == 0) return true;

        return tweak.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || tweak.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || tweak.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (tweak.Notes?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || tweak.StatusNote.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesLogFilter(LogEntry entry)
    {
        var levelMatches = LogLevelFilter switch
        {
            "Información" => entry.Level == LogLevel.Info,
            "Avisos" => entry.Level == LogLevel.Warning,
            "Errores" => entry.Level == LogLevel.Error,
            _ => true
        };
        if (!levelMatches) return false;

        var query = LogSearchText.Trim();
        return query.Length == 0 || entry.Message.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private bool Filter(object obj)
    {
        if (obj is not Tweak t || t.Category == TweakCategory.Debloat)
            return false;

        // Fuera de su versión o build, un ajuste solo permanece si se puede revertir.
        if (!t.IsSupported && !t.IsApplied && !t.HasRestoreData) return false;

        var categoryMatches = SelectedCategory switch
        {
            "Todos" => true,
            "Recomendados" => t.Recommended,
            "Privacidad" => t.Category == TweakCategory.Privacidad,
            "Rendimiento" => t.Category == TweakCategory.Rendimiento,
            "Red" => t.Category == TweakCategory.Red,
            "Gaming" => t.Category == TweakCategory.Gaming,
            "Sistema" => t.Category == TweakCategory.Sistema,
            "Apariencia" => t.Category == TweakCategory.Apariencia,
            _ => true
        };
        if (!categoryMatches) return false;

        if (SelectedRiskFilter != "Todos los niveles"
            && !string.Equals(t.Risk.ToString(), SelectedRiskFilter, StringComparison.OrdinalIgnoreCase))
            return false;

        var query = TweakSearchText.Trim();
        if (query.Length == 0) return true;

        return t.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || t.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || t.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (t.Notes?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || t.Category.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void Tweak_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Tweak.IsSelected))
        {
            OnPropertyChanged(nameof(TweakSelectionSummary));
            OnPropertyChanged(nameof(RevertibleSelectionSummary));
            OnPropertyChanged(nameof(HasTweakSelection));
            OnPropertyChanged(nameof(HasRevertSelection));
            if (sender is Tweak { Category: TweakCategory.Debloat })
            {
                OnPropertyChanged(nameof(DebloatSelectionSummary));
                OnPropertyChanged(nameof(HasDebloatSelection));
            }
        }
        else if (e.PropertyName is nameof(Tweak.IsApplied) or nameof(Tweak.IsStateVerified)
            or nameof(Tweak.HasRestoreData) or nameof(Tweak.CanRevert) or nameof(Tweak.CanApply))
        {
            OnPropertyChanged(nameof(HasTweakSelection));
            OnPropertyChanged(nameof(HasDebloatSelection));
            OnPropertyChanged(nameof(HasRevertSelection));
            OnPropertyChanged(nameof(TweakSummaryShort));
            RunOnUI(() =>
            {
                DebloatTweaks.Refresh();
                RevertibleTweaks.Refresh();
            });
            OnPropertyChanged(nameof(DebloatVisibleCount));
            OnPropertyChanged(nameof(DebloatSelectionSummary));
            OnPropertyChanged(nameof(RevertibleCount));
            OnPropertyChanged(nameof(RevertibleVisibleCount));
            OnPropertyChanged(nameof(RevertibleSelectionSummary));
        }
    }

    /// <summary>
    /// Un ajuste solo entra en la lista si su sistema y su build coinciden: los de Windows 11
    /// aparecen únicamente a partir de la compilación donde funcionan (por ejemplo Recall en 24H2).
    /// </summary>
    private static bool IsTargetSupported(Tweak t, SystemSnapshot s)
    {
        var target = t.Target switch
        {
            WindowsTarget.Windows11Only => s.IsWindows11,
            WindowsTarget.Windows10Only => s.IsWindows10,
            _ => true
        };
        return target && t.MatchesBuild(s.BuildNumber);
    }

    public void SelectRecommended()
    {
        foreach (var t in AllTweaks.Where(t => t.Category != TweakCategory.Debloat))
            t.IsSelected = t.Recommended && t.Risk == RiskLevel.Seguro && t.CanApply && !t.IsAction;
        RunOnUI(() => FilteredTweaks.Refresh());
        AppendLog("TWEAKS recomendados seleccionados. Debloat se gestiona por separado.");
    }

    public void SelectVisibleTweaks()
    {
        foreach (var t in FilteredTweaks.Cast<Tweak>())
            if (t.CanApply) t.IsSelected = true;
        AppendLog("Se marcaron los tweaks visibles que todavía no están aplicados.");
    }

    public void ClearVisibleTweaks()
    {
        foreach (var t in FilteredTweaks.Cast<Tweak>())
            t.IsSelected = false;
        AppendLog("Se limpió la selección de los tweaks visibles.");
    }

    public void ClearSelection()
    {
        foreach (var t in AllTweaks.Where(t => t.Category != TweakCategory.Debloat))
            t.IsSelected = false;
        RunOnUI(() => FilteredTweaks.Refresh());
    }

    public void SelectAllDebloat()
    {
        foreach (var tweak in AllTweaks.Where(t => t.Category == TweakCategory.Debloat))
            tweak.IsSelected = tweak.CanApply;
        AppendLog("Todos los paquetes Debloat disponibles fueron seleccionados.");
    }

    public void ClearDebloatSelection()
    {
        foreach (var tweak in AllTweaks.Where(t => t.Category == TweakCategory.Debloat))
            tweak.IsSelected = false;
        OnPropertyChanged(nameof(DebloatSelectionSummary));
    }

    public void ApplyDebloatProfile(DebloatProfileKind kind)
    {
        var profile = DebloatProfileCatalog.Get(kind);
        ClearDebloatSelection();

        int count = 0;
        foreach (var tweak in AllTweaks.Where(t => t.Category == TweakCategory.Debloat))
        {
            if (!tweak.CanApply || !profile.Includes(tweak)) continue;
            tweak.IsSelected = true;
            count++;
        }

        StatusText = $"Debloat {profile.Name}: {count} operaciones seleccionadas. Revisa la lista antes de ejecutar.";
        AppendLog($"Perfil Debloat '{profile.Name}': {count} operaciones seleccionadas. {profile.Description}");
        OnPropertyChanged(nameof(DebloatSelectionSummary));
    }

    public (int ok, int fail) ApplyDebloatSelected() => ApplySelected(TweakCategory.Debloat);

    public void ApplyProfile(ProfileKind kind)
    {
        var profile = ProfileCatalog.Get(kind);
        foreach (var t in AllTweaks.Where(t => t.Category != TweakCategory.Debloat))
            t.IsSelected = false;

        int count = 0;
        foreach (var t in AllTweaks)
        {
            if (t.Category == TweakCategory.Debloat || !t.CanApply)
                continue;
            if (profile.Includes(t, System)) { t.IsSelected = true; count++; }
        }

        StatusText = $"Perfil {profile.Name}: {count} tweaks seleccionados. Revisa la lista y confirma Aplicar.";
        AppendLog($"Perfil '{profile.Name}': {count} tweaks seleccionados. {profile.Description}");
        RunOnUI(() => FilteredTweaks.Refresh());
    }

    public void RefreshStates()
    {
        StatusText = "Detectando estado real de ajustes...";
        _tweakService.RefreshAppliedStates(AllTweaks);
        var appliedCount = AllTweaks.Count(t => t.IsStateVerified && t.IsApplied);
        var unknownCount = AllTweaks.Count(t => !t.IsStateVerified);
        StatusText = unknownCount == 0
            ? $"Escaneo completado: {appliedCount} ajustes aplicados; todos verificados."
            : $"Escaneo completado: {appliedCount} aplicados; {unknownCount} no se pudieron verificar.";
        AppendLog(StatusText, unknownCount == 0 ? LogLevel.Success : LogLevel.Warning);
        RunOnUI(() =>
        {
            FilteredTweaks.Refresh();
            DebloatTweaks.Refresh();
            RevertibleTweaks.Refresh();
        });
        OnPropertyChanged(nameof(DebloatVisibleCount));
        OnPropertyChanged(nameof(DebloatSelectionSummary));
        OnPropertyChanged(nameof(RevertibleCount));
        OnPropertyChanged(nameof(RevertibleVisibleCount));
        OnPropertyChanged(nameof(RevertibleSelectionSummary));
        OnPropertyChanged(nameof(TweakSummaryShort));
        OnPropertyChanged(nameof(VisibleTweakCount));
    }

    /// <summary>Escaneo en segundo plano para el atajo F5 y el botón Actualizar.</summary>
    public Task RefreshStatesAsync() => Task.Run(RefreshStates);

    /// <summary>Ejecuta trabajo bloqueante en segundo plano desde el hilo de UI.</summary>
    /// <remarks>
    /// El view model se captura aquí y no dentro del manejador del evento: DataContext es un
    /// DependencyObject y leerlo desde el subproceso de trabajo cierra la aplicación con
    /// InvalidOperationException. Las vistas reciben la instancia como parámetro.
    /// </remarks>
    public async Task RunBusyAsync(Action<MainViewModel> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await Task.Run(() => work(this)); }
        finally { IsBusy = false; }
    }

    public (int ok, int fail) ApplySelected() => ApplySelected(null);

    private (int ok, int fail) ApplySelected(TweakCategory? category)
    {
        int ok = 0, fail = 0;
        var targets = AllTweaks.Where(x => x.IsSelected && x.CanApply
            && (category.HasValue ? x.Category == category.Value : x.Category != TweakCategory.Debloat)).ToList();
        foreach (var t in targets)
        {
            StatusText = $"Aplicando: {t.Name}...";
            var res = _tweakService.Apply(t, message => AppendLog(message));
            AppendLog($"[APLICAR] {t.Name}: {(res.Success ? "OK" : "ERROR")} - {res.Message}",
                res.Success ? LogLevel.Success : LogLevel.Error);
            if (res.Success) ok++; else fail++;
            t.IsSelected = false;
        }
        _tweakService.RefreshAppliedStates(AllTweaks);
        StatusText = $"Aplicación completada. OK: {ok}, errores: {fail}.";
        RunOnUI(() => FilteredTweaks.Refresh());
        return (ok, fail);
    }

    public void SelectAllRevertible()
    {
        foreach (var tweak in AllTweaks.Where(t => t.CanRevert))
            tweak.IsSelected = true;
        OnPropertyChanged(nameof(RevertibleSelectionSummary));
    }

    public void ClearRevertSelection()
    {
        foreach (var tweak in AllTweaks.Where(t => t.CanRevert))
            tweak.IsSelected = false;
        OnPropertyChanged(nameof(RevertibleSelectionSummary));
    }

    public (int ok, int fail) RevertSelected()
    {
        int ok = 0, fail = 0;
        var targets = AllTweaks.Where(t => t.IsSelected && t.CanRevert).ToList();
        foreach (var tweak in targets)
        {
            StatusText = $"Revirtiendo: {tweak.Name}...";
            var result = _tweakService.Revert(tweak, message => AppendLog(message));
            AppendLog($"[REVERTIR] {tweak.Name}: {(result.Success ? "OK" : "ERROR")} - {result.Message}",
                result.Success ? LogLevel.Success : LogLevel.Error);
            if (result.Success) ok++; else fail++;
            tweak.IsSelected = false;
        }

        _tweakService.RefreshAppliedStates(AllTweaks);
        StatusText = $"Reversión completada. OK: {ok}, errores: {fail}.";
        RunOnUI(() =>
        {
            FilteredTweaks.Refresh();
            DebloatTweaks.Refresh();
            RevertibleTweaks.Refresh();
        });
        OnPropertyChanged(nameof(RevertibleCount));
        OnPropertyChanged(nameof(RevertibleSelectionSummary));
        return (ok, fail);
    }

    /// <summary>Hay ajustes de GPU elegidos por el usuario que se pueden restaurar.</summary>
    public bool HasGpuChanges => Settings.GpuFanCurveEnabled || Settings.GpuTuningApplied
        || Settings.GpuVfEnabled || Settings.GpuVfApplied;

    /// <summary>
    /// Revierte todo lo que tiene respaldo, devuelve la GPU y los programas de inicio a su
    /// estado original, y detiene el motor. El motor se detiene primero: si sigue activo
    /// puede volver a escribir ventilador y energía mientras se restaura.
    /// Devuelve un resumen parte por parte; <c>Complete</c> es falso si alguna parte falló.
    /// </summary>
    public async Task<(string Summary, bool Complete)> UndoEverythingAsync()
    {
        if (IsBusy) return ("No se ejecutó: hay otra tarea en curso.", false);
        IsBusy = true;
        var lines = new List<string>();
        var complete = true;
        try
        {
            StatusText = "Deshaciendo todos los cambios...";
            await StopEngineAsync();
            var engineStopped = !EngineRunning;

            var tweaks = await Task.Run(() =>
                _tweakService.RevertAllAvailable(_catalogTweaks, message => AppendLog(message)));
            AppendLog($"[DESHACER] Ajustes: {tweaks.Restored} restaurados, {tweaks.Failed} con error, "
                + $"{tweaks.Unavailable} sin restauración automática.",
                tweaks.Failed == 0 ? LogLevel.Success : LogLevel.Warning);
            lines.Add(tweaks.Failed == 0
                ? $"Ajustes: {tweaks.Restored} restaurados."
                : $"Ajustes: {tweaks.Restored} restaurados, {tweaks.Failed} con error.");
            if (tweaks.Failed > 0) complete = false;
            if (tweaks.Unavailable > 0)
                lines.Add($"Sin restauración automática: {tweaks.Unavailable} ajustes.");

            var (startupOk, startupRestored) = RestoreStartup();
            lines.Add(startupOk
                ? $"Programas de inicio: {startupRestored} restaurados."
                : "Programas de inicio: no se pudieron restaurar.");
            if (!startupOk) complete = false;

            // ResetGpuDefaultsAsync comprueba IsBusy: hay que liberarlo antes de llamarlo.
            IsBusy = false;
            var gpu = await ResetGpuDefaultsAsync();
            IsBusy = true;
            lines.Add(gpu switch
            {
                GpuUndoOutcome.Restored => "GPU: valores guardados restaurados.",
                GpuUndoOutcome.Nothing => "GPU: sin cambios que restaurar.",
                GpuUndoOutcome.NoBaseline => "GPU: no se restauró; no hay una línea base válida.",
                _ => "GPU: no se pudo restaurar. Revisa el registro."
            });
            if (gpu is GpuUndoOutcome.NoBaseline or GpuUndoOutcome.Failed) complete = false;

            lines.Add(engineStopped ? "Motor: detenido." : "Motor: no se pudo detener.");
            if (!engineStopped) complete = false;

            RefreshStates();
            lines.Add(complete ? "Deshacer completo." : "Deshacer incompleto: revisa el registro.");
            StatusText = complete
                ? "Deshacer completo: ajustes, inicio y GPU restaurados, motor detenido."
                : "Deshacer incompleto: revisa qué parte falló en el resultado.";
        }
        catch (Exception ex)
        {
            AppendLog("[DESHACER] Error inesperado: " + ex.Message, LogLevel.Error);
            lines.Add("Error inesperado: " + ex.Message);
            StatusText = "Deshacer incompleto: " + ex.Message;
            complete = false;
        }
        finally { IsBusy = false; }

        return (string.Join(Environment.NewLine, lines), complete);
    }

    public void CreateRestorePoint()
    {
        StatusText = "Creando punto de restauración...";
        var (ok, msg) = RestorePointService.Create();
        AppendLog($"[RESTAURACIÓN] {(ok ? "OK" : "ERROR")} - {msg}", ok ? LogLevel.Success : LogLevel.Error);
        StatusText = msg;
    }

    /// <summary>Reinicia el shell para que aplique ajustes de apariencia sin reiniciar el equipo.</summary>
    public void RestartExplorer()
    {
        StatusText = "Reiniciando el Explorador...";
        // El reinicio espera hasta 4 s a que Windows relance el shell: se hace fuera del
        // hilo de UI para que la ventana no se congele durante la espera.
        Task.Run(() => _processService.RestartShell())
            .ContinueWith(task =>
            {
                var ok = task.Status == TaskStatus.RanToCompletion && task.Result;
                RunOnUI(() =>
                {
                    AppendLog(ok
                            ? "[EXPLORADOR] Explorador reiniciado; los cambios de apariencia ya están visibles."
                            : "[EXPLORADOR] No se pudo reiniciar el Explorador. Inícialo manualmente desde el Administrador de tareas.",
                        ok ? LogLevel.Success : LogLevel.Warning);
                    StatusText = ok
                        ? "Explorador reiniciado."
                        : "No se pudo reiniciar el Explorador; ábrelo desde el Administrador de tareas.";
                });
            });
    }

    public void ExecuteSystemAction(string tweakId)
    {
        var tweak = _catalogTweaks.FirstOrDefault(t => t.Id == tweakId);
        if (tweak is null) { StatusText = $"Tweak {tweakId} no encontrado."; return; }
        StatusText = $"Ejecutando: {tweak.Name}...";
        var res = _tweakService.Apply(tweak, message => AppendLog(message));
        AppendLog($"[ACCIÓN] {tweak.Name}: {(res.Success ? "OK" : "ERROR")} - {res.Message}",
            res.Success ? LogLevel.Success : LogLevel.Error);
        StatusText = res.Success ? $"Acción completada: {tweak.Name}." : $"Error en acción: {tweak.Name}.";
    }

    // ---------- Inicio de Windows ----------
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
    public void RefreshMemory()
    {
        ApplyMemoryStatus(_memoryService.GetStatus());
        UpdateMemoryHistory();
        _memoryRefreshTicks++;
        // El motor escribe settings.json desde otro proceso: leerlo en el hilo de UI podía
        // esperar al archivo. Se consulta en segundo plano y solo cada 5 tics.
        if (_memoryRefreshTicks % 5 == 0)
        {
            _ = Task.Run(() =>
            {
                if (_settingsService.RefreshLastClean())
                    RunOnUI(() => OnPropertyChanged(nameof(LastCleanText)));
            });
        }
    }

    /// <summary>Enumera procesos en segundo plano para no bloquear la interfaz.</summary>
    public async Task RefreshTopMemoryAsync()
    {
        if (_topMemoryRefreshRunning) return;
        _topMemoryRefreshRunning = true;
        try
        {
            var rows = await Task.Run(() => _processService.TopMemoryConsumers(5));
            TopMemoryProcesses.Clear();
            foreach (var row in rows) TopMemoryProcesses.Add(row);
        }
        catch { }
        finally { _topMemoryRefreshRunning = false; }
    }

    private void ApplyMemoryStatus(MemoryStatus status)
    {
        MemoryTotalMb = status.TotalMb;
        MemoryAvailableMb = status.AvailableMb;
        MemoryUsedMb = status.UsedMb;
        MemoryUsedPercent = status.UsedPercent;
        OnPropertyChanged(nameof(MemorySummary));
        OnPropertyChanged(nameof(MemoryPressureText));
    }

    private void UpdateMemoryHistory()
    {
        _memoryHistory.Add(Math.Clamp(MemoryUsedPercent, 0, 100));
        while (_memoryHistory.Count > 60) _memoryHistory.RemoveAt(0);

        const double width = 560;
        const double height = 120;
        var points = new PointCollection();
        if (_memoryHistory.Count == 1)
        {
            var y = height - _memoryHistory[0] / 100.0 * height;
            points.Add(new Point(0, y));
            points.Add(new Point(width, y));
        }
        else
        {
            for (int i = 0; i < _memoryHistory.Count; i++)
            {
                var x = i * width / Math.Max(1, _memoryHistory.Count - 1);
                var y = height - _memoryHistory[i] / 100.0 * height;
                points.Add(new Point(x, y));
            }
        }

        MemoryHistoryPoints = points;
        OnPropertyChanged(nameof(MemoryHistoryPoints));

        // Área rellena bajo la curva: los mismos puntos más las esquinas inferiores.
        var area = new PointCollection(points);
        if (area.Count > 0)
        {
            area.Add(new Point(width, height));
            area.Add(new Point(0, height));
        }
        MemoryHistoryAreaPoints = area;
        OnPropertyChanged(nameof(MemoryHistoryAreaPoints));
        MemoryHistorySummary = _memoryHistory.Count == 0
            ? "Recopilando muestras..."
            : $"{_memoryHistory.Count} muestras · pico {_memoryHistory.Max():0.#}%";
        OnPropertyChanged(nameof(MemoryHistorySummary));
    }

    public async void CleanMemoryNow()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "Analizando y limpiando procesos secundarios...";

        try
        {
            var result = await Task.Run(() => _memoryService.Clean());
            ApplyMemoryStatus(result.status);
            UpdateMemoryHistory();
            await RefreshTopMemoryAsync();

            var protection = result.detectionFailed
                ? "detección incompleta; limpieza omitida por seguridad"
                : result.gameDetected
                    ? "juegos detectados y sus procesos protegidos"
                    : "sin juegos detectados; procesos no protegidos ajustados";
            var standby = result.standbyPurged ? "Standby purgada" : "Standby conservada";
            RamCleanResultText = result.detectionFailed
                ? "Limpieza omitida: no se pudo verificar la protección de procesos."
                : $"{result.recoveredMb} MB liberados · {result.trimmedProcesses} procesos ajustados · {result.protectedProcesses} protegidos · {standby}.";
            AppendLog($"[RAM] {result.recoveredMb} MB recuperados; {result.trimmedProcesses} procesos ajustados; {result.protectedProcesses} protegidos; {protection}; {standby}.",
                result.detectionFailed ? LogLevel.Warning : LogLevel.Success);
            StatusText = result.detectionFailed
                ? "Limpieza omitida: no se pudo validar la protección de procesos."
                : $"Memoria liberada: {result.recoveredMb} MB. {protection}. {standby}.";
        }
        catch (Exception ex)
        {
            StatusText = "No se pudo completar la limpieza de memoria.";
            AppendLog($"[RAM] Error: {ex.Message}", LogLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async void PurgeStandbyNow()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "Purgando la lista Standby...";

        try
        {
            var result = await Task.Run(() => _memoryService.PurgeStandby());
            ApplyMemoryStatus(result.status);
            UpdateMemoryHistory();
            RamCleanResultText = result.gameDetected
                ? "Purga cancelada: hay un juego abierto."
                : result.detectionFailed
                    ? "Purga cancelada: no se pudo verificar la protección."
                    : result.standbyPurged
                        ? $"{result.recoveredMb} MB liberados al purgar Standby."
                        : "No se pudo purgar Standby. Ejecuta GearShift como administrador.";
            AppendLog(RamCleanResultText, result.standbyPurged ? LogLevel.Success : LogLevel.Warning);
            StatusText = RamCleanResultText;
        }
        catch (Exception ex)
        {
            StatusText = "No se pudo purgar la lista Standby.";
            AppendLog("[RAM] Error al purgar Standby: " + ex.Message, LogLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------- Procesos ----------
    private bool MatchesProcess(ProcessRow row)
    {
        if (!ShowSystemProcesses && row.IsSystem) return false;
        var query = ProcessFilter.Trim();
        return query.Length == 0 || row.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Actualiza la lista de procesos sin bloquear la UI ni perder selección ni desplazamiento.</summary>
    public async Task RefreshProcessesAsync()
    {
        if (_processRefreshRunning) return;
        _processRefreshRunning = true;
        try
        {
            var selectedId = SelectedProcess?.Id;
            var (rows, cpu) = await Task.Run(() =>
                (_processService.Snapshot(), _processService.SampleSystemCpuUsage()));

            _systemCpuPercent = cpu;
            OnPropertyChanged(nameof(SystemCpuText));
            MergeProcesses(rows);
            OnPropertyChanged(nameof(ProcessCountText));

            if (selectedId is not null)
                SelectedProcess = Processes.FirstOrDefault(p => p.Id == selectedId && MatchesProcess(p));
        }
        catch (Exception ex)
        {
            AppendLog("[PROCESOS] No se pudo actualizar la lista: " + ex.Message, LogLevel.Warning);
        }
        finally
        {
            _processRefreshRunning = false;
        }
    }

    private void MergeProcesses(List<ProcessRow> rows)
    {
        var incoming = rows.ToDictionary(row => row.Id);
        for (int i = Processes.Count - 1; i >= 0; i--)
        {
            if (!incoming.ContainsKey(Processes[i].Id)) Processes.RemoveAt(i);
        }

        var positions = new Dictionary<int, int>();
        for (int i = 0; i < Processes.Count; i++) positions[Processes[i].Id] = i;

        var ruleNames = new HashSet<string>(ProcessRules.Select(r => r.ProcessName), StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows.OrderByDescending(row => row.MemoryMb))
        {
            if (positions.TryGetValue(row.Id, out var index))
            {
                var target = Processes[index];
                target.CpuPercent = row.CpuPercent;
                target.MemoryMb = row.MemoryMb;
                target.Priority = row.Priority;
                target.IsSuspended = row.IsSuspended;
                target.HasRule = ruleNames.Contains(row.Name);
            }
            else
            {
                row.HasRule = ruleNames.Contains(row.Name);
                Processes.Add(row);
            }
        }
        FilteredProcesses.Refresh();
    }

    /// <summary>Versión síncrona, para llamadas puntuales desde acciones del usuario.</summary>
    public void RefreshProcesses()
    {
        var selectedId = SelectedProcess?.Id;
        var rows = _processService.Snapshot();
        MergeProcesses(rows);

        _systemCpuPercent = _processService.SampleSystemCpuUsage();
        OnPropertyChanged(nameof(SystemCpuText));
        OnPropertyChanged(nameof(ProcessCountText));

        if (selectedId is not null)
            SelectedProcess = Processes.FirstOrDefault(p => p.Id == selectedId && MatchesProcess(p));
        else
            SelectedProcess = null;
    }

    public void LoadCoresForSelected()
    {
        Cores.Clear();
        var mask = SelectedProcess?.AffinityMask ?? 0;
        var count = Math.Min(64, Environment.ProcessorCount);
        for (int i = 0; i < count; i++)
        {
            var core = new CoreOption { Index = i, IsSelected = (mask & (1L << i)) != 0 };
            core.PropertyChanged += Core_PropertyChanged;
            Cores.Add(core);
        }

        if (SelectedProcess is not null)
            SelectedPriority = SelectedProcess.Priority;
        NotifyRuleState();
    }

    private void Core_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CoreOption.IsSelected))
            NotifyRuleState();
    }

    public void ApplyPriority()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var ok = _processService.SetPriority(SelectedProcess.Id, SelectedPriority);
        AppendLog($"[PRIORIDAD] {SelectedProcess.Name} ({SelectedProcess.Id}) -> {SelectedPriority}: {(ok ? "OK" : "ERROR")}",
            ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? "Prioridad aplicada." : "No se pudo cambiar la prioridad.";
        RefreshProcesses();
    }

    public void ApplyAffinity()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        long mask = 0;
        foreach (var core in Cores.Where(c => c.IsSelected)) mask |= 1L << core.Index;
        if (mask == 0) { StatusText = "Selecciona al menos un núcleo."; return; }
        var ok = _processService.SetAffinity(SelectedProcess.Id, mask);
        AppendLog($"[AFINIDAD] {SelectedProcess.Name} ({SelectedProcess.Id}) -> 0x{mask:X}: {(ok ? "OK" : "ERROR")}",
            ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? "Afinidad aplicada." : "No se pudo cambiar la afinidad.";
        RefreshProcesses();
    }

    public void KillSelectedProcess()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var ok = _processService.KillProcess(SelectedProcess.Id);
        AppendLog($"[FINALIZAR] {SelectedProcess.Name} ({SelectedProcess.Id}): {(ok ? "OK" : "ERROR")}",
            ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? "Proceso finalizado." : "No se pudo finalizar el proceso.";
        RefreshProcesses();
    }

    public void SuspendSelectedProcess()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var ok = _processService.SuspendProcess(SelectedProcess.Id);
        AppendLog($"[SUSPENDER] {SelectedProcess.Name} ({SelectedProcess.Id}): {(ok ? "OK" : "ERROR")}",
            ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? "Proceso suspendido." : "No se puede suspender este proceso (protegido o del sistema).";
        RefreshProcesses();
    }

    public void ResumeSelectedProcess()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var ok = _processService.ResumeProcess(SelectedProcess.Id);
        AppendLog($"[REANUDAR] {SelectedProcess.Name} ({SelectedProcess.Id}): {(ok ? "OK" : "ERROR")}",
            ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? "Proceso reanudado." : "No se puede reanudar este proceso.";
        RefreshProcesses();
    }

    public void TrimSelectedWorkingSet()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var name = SelectedProcess.Name;
        var id = SelectedProcess.Id;
        var ok = _processService.TrimWorkingSet(id);
        AppendLog($"[RAM PROCESO] {name} ({id}): {(ok ? "OK" : "ERROR")}", ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? $"Working set de {name} vaciado." : "No se pudo vaciar el working set del proceso.";
        RefreshProcesses();
        RefreshMemory();
    }

    public void OpenSelectedProcessLocation()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var ok = _processService.OpenFileLocation(SelectedProcess.Id);
        StatusText = ok ? "Ubicación abierta en el Explorador." : "No se pudo abrir la ubicación del proceso.";
    }

    // ---------- Limpiador ----------
    public async void ScanCleanerNow()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "Analizando archivos y cachés...";

        try
        {
            var settings = Settings;
            var scan = await Task.Run(() => _cleanerService.Scan(settings));
            ApplyCleanerScan(scan);
            AppendLog($"[LIMPIADOR] Análisis: {scan.TotalItems} elementos, {scan.TotalSizeText} recuperables.");
            StatusText = $"Análisis completado: {scan.TotalSizeText} recuperables.";
        }
        catch (Exception ex)
        {
            StatusText = "No se pudo analizar el espacio recuperable.";
            AppendLog($"[LIMPIADOR] Error de análisis: {ex.Message}", LogLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyCleanerScan(CleanScanResult scan)
    {
        HasCleanerScan = true;
        OnPropertyChanged(nameof(HasCleanerScan));
        CleanerCategories.Clear();
        foreach (var category in scan.Categories) CleanerCategories.Add(category);
        CleanerScanText = scan.TotalItems == 0 && scan.TotalBytes == 0
            ? "No hay elementos que limpiar con la selección actual."
            : $"{scan.TotalItems:N0} elementos · {scan.TotalSizeText} recuperables.";
    }

    public async void CleanNow()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "Limpiando archivos y caché...";

        try
        {
            var settings = Settings;
            var (result, scan) = await Task.Run(() =>
            {
                var clean = _cleanerService.Clean(settings);
                return (clean, _cleanerService.Scan(settings));
            });
            settings.LastCleanUtc = DateTime.UtcNow;
            _settingsService.ScheduleSave();
            ApplyCleanerScan(scan);
            CleanResultText = $"{result.Items} elementos · {result.SizeText}\n{result.Details}";
            OnPropertyChanged(nameof(LastCleanText));
            AppendLog($"[LIMPIADOR] {result.Items} elementos, {result.SizeText}.",
                result.Items > 0 ? LogLevel.Success : LogLevel.Info);
            StatusText = $"Limpieza completada: {result.Items} elementos ({result.SizeText}).";
        }
        catch (Exception ex)
        {
            StatusText = "No se pudo completar la limpieza.";
            AppendLog($"[LIMPIADOR] Error: {ex.Message}", LogLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------- Apariencia ----------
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
    public ObservableCollection<ProcessRule> ProcessRules { get; } = new();
    public bool HasProcessRules => ProcessRules.Count > 0;

    /// <summary>Hay una regla guardada para el proceso seleccionado.</summary>
    public bool SelectedProcessHasRule => SelectedProcess is { } process
        && ProcessRules.Any(r => string.Equals(r.ProcessName, process.Name, StringComparison.OrdinalIgnoreCase));

    public string SaveRuleButtonText => SelectedProcessHasRule
        ? "Actualizar la regla de este proceso"
        : "Guardar regla para este proceso";

    /// <summary>El botón solo se activa si la regla cambiaría algo y el proceso lo admite.</summary>
    public bool CanSaveProcessRule => SelectedProcess is { IsSystem: false }
        && Cores.Count > 0 && RuleChangesSomething();

    /// <summary>Resumen en vivo de lo que guardará el botón de regla.</summary>
    public string PendingRuleSummary
    {
        get
        {
            if (SelectedProcess is null) return "";
            if (SelectedProcess.IsSystem)
                return "Los procesos del sistema y los críticos no admiten reglas.";
            if (Cores.Count == 0) return "";
            if (!RuleChangesSomething())
                return "Esta regla no cambiaría nada: elige otra prioridad o marca menos núcleos.";
            var selectedCores = Cores.Count(c => c.IsSelected);
            var coresText = selectedCores == 0 || selectedCores == Cores.Count
                ? "todos los núcleos"
                : selectedCores == 1 ? "1 núcleo" : selectedCores + " núcleos";
            var priorityText = string.IsNullOrWhiteSpace(SelectedPriority)
                ? "prioridad sin cambiar"
                : "prioridad " + SelectedPriority;
            return $"Se guardará: {priorityText} · {coresText}.";
        }
    }

    /// <summary>Notifica todo lo que depende del proceso, la prioridad y los núcleos elegidos.</summary>
    private void NotifyRuleState()
    {
        OnPropertyChanged(nameof(SelectedProcessHasRule));
        OnPropertyChanged(nameof(SaveRuleButtonText));
        OnPropertyChanged(nameof(PendingRuleSummary));
        OnPropertyChanged(nameof(CanSaveProcessRule));
    }

    /// <summary>Máscara de los núcleos marcados; 0 significa todos.</summary>
    private long SelectedAffinityMask()
    {
        long mask = 0;
        foreach (var core in Cores.Where(c => c.IsSelected)) mask |= 1L << core.Index;
        var allCores = Environment.ProcessorCount >= 64 ? -1L : (1L << Environment.ProcessorCount) - 1;
        return mask == allCores ? 0 : mask;
    }

    private bool RuleChangesSomething()
    {
        if (SelectedProcess is not { } process) return false;
        var samePriority = string.Equals(process.Priority, SelectedPriority, StringComparison.OrdinalIgnoreCase);
        var mask = SelectedAffinityMask();
        var sameMask = mask == 0 || mask == process.AffinityMask;
        return !(samePriority && sameMask);
    }

    /// <summary>
    /// Guarda una regla para el proceso seleccionado con la prioridad elegida y los núcleos
    /// marcados. Se aplica ahora y cada vez que el programa se abra.
    /// </summary>
    public void SaveProcessRule()
    {
        if (SelectedProcess is not { } process) { StatusText = "Selecciona un proceso."; return; }
        if (process.IsSystem)
        {
            StatusText = "No se pueden crear reglas para procesos del sistema o críticos.";
            AppendLog("[REGLAS] " + StatusText, LogLevel.Warning);
            return;
        }

        var mask = SelectedAffinityMask();

        var rule = new ProcessRule
        {
            ProcessName = process.Name,
            Priority = SelectedPriority,
            AffinityMask = mask
        };

        // Una regla que no cambia nada solo añadiría ruido a la lista.
        var samePriority = string.Equals(process.Priority, rule.Priority, StringComparison.OrdinalIgnoreCase);
        var sameMask = mask == 0 || mask == process.AffinityMask;
        if (samePriority && sameMask)
        {
            StatusText = "Elige otra prioridad o marca menos núcleos: esta regla no cambiaría nada.";
            AppendLog("[REGLAS] " + StatusText, LogLevel.Warning);
            return;
        }

        var existing = ProcessRules.FirstOrDefault(r =>
            string.Equals(r.ProcessName, rule.ProcessName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) ProcessRules.Remove(existing);
        ProcessRules.Add(rule);
        PersistProcessRules();

        var ok = _processRules.ApplyTo(process.Id, rule, _processService);
        AppendLog($"[REGLAS] {rule.ProcessName}: {rule.DetailText}{(ok ? "" : " (no se pudo aplicar ahora)")}",
            ok ? LogLevel.Success : LogLevel.Warning);
        StatusText = ok
            ? $"Regla guardada: se aplicará cada vez que {rule.ProcessName} se abra."
            : "Regla guardada, pero no se pudo aplicar a este proceso ahora.";
        RefreshProcesses();
    }

    public void RemoveProcessRule(ProcessRule rule)
    {
        if (!ProcessRules.Remove(rule)) return;
        PersistProcessRules();
        AppendLog($"[REGLAS] {rule.ProcessName}: regla eliminada. "
            + "Los procesos ya abiertos conservan la prioridad que recibieron.", LogLevel.Info);
        StatusText = $"Regla de {rule.ProcessName} eliminada.";
    }

    private void PersistProcessRules()
    {
        Settings.ProcessRules = ProcessRules.ToList();
        _settingsService.ScheduleSave();
        // El motor vuelve a revisar todas las reglas en el próximo ciclo.
        _processRules.Reset();
        OnPropertyChanged(nameof(HasProcessRules));
        NotifyRuleState();
        var ruleNames = ProcessRules.Select(r => r.ProcessName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Processes)
            process.HasRule = ruleNames.Contains(process.Name);
    }

    // ---------- Perfiles de GPU ----------
    public ObservableCollection<GpuProfile> GpuProfiles { get; } = new();
    public bool HasGpuProfiles => GpuProfiles.Count > 0;

    private GpuProfile? _selectedGpuProfile;
    public GpuProfile? SelectedGpuProfile
    {
        get => _selectedGpuProfile;
        set
        {
            if (ReferenceEquals(_selectedGpuProfile, value)) return;
            _selectedGpuProfile = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedGpuProfile));
            OnPropertyChanged(nameof(SelectedGpuProfileDetail));
        }
    }

    public bool HasSelectedGpuProfile => _selectedGpuProfile is not null;
    public string SelectedGpuProfileDetail => _selectedGpuProfile?.DetailText ?? "";

    /// <summary>El botón de guardar solo se activa con un nombre escrito.</summary>
    public bool CanSaveGpuProfile => !string.IsNullOrWhiteSpace(GpuProfileName);

    private string _gpuProfileName = "";
    public string GpuProfileName
    {
        get => _gpuProfileName;
        set
        {
            if (_gpuProfileName == value) return;
            _gpuProfileName = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanSaveGpuProfile));
        }
    }

    /// <summary>Guarda los valores actuales (curva y relojes) con el nombre escrito.</summary>
    public void SaveGpuProfile()
    {
        var name = GpuProfileName.Trim();
        if (name.Length == 0)
        {
            GpuResultText = "Escribe un nombre para guardar el perfil.";
            return;
        }
        if (name.Length > 32) name = name[..32];

        SyncFanPoints();
        var profile = new GpuProfile
        {
            Name = name,
            FanCurveEnabled = _gpuFanCurveEnabled,
            FanPoints = GpuFanPoints.Select(p => new GpuFanPoint(p.TemperatureC, p.FanPercent)).ToList(),
            CoreOffsetMhz = _gpuCoreOffsetMhz,
            MemoryOffsetMhz = _gpuMemoryOffsetMhz,
            VoltageOffsetMv = _gpuVoltageOffsetMv
        };

        var existing = GpuProfiles.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        var index = existing is null ? -1 : GpuProfiles.IndexOf(existing);
        if (existing is not null) GpuProfiles.Remove(existing);
        if (index >= 0) GpuProfiles.Insert(index, profile);
        else GpuProfiles.Add(profile);

        SelectedGpuProfile = profile;
        GpuProfileName = "";
        PersistGpuProfiles();
        GpuResultText = $"Perfil «{name}» guardado: {profile.DetailText}.";
        AppendLog("[GPU] " + GpuResultText, LogLevel.Success);
    }

    public void RemoveGpuProfile(GpuProfile profile)
    {
        if (!GpuProfiles.Remove(profile)) return;
        if (ReferenceEquals(SelectedGpuProfile, profile))
            SelectedGpuProfile = GpuProfiles.FirstOrDefault();
        PersistGpuProfiles();
        GpuResultText = $"Perfil «{profile.Name}» eliminado. Los ajustes activos no cambian.";
        AppendLog("[GPU] " + GpuResultText, LogLevel.Info);
    }

    private void PersistGpuProfiles()
    {
        Settings.GpuProfiles = GpuProfiles.ToList();
        _settingsService.ScheduleSave();
        OnPropertyChanged(nameof(HasGpuProfiles));
    }

    /// <summary>
    /// Carga un perfil en el editor y lo aplica con las mismas rutinas que los botones de
    /// «Aplicar», de modo que el motor lo reaplica al iniciar Windows.
    /// </summary>
    public async Task ApplyGpuProfileAsync(GpuProfile profile)
    {
        if (IsBusy) return;

        GpuFanPoints.Clear();
        foreach (var point in profile.FanPoints)
            GpuFanPoints.Add(new GpuFanPoint(point.TemperatureC, point.FanPercent));
        GpuCoreOffsetMhz = profile.CoreOffsetMhz;
        GpuMemoryOffsetMhz = profile.MemoryOffsetMhz;
        GpuVoltageOffsetMv = profile.VoltageOffsetMv;

        AppendLog($"[GPU] Aplicando el perfil «{profile.Name}»: {profile.DetailText}.", LogLevel.Info);
        GpuResultText = $"Aplicando el perfil «{profile.Name}»...";

        if (profile.FanCurveEnabled && GpuFanPoints.Count >= 2 && GpuFanControlAvailable)
        {
            if (!_gpuFanCurveEnabled) GpuFanCurveEnabled = true;
            await ApplyFanCurveNowAsync();
        }
        else if (_gpuFanCurveEnabled)
        {
            await RevertGpuFanCurveAsync();
        }

        if (profile.CoreOffsetMhz != 0 || profile.MemoryOffsetMhz != 0 || profile.VoltageOffsetMv != 0)
            await ApplyGpuSettingsAsync();
        else if (Settings.GpuTuningApplied)
            await RevertGpuClockSettingsAsync();

        StatusText = $"Perfil «{profile.Name}» aplicado.";
        GpuResultText = StatusText;
        OnPropertyChanged(nameof(SelectedGpuProfileDetail));
    }

    // ---------- Configuración ----------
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
    private async Task InitializeGpuAsync()
    {
        try
        {
            var (started, initialized) = await WaitWithTimeout(
                Task.Run(() =>
                {
                    // Resuelve todos los punteros NVAPI una sola vez, fuera del hilo de UI.
                    NvApi.Warmup();
                    if (!_gpuControl.Initialize()) return false;
                    return Settings.GpuSelectedIndex == _gpuControl.SelectedGpuIndex
                        || _gpuControl.SelectGpu(Settings.GpuSelectedIndex);
                }), GpuReadTimeoutMs);
            if (!started)
            {
                MarkGpuFault("NVAPI tardó demasiado en inicializarse.");
                AppendLog("[GPU] " + _gpuControl.FaultMessage, LogLevel.Warning);
                return;
            }
            if (!initialized)
            {
                AppendLog("[GPU] " + _gpuControl.Status, LogLevel.Warning);
                return;
            }

            OnPropertyChanged(nameof(GpuSelectedIndex));
            OnPropertyChanged(nameof(GpuNames));
            OnPropertyChanged(nameof(GpuCount));
            OnPropertyChanged(nameof(GpuSelectorVisible));
            OnPropertyChanged(nameof(GpuSelectedGpuName));

            var (read, snapshot) = await WaitWithTimeout(
                Task.Run(_gpuControl.GetSnapshot), GpuReadTimeoutMs);
            if (!read)
            {
                MarkGpuFault("NVAPI tardó demasiado en responder la primera lectura.");
                AppendLog("[GPU] " + _gpuControl.FaultMessage, LogLevel.Warning);
                return;
            }
            GpuStatus = snapshot ?? new GpuSnapshot();
            AppendLog($"[GPU] NVAPI detectó {GpuStatus.Name}. Temperatura {GpuStatus.TemperatureC} °C.",
                LogLevel.Success);

            // Si el usuario dejó la curva V/F en modo manual, se lee para que la página
            // muestre los puntos reales sin tener que pulsar «Cargar curva» otra vez.
            if (_gpuVfEnabled) await LoadGpuVfCurveAsync();
        }
        catch (Exception ex)
        {
            AppendLog("[GPU] Error al inicializar NVAPI: " + ex.Message, LogLevel.Warning);
        }
    }

    /// <summary>Lee telemetría GPU en segundo plano sin bloquear la interfaz.</summary>
    public async Task RefreshGpuAsync()
    {
        if (_gpuRefreshRunning) return;
        _gpuRefreshRunning = true;
        try
        {
            var (completed, snapshot) = await WaitWithTimeout(
                Task.Run(_gpuControl.GetSnapshot), GpuReadTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("NVAPI tardó demasiado en responder; se detuvieron las lecturas.");
                GpuStatus = new GpuSnapshot { LastError = _gpuControl.FaultMessage };
                AppendLog("[GPU] " + _gpuControl.FaultMessage, LogLevel.Warning);
                return;
            }
            GpuStatus = snapshot ?? new GpuSnapshot();
            OnPropertyChanged(nameof(GpuCurveStateText));
        }
        catch (Exception ex)
        {
            AppendLog("[GPU] Error al leer telemetría: " + ex.Message, LogLevel.Warning);
        }
        finally { _gpuRefreshRunning = false; }
    }

    /// <summary>Llamada periódica de la ventana: mantiene viva la curva aunque cambie de página.</summary>
    public async Task TickGpuAsync()
    {
        if (!_gpuControl.IsAvailable && !GpuStatus.IsAvailable) return;
        await RefreshGpuAsync();

        // Con el motor activo, la curva la mantiene el proceso independiente aunque la UI
        // esté cerrada. La ventana solo escribe si el motor no está disponible (respaldo).
        if (_engineLauncher.IsRunning) return;

        if (!_gpuFanCurveEnabled || _gpuControl.CurveSuspended
            || !GpuStatus.IsAvailable || GpuStatus.TemperatureC <= 0) return;

        // Un tic y "Aplicar desplazamientos" pueden pedir el mismo ventilador a la vez.
        // Solo una escritura NVAPI debe estar en vuelo. Si el controlador se cuelga, el
        // temporizador no debe quedarse atrapado: se avisa y se libera en cuanto termine.
        if (Interlocked.Exchange(ref _fanApplyRunning, 1) == 1) return;
        var releaseNow = true;
        try
        {
            var curve = BuildFanCurve();
            var apply = Task.Run(() => _gpuControl.ApplyFanCurve(curve, GpuStatus.TemperatureC));
            if (await Task.WhenAny(apply, Task.Delay(2500)) != apply)
            {
                GpuResultText = "El controlador no respondió; se reintentará en el próximo ciclo.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                OnPropertyChanged(nameof(GpuCurveStateText));
                releaseNow = false;
                _ = apply.ContinueWith(t =>
                {
                    Volatile.Write(ref _fanApplyRunning, 0);
                    if (t.IsFaulted)
                        AppendLog("[GPU] " + t.Exception?.GetBaseException().Message, LogLevel.Warning);
                }, TaskScheduler.Default);
                return;
            }

            var result = await apply;
            if (result.Success) GpuResultText = result.Message;
            else
            {
                GpuResultText = result.Message;
                AppendLog("[GPU] " + result.Message, LogLevel.Warning);
            }
            OnPropertyChanged(nameof(GpuCurveStateText));
        }
        catch (Exception ex)
        {
            GpuResultText = "No se pudo aplicar la curva del ventilador: " + ex.Message;
            AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
        }
        finally
        {
            if (releaseNow) Volatile.Write(ref _fanApplyRunning, 0);
        }
    }

    public async Task SaveGpuFanPointsAsync()
    {
        SyncFanPoints();
        GpuResultText = "Guardando curva de ventilador...";
        var (completed, _) = await WaitWithTimeout(
            Task.Run(() => { _settingsService.Save(); return true; }), 2000);
        if (completed)
        {
            GpuResultText = "Curva de ventilador guardada.";
            ShowGpuConfirmation("Curva de ventilador guardada");
        }
        else
        {
            GpuResultText = "El guardado tardó demasiado; se reintentará automáticamente.";
            AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
        }
    }

    /// <summary>Sustituye los puntos de la curva editados en el gráfico y los guarda sin bloquear.</summary>
    public void ReplaceGpuFanPoints(IReadOnlyList<GpuFanPoint> points)
    {
        GpuFanPoints.Clear();
        foreach (var point in points) GpuFanPoints.Add(point);
        SyncFanPoints();
        _settingsService.ScheduleSave();
        ShowGpuConfirmation("Curva de ventilador guardada");
    }

    /// <summary>El editor numérico cambió un punto: guarda sin reconstruir la colección enlazada.</summary>
    public void GpuFanPointsEditedFromText()
    {
        SyncFanPoints();
        _settingsService.ScheduleSave();
    }

    /// <summary>Cambia el punto V/F seleccionado desde el editor numérico.</summary>
    public void UpdateGpuVfTarget(int index, int targetMhz)
    {
        var point = GpuVfPoints.FirstOrDefault(p => p.Index == index);
        if (point is null) return;
        point.TargetFrequencyMhz = Math.Clamp(targetMhz, 400, 2100);
    }

    /// <summary>
    /// Aplica la curva del ventilador ahora mismo y la guarda. Comparte el cerrojo con el tic
    /// periódico para que nunca haya dos escrituras NVAPI simultáneas en el ventilador.
    /// </summary>
    public async Task ApplyFanCurveNowAsync()
    {
        SyncFanPoints();
        if (Interlocked.Exchange(ref _fanApplyRunning, 1) == 1)
        {
            GpuResultText = "Hay otra escritura del ventilador en curso; inténtalo de nuevo.";
            return;
        }

        var releaseNow = true;
        try
        {
            GpuResultText = "Aplicando la curva del ventilador...";
            var temperature = GpuStatus.TemperatureC;
            if (temperature <= 0)
            {
                var (read, snapshot) = await WaitWithTimeout(Task.Run(_gpuControl.GetSnapshot), GpuReadTimeoutMs);
                if (read && snapshot is not null) temperature = snapshot.TemperatureC;
            }
            if (temperature <= 0)
            {
                GpuResultText = "No se pudo leer la temperatura; la curva no se ha aplicado.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                return;
            }

            var curve = BuildFanCurve();
            curve.Enabled = true;
            var apply = Task.Run(() => _gpuControl.ApplyFanCurve(curve, temperature));
            var (completed, result) = await WaitWithTimeout(apply, 2500);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al aplicar la curva del ventilador.");
                GpuResultText = "El controlador no respondió; se reintentará en el próximo ciclo.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                releaseNow = false;
                _ = apply.ContinueWith(_ => Volatile.Write(ref _fanApplyRunning, 0), TaskScheduler.Default);
                return;
            }

            if (result is not { Success: true })
            {
                GpuResultText = result?.Message ?? "No se pudo aplicar la curva del ventilador.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                return;
            }

            // Aplicar manualmente también reanuda una curva detenida por temperatura crítica.
            GpuRuntimeState.ClearFanCurveSuspension();
            Settings.GpuFanCurveToken++;
            if (!_gpuFanCurveEnabled)
            {
                _gpuFanCurveEnabled = true;
                Settings.GpuFanCurveEnabled = true;
                OnPropertyChanged(nameof(GpuFanCurveEnabled));
            }
            _gpuControl.ResumeCurve();
            GpuResultText = result.Message;
            OnPropertyChanged(nameof(GpuCurveStateText));
            _settingsService.ScheduleSave();
            ShowGpuConfirmation("Curva del ventilador aplicada y guardada");
            AppendLog("[GPU] " + GpuResultText, LogLevel.Info);
        }
        catch (Exception ex)
        {
            GpuResultText = "No se pudo aplicar la curva del ventilador: " + ex.Message;
            AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
        }
        finally
        {
            if (releaseNow) Volatile.Write(ref _fanApplyRunning, 0);
        }
    }

    /// <summary>Lectura NVAPI pura. Se llama en segundo plano para no bloquear la interfaz.</summary>
    public IReadOnlyList<GpuVfPoint> ReadGpuVfCurve() => _gpuControl.GetVfCurve();

    /// <summary>Publica la curva leída en la interfaz. Debe llamarse en el hilo de UI.</summary>
    public void SetGpuVfCurve(IReadOnlyList<GpuVfPoint> curve)
    {
        GpuVfPoints.Clear();
        foreach (var point in curve) GpuVfPoints.Add(point);
        GpuVfStatusText = curve.Count > 0
            ? $"Curva lista: {curve.Count} puntos. Arrastra un punto o usa el editor preciso; se guarda al aplicar."
            : "No se pudo leer la curva V/F. " + _gpuControl.VfCurveReadStatus;
        GpuVfCurveUpdated?.Invoke();
    }

    /// <summary>
    /// Relee la curva V/F solo cuando el usuario lo pide expresamente (botón «Cargar curva»).
    /// Activar el interruptor ya la lee; abrir la página GPU nunca lo hace.
    /// </summary>
    public async Task LoadGpuVfCurveAsync()
    {
        if (Interlocked.Exchange(ref _vfReadRunning, 1) == 1) return;
        try
        {
            if (!_gpuVfEnabled)
            {
                GpuVfStatusText = "Activa el modo Manual para editar la curva V/F.";
                return;
            }

            GpuVfStatusText = "Leyendo la curva V/F de la GPU...";
            var (read, curve) = await WaitWithTimeout(
                Task.Run(ReadGpuVfCurve), GpuReadTimeoutMs);
            if (!read)
            {
                MarkGpuFault("El controlador no respondió al leer la curva V/F.");
                GpuVfStatusText = _gpuControl.FaultMessage;
                return;
            }

            var points = curve ?? Array.Empty<GpuVfPoint>();
            if (points.Count == 0)
            {
                GpuVfStatusText = "No se pudo leer la curva V/F. " + _gpuControl.VfCurveReadStatus;
                AppendLog("[GPU] " + GpuVfStatusText, LogLevel.Warning);
                return;
            }

            SetGpuVfCurve(points);
            GpuVfStatusText = Settings.GpuVfApplied
                ? $"Curva activa mantenida por el motor: {points.Count} puntos. Edita y pulsa «Aplicar cambios»."
                : $"Curva leída: {points.Count} puntos. Ajusta y pulsa «Aplicar cambios».";
        }
        catch (Exception ex)
        {
            GpuVfStatusText = "Error al leer la curva V/F: " + ex.Message;
            AppendLog("[GPU] " + GpuVfStatusText, LogLevel.Warning);
        }
        finally { Volatile.Write(ref _vfReadRunning, 0); }
    }

    /// <summary>
    /// Relee la curva V/F y la refleja en la interfaz sin alterar el mensaje de estado
    /// (se usa después de aplicar para mostrar las frecuencias realmente aceptadas).
    /// </summary>
    public async Task RefreshGpuVfCurveAsync()
    {
        var (read, curve) = await WaitWithTimeout(
            Task.Run(ReadGpuVfCurve), GpuReadTimeoutMs);
        if (!read || curve is null || curve.Count == 0) return;

        var status = GpuVfStatusText;
        SetGpuVfCurve(curve);
        GpuVfStatusText = status;
    }

    /// <summary>
    /// Activa la edición V/F bajo demanda. Si hay una curva guardada se reaplica; si no,
    /// solo se lee la curva actual. Nada de esto se hace al abrir la página GPU.
    /// </summary>
    private async Task ActivateGpuVfAsync(int request)
    {
        GpuVfStatusText = "Preparando la curva V/F...";
        if (Settings.GpuVfDeltas.Count > 0)
        {
            var apply = Task.Run(() => _gpuControl.SetVfCurveDeltas(
                new Dictionary<int, int>(Settings.GpuVfDeltas)));
            var (applied, result) = await WaitWithTimeout(apply, GpuWriteTimeoutMs);
            if (!applied)
            {
                MarkGpuFault("El controlador no respondió al reaplicar la curva V/F guardada.");
                GpuVfStatusText = "La curva guardada no se pudo reaplicar; se muestra la curva actual.";
                AppendLog("[GPU] " + GpuVfStatusText, LogLevel.Warning);
            }
            else if (result is { Success: true })
            {
                Settings.GpuVfApplied = true;
                _settingsService.ScheduleSave();
                GpuVfStatusText = "Curva guardada reaplicada. " + result.Message;
            }
            else
            {
                GpuVfStatusText = "No se pudo reaplicar la curva guardada. " + result?.Message;
                AppendLog("[GPU] " + GpuVfStatusText, LogLevel.Warning);
            }
        }

        if (request != Volatile.Read(ref _vfToggleRequest)) return;
        var (read, curve) = await WaitWithTimeout(
            Task.Run(ReadGpuVfCurve), GpuReadTimeoutMs);
        if (!read)
        {
            MarkGpuFault("El controlador no respondió al leer la curva V/F.");
            GpuVfStatusText = "El controlador no respondió al leer la curva V/F. Se reintentará al reactivar.";
            AppendLog("[GPU] " + GpuVfStatusText, LogLevel.Warning);
            return;
        }
        if (request != Volatile.Read(ref _vfToggleRequest)) return;
        SetGpuVfCurve(curve ?? Array.Empty<GpuVfPoint>());
    }

    /// <summary>Desactiva la edición y devuelve la curva V/F a los deltas originales.</summary>
    private async Task DeactivateGpuVfAsync(int request)
    {
        GpuVfStatusText = "Devolviendo la curva V/F al modo automático...";
        GpuVfPoints.Clear();
        GpuVfCurveUpdated?.Invoke();

        var restore = Task.Run(_gpuControl.RestoreVfCurve);
        var (completed, result) = await WaitWithTimeout(restore, GpuWriteTimeoutMs);
        if (request != Volatile.Read(ref _vfToggleRequest)) return;
        if (!completed)
        {
            MarkGpuFault("El controlador no respondió al restaurar la curva V/F.");
            GpuVfStatusText = "El controlador no respondió; la curva V/F puede seguir aplicada.";
            AppendLog("[GPU] " + GpuVfStatusText, LogLevel.Warning);
            return;
        }

        if (result is { Success: true })
        {
            Settings.GpuVfApplied = false;
            _settingsService.ScheduleSave();
            GpuVfStatusText = "Curva V/F devuelta al automático. La configuración se conserva para reactivarla.";
            return;
        }

        // No se conoce un estado automático válido: conserva la configuración aplicada y
        // vuelve a mostrar Manual para que el motor no olvide una curva no restaurada.
        _gpuVfEnabled = true;
        Settings.GpuVfEnabled = true;
        Settings.GpuVfApplied = true;
        _settingsService.ScheduleSave();
        OnPropertyChanged(nameof(GpuVfEnabled));
        OnPropertyChanged(nameof(GpuVfCurveVisible));
        GpuVfStatusText = "No se pudo confirmar la restauración de la curva V/F: " + result?.Message;
        AppendLog("[GPU] " + GpuVfStatusText, LogLevel.Warning);
    }

    /// <summary>Guarda los puntos y deltas de la curva V/F aplicada correctamente.</summary>
    private void SaveGpuVfCurve(IReadOnlyDictionary<int, int> targets)
    {
        var savedTargets = new Dictionary<int, int>();
        var savedDeltas = new Dictionary<int, int>();
        foreach (var (index, targetMhz) in targets)
        {
            var point = GpuVfPoints.FirstOrDefault(p => p.Index == index);
            if (point is null) continue;
            savedTargets[index] = targetMhz;
            savedDeltas[index] = (targetMhz - point.BaseFrequencyMhz) * 1000;
        }

        Settings.GpuVfTargets = savedTargets;
        Settings.GpuVfDeltas = savedDeltas;
        // Solo se marca como aplicada después de que NVAPI confirmara la escritura; el motor
        // usa esta marca para reaplicarla al iniciar Windows.
        Settings.GpuVfApplied = true;
        _settingsService.ScheduleSave();
    }

    /// <summary>Guarda los valores de relojes/voltaje que NVAPI confirmó con lectura de vuelta.</summary>
    private void RecordGpuTuningApplied(int coreMhz, int memoryMhz, int voltageMv)
    {
        Settings.GpuTuningApplied = true;
        Settings.GpuAppliedCoreOffsetMhz = coreMhz;
        Settings.GpuAppliedMemoryOffsetMhz = memoryMhz;
        Settings.GpuAppliedVoltageOffsetMv = voltageMv;
        _settingsService.ScheduleSave();
    }

    private void ClearGpuAppliedState()
    {
        Settings.GpuTuningApplied = false;
        Settings.GpuAppliedCoreOffsetMhz = 0;
        Settings.GpuAppliedMemoryOffsetMhz = 0;
        Settings.GpuAppliedVoltageOffsetMv = 0;
        Settings.GpuVfApplied = false;
    }

    /// <summary>Compatibilidad: lee y publica en un solo paso (solo desde el hilo de UI).</summary>
    public IReadOnlyList<GpuVfPoint> LoadGpuVfCurve()
    {
        var curve = ReadGpuVfCurve();
        SetGpuVfCurve(curve);
        return curve;
    }

    /// <summary>Escribe y verifica los puntos editados de la curva V/F. Devuelve si se aplicó.</summary>
    public async Task<bool> ApplyGpuVfCurveAsync(IReadOnlyDictionary<int, int> targets)
    {
        if (IsBusy) return false;
        IsBusy = true;
        StatusText = "Aplicando curva V/F...";
        try
        {
            var (completed, result) = await WaitWithTimeout(
                Task.Run(() => _gpuControl.SetVfCurveTargets(targets)), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al escribir la curva V/F.");
                GpuVfStatusText = "El controlador no respondió al aplicar la curva V/F.";
                GpuResultText = GpuVfStatusText;
                AppendLog("[GPU] " + GpuVfStatusText, LogLevel.Error);
                StatusText = GpuVfStatusText;
                return false;
            }

            if (result is null) return false;
            GpuVfStatusText = result.Message;
            GpuResultText = result.Message;
            AppendLog("[GPU] " + result.Message, result.Success ? LogLevel.Success : LogLevel.Error);
            StatusText = result.Message;
            if (!result.Success) return false;

            SaveGpuVfCurve(targets);
            ShowGpuConfirmation("Curva V/F aplicada y guardada");
            return true;
        }
        catch (Exception ex)
        {
            GpuVfStatusText = "Error al aplicar la curva V/F: " + ex.Message;
            AppendLog("[GPU] " + GpuVfStatusText, LogLevel.Error);
            StatusText = GpuVfStatusText;
            return false;
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Aplicación única: escribe relojes/voltaje y la curva V/F en una sola operación y muestra
    /// una sola confirmación. Cuando la curva se editó a mano se ignora el offset de voltaje global.
    /// </summary>
    public async Task<bool> ApplyGpuAllAsync(IReadOnlyDictionary<int, int> targets, bool applyVoltageOffset)
    {
        if (IsBusy) return false;
        IsBusy = true;
        StatusText = "Aplicando cambios de GPU...";
        try
        {
            var offsets = new GpuClockSettings
            {
                CoreOffsetMhz = _gpuCoreOffsetMhz,
                MemoryOffsetMhz = _gpuMemoryOffsetMhz,
                VoltageOffsetMv = applyVoltageOffset ? _gpuVoltageOffsetMv : 0
            };
            var (clockDone, clockResult) = await WaitWithTimeout(
                Task.Run(() => _gpuControl.SetClockSettings(offsets)), GpuWriteTimeoutMs);
            if (!clockDone)
            {
                MarkGpuFault("El controlador no respondió al aplicar relojes y voltaje.");
                GpuResultText = _gpuControl.FaultMessage;
                StatusText = GpuResultText;
                return false;
            }
            if (clockResult is null || !clockResult.Success)
            {
                GpuResultText = clockResult?.Message ?? "No se pudieron aplicar los relojes y el voltaje.";
                StatusText = GpuResultText;
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                return false;
            }
            RecordGpuTuningApplied(offsets.CoreOffsetMhz, offsets.MemoryOffsetMhz, offsets.VoltageOffsetMv);

            var (vfDone, vfResult) = await WaitWithTimeout(
                Task.Run(() => _gpuControl.SetVfCurveTargets(targets)), GpuWriteTimeoutMs);
            if (!vfDone)
            {
                MarkGpuFault("El controlador no respondió al aplicar la curva V/F.");
                GpuResultText = _gpuControl.FaultMessage;
                StatusText = GpuResultText;
                return false;
            }
            if (vfResult is null || !vfResult.Success)
            {
                // La curva nueva no se escribió/verificó; el motor no debe reaplicarla.
                Settings.GpuVfApplied = false;
                GpuResultText = vfResult?.Message ?? "No se pudo aplicar la curva V/F.";
                StatusText = GpuResultText;
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                _settingsService.ScheduleSave();
                return false;
            }

            SaveGpuVfCurve(targets);
            GpuResultText = "Cambios de GPU aplicados y verificados.";
            GpuVfStatusText = vfResult.Message;
            StatusText = GpuResultText;
            ShowGpuConfirmation("Curva V/F aplicada y guardada");
            return true;
        }
        catch (Exception ex)
        {
            GpuResultText = "Error al aplicar los cambios de GPU: " + ex.Message;
            AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
            StatusText = GpuResultText;
            return false;
        }
        finally { IsBusy = false; }
    }

    public async Task ApplyGpuSettingsAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "Aplicando relojes y voltaje...";
        try
        {
            var offsets = new GpuClockSettings
            {
                CoreOffsetMhz = _gpuCoreOffsetMhz,
                MemoryOffsetMhz = _gpuMemoryOffsetMhz,
                VoltageOffsetMv = _gpuVoltageOffsetMv
            };
            var (completed, result) = await WaitWithTimeout(
                Task.Run(() => _gpuControl.SetClockSettings(offsets)), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al aplicar relojes/voltaje.");
                GpuResultText = _gpuControl.FaultMessage;
                AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
                StatusText = GpuResultText;
                return;
            }
            if (result is null) return;
            GpuResultText = result.Message;
            AppendLog("[GPU] " + result.Message, result.Success ? LogLevel.Success : LogLevel.Error);
            if (result.Success)
            {
                RecordGpuTuningApplied(offsets.CoreOffsetMhz, offsets.MemoryOffsetMhz, offsets.VoltageOffsetMv);
                ShowGpuConfirmation("Relojes y voltaje aplicados");
            }

            await RefreshGpuAsync();
            StatusText = GpuResultText;
        }
        catch (Exception ex)
        {
            GpuResultText = "Error al aplicar los ajustes de GPU: " + ex.Message;
            AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
            StatusText = GpuResultText;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Devuelve el ventilador al control automático sin alterar la curva V/F.</summary>
    public async Task<bool> RevertGpuFanCurveAsync()
    {
        if (IsBusy) return false;
        IsBusy = true;
        StatusText = "Restaurando el ventilador...";
        try
        {
            var (completed, result) = await WaitWithTimeout(
                Task.Run(_gpuControl.SetFanAuto), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al restaurar el ventilador.");
                GpuResultText = _gpuControl.FaultMessage;
                AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
                StatusText = GpuResultText;
                return false;
            }
            if (result is not { Success: true })
            {
                GpuResultText = result?.Message ?? "No se pudo restaurar el ventilador.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                StatusText = GpuResultText;
                return false;
            }

            _gpuFanCurveEnabled = false;
            Settings.GpuFanCurveEnabled = false;
            Settings.GpuFanManualActive = false;
            Settings.GpuFanCurveToken++;
            GpuRuntimeState.ClearFanCurveSuspension();
            _settingsService.ScheduleSave();
            OnPropertyChanged(nameof(GpuFanCurveEnabled));
            OnPropertyChanged(nameof(GpuFanCurveEditorVisible));
            OnPropertyChanged(nameof(GpuFanCurveAutoVisible));
            OnPropertyChanged(nameof(GpuCurveStateText));
            GpuResultText = result.Message;
            StatusText = GpuResultText;
            ShowGpuConfirmation("Curva del ventilador revertida");
            AppendLog("[GPU] " + result.Message, LogLevel.Success);
            await RefreshGpuAsync();
            return true;
        }
        catch (Exception ex)
        {
            GpuResultText = "Error al restaurar el ventilador: " + ex.Message;
            AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
            StatusText = GpuResultText;
            return false;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Restituye la curva V/F sin modificar ventilador, clocks ni voltaje.</summary>
    public async Task<bool> RevertGpuVfCurveAsync()
    {
        if (IsBusy) return false;
        IsBusy = true;
        StatusText = "Restaurando la curva V/F...";
        try
        {
            var (completed, result) = await WaitWithTimeout(
                Task.Run(_gpuControl.RestoreVfCurve), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al restaurar la curva V/F.");
                GpuResultText = _gpuControl.FaultMessage;
                AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
                StatusText = GpuResultText;
                return false;
            }
            if (result is not { Success: true })
            {
                GpuResultText = result?.Message ?? "No se pudo restaurar la curva V/F.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                StatusText = GpuResultText;
                return false;
            }

            _gpuVfEnabled = false;
            Settings.GpuVfEnabled = false;
            Settings.GpuVfApplied = false;
            Settings.GpuVfTargets.Clear();
            Settings.GpuVfDeltas.Clear();
            Settings.GpuVfManualEdited = false;
            GpuVfFrequencyOffsetMhz = 0;
            _settingsService.ScheduleSave();
            OnPropertyChanged(nameof(GpuVfEnabled));
            OnPropertyChanged(nameof(GpuVfCurveVisible));

            var (read, curve) = await WaitWithTimeout(Task.Run(ReadGpuVfCurve), GpuReadTimeoutMs);
            if (read && curve is not null) SetGpuVfCurve(curve);
            else GpuVfCurveUpdated?.Invoke();

            GpuResultText = result.Message;
            GpuVfStatusText = "Curva V/F revertida. El ventilador y los relojes no se han modificado.";
            StatusText = GpuResultText;
            ShowGpuConfirmation("Curva V/F revertida");
            AppendLog("[GPU] " + result.Message, LogLevel.Success);
            await RefreshGpuAsync();
            return true;
        }
        catch (Exception ex)
        {
            GpuResultText = "Error al restaurar la curva V/F: " + ex.Message;
            AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
            StatusText = GpuResultText;
            return false;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Restituye clocks y voltaje sin modificar ninguna de las dos curvas.</summary>
    public async Task<bool> RevertGpuClockSettingsAsync()
    {
        if (IsBusy) return false;
        if (!Settings.GpuTuningApplied
            && _gpuCoreOffsetMhz == 0 && _gpuMemoryOffsetMhz == 0 && _gpuVoltageOffsetMv == 0)
        {
            GpuResultText = "Los relojes y el voltaje ya están en sus valores de fábrica.";
            StatusText = GpuResultText;
            return true;
        }

        IsBusy = true;
        StatusText = "Restaurando relojes y voltaje...";
        try
        {
            var (completed, result) = await WaitWithTimeout(
                Task.Run(_gpuControl.RestoreClockDefaults), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al restaurar los relojes.");
                GpuResultText = _gpuControl.FaultMessage;
                AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
                StatusText = GpuResultText;
                return false;
            }
            if (result is not { Success: true })
            {
                GpuResultText = result?.Message ?? "No se pudieron restaurar los relojes.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                StatusText = GpuResultText;
                return false;
            }

            GpuCoreOffsetMhz = 0;
            GpuMemoryOffsetMhz = 0;
            GpuVoltageOffsetMv = 0;
            Settings.GpuTuningApplied = false;
            Settings.GpuAppliedCoreOffsetMhz = 0;
            Settings.GpuAppliedMemoryOffsetMhz = 0;
            Settings.GpuAppliedVoltageOffsetMv = 0;
            _settingsService.ScheduleSave();
            GpuResultText = result.Message;
            StatusText = GpuResultText;
            ShowGpuConfirmation("Relojes y voltaje revertidos");
            AppendLog("[GPU] " + result.Message, LogLevel.Success);
            await RefreshGpuAsync();
            return true;
        }
        catch (Exception ex)
        {
            GpuResultText = "Error al restaurar los relojes: " + ex.Message;
            AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
            StatusText = GpuResultText;
            return false;
        }
        finally { IsBusy = false; }
    }

    public async Task<GpuUndoOutcome> ResetGpuDefaultsAsync()
    {
        if (IsBusy) return GpuUndoOutcome.Failed;
        IsBusy = true;
        StatusText = "Restaurando valores predeterminados de la GPU...";
        try
        {
            var hasBaseline = _gpuControl.HasRestoreData();
            if (!HasGpuChanges && !hasBaseline)
            {
                GpuResultText = "La GPU no tiene valores aplicados ni línea base guardada.";
                StatusText = GpuResultText;
                return GpuUndoOutcome.Nothing;
            }
            if (HasGpuChanges && !hasBaseline)
            {
                GpuResultText = "No hay una línea base válida para esta GPU: los ajustes aplicados no se pueden restaurar. "
                    + "No se borrará el estado persistente ni se afirmará que se restauró.";
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                StatusText = GpuResultText;
                return GpuUndoOutcome.NoBaseline;
            }

            var (completed, result) = await WaitWithTimeout(
                Task.Run(() => _gpuControl.RestoreDefaults()), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al restaurar los valores GPU.");
                GpuResultText = _gpuControl.FaultMessage;
                AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
                StatusText = GpuResultText;
                return GpuUndoOutcome.Failed;
            }
            if (result is not { Success: true })
            {
                // Los indicadores persistentes solo se limpian tras una restauración completa.
                GpuResultText = "No se restauraron todos los valores GPU: "
                    + (result?.Message ?? "sin respuesta del controlador");
                GpuVfStatusText = GpuResultText;
                AppendLog("[GPU] " + GpuResultText, LogLevel.Warning);
                StatusText = GpuResultText;
                return GpuUndoOutcome.Failed;
            }
            GpuCoreOffsetMhz = 0;
            GpuMemoryOffsetMhz = 0;
            GpuVoltageOffsetMv = 0;
            _gpuFanCurveEnabled = false;
            Settings.GpuFanCurveEnabled = false;
            Settings.GpuFanManualActive = false;
            Settings.GpuFanCurveToken++;
            GpuRuntimeState.ClearFanCurveSuspension();
            _gpuVfEnabled = false;
            Settings.GpuVfEnabled = false;
            Settings.GpuVfTargets = new Dictionary<int, int>();
            Settings.GpuVfDeltas = new Dictionary<int, int>();
            Settings.GpuVfControlPoints = new List<GpuVfControlPoint>();
            Settings.GpuVfFrequencyOffsetMhz = 0;
            Settings.GpuVfManualEdited = false;
            ClearGpuAppliedState();
            _gpuVfFrequencyOffsetMhz = 0;
            OnPropertyChanged(nameof(GpuVfFrequencyOffsetMhz));
            GpuVfPoints.Clear();
            _settingsService.ScheduleSave();
            OnPropertyChanged(nameof(GpuFanCurveEnabled));
            OnPropertyChanged(nameof(GpuVfEnabled));
            OnPropertyChanged(nameof(GpuVfCurveVisible));
            OnPropertyChanged(nameof(GpuCurveStateText));
            GpuVfCurveUpdated?.Invoke();
            GpuResultText = result.Message;
            GpuVfStatusText = "Curva V/F restaurada al estado guardado.";
            AppendLog("[GPU] Restauración: " + result.Message, LogLevel.Success);
            await RefreshGpuAsync();
            StatusText = GpuResultText;
            return GpuUndoOutcome.Restored;
        }
        catch (Exception ex)
        {
            GpuResultText = "Error al restaurar la GPU: " + ex.Message;
            AppendLog("[GPU] " + GpuResultText, LogLevel.Error);
            StatusText = GpuResultText;
            return GpuUndoOutcome.Failed;
        }
        finally { IsBusy = false; }
    }

    private GpuFanCurve BuildFanCurve() => new()
    {
        Enabled = _gpuFanCurveEnabled,
        Points = GpuFanPoints.Select(p => new GpuFanPoint(p.TemperatureC, p.FanPercent)).ToList()
    };

    private void SyncFanPoints()
    {
        Settings.GpuFanPoints = GpuFanPoints
            .Select(p => new GpuFanPoint(p.TemperatureC, p.FanPercent))
            .ToList();
    }

    // ---------- Registro ----------
    /// <summary>Añade una entrada al registro de la sesión. El nivel se deduce si no se indica.</summary>
    public void AppendLog(string message, LogLevel? level = null)
    {
        var entry = new LogEntry
        {
            Level = level ?? LogEntry.Classify(message),
            Message = message
        };

        RunOnUI(() =>
        {
            LogEntries.Add(entry);
            // Límite de memoria: 800 entradas son suficientes para una sesión de trabajo.
            while (LogEntries.Count > 800) LogEntries.RemoveAt(0);
            OnPropertyChanged(nameof(LogSummary));
            OnPropertyChanged(nameof(IsLogEmpty));
            OnPropertyChanged(nameof(IsLogFilterEmpty));
        });
    }

    public void ClearLog()
    {
        LogEntries.Clear();
        OnPropertyChanged(nameof(LogSummary));
        OnPropertyChanged(nameof(IsLogEmpty));
        OnPropertyChanged(nameof(IsLogFilterEmpty));
        AppendLog("Registro de la sesión vaciado.");
    }

    private static void RunOnUI(Action action)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) action();
        // Sin bloquear: un Invoke desde un hilo de trabajo se queda esperando a la UI (y a sus
        // diálogos modales), que es el camino habitual a un cuelgue.
        else d.BeginInvoke(action);
    }

    public void Dispose()
    {
        // El motor es un proceso independiente: cerrar la UI no debe detenerlo.
        // Si sigue activo, es él quien mantiene la curva del ventilador y no se restaura
        // el automático al cerrar la ventana (esa restauración la haría el motor).
        // Sin motor, el ventilador nunca debe quedarse en modo manual sin la app abierta.
        _gpuControl.KeepFanOnDispose = _engineLauncher.IsRunning;

        // Si el motor mantiene la curva, Dispose no debe restaurar el automático. Si no la
        // mantiene y el ventilador quedó manual, se restaura en segundo plano: nunca se bloquea
        // el cierre de la ventana esperando al controlador.
        if (!_gpuControl.IsFanManual || !_gpuControl.FanControlTouched)
        {
            _gpuControl.Dispose();
            return;
        }

        _ = Task.Run(_gpuControl.Dispose);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        var handler = PropertyChanged;
        if (handler is null) return;
        var args = new PropertyChangedEventArgs(name);
        var d = Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) handler(this, args);
        else d.BeginInvoke(new Action(() => handler(this, args)));
    }
}
