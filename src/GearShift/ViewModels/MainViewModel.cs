using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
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

public sealed partial class MainViewModel : INotifyPropertyChanged, IDisposable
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
    private string _selectedTweakStateFilter = "Todos los estados";
    private string _selectedDebloatStateFilter = "Todos los estados";
    private string _debloatSearchText = "";
    private string _revertSearchText = "";
    private string _logSearchText = "";
    private string _logLevelFilter = "Todos";
    private bool _logAutoScroll = true;
    private string _statusText = "Listo.";
    private string _turboStatusText = "El motor aplica el Modo Turbo.";
    private bool _isBusy;
    private int _busyProgress;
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
            return L.Tr("{0} seleccionados  ·  {1} visibles", selected, visible);
        }
    }
    public bool HasTweakSelection => AllTweaks.Any(t => t.Category != TweakCategory.Debloat && t.IsSelected);
    public string TweakSummaryShort
    {
        get
        {
            var applied = AllTweaks.Count(t => t.IsStateVerified && t.IsApplied && t.Category != TweakCategory.Debloat);
            return L.Tr("{0} ajustes aplicados", applied);
        }
    }
    public int DebloatVisibleCount => DebloatTweaks.Cast<Tweak>().Count();
    public string DebloatSelectionSummary
        => L.Tr("{0} marcados · {1} visibles",
            AllTweaks.Count(t => t.Category == TweakCategory.Debloat && t.IsSelected && t.CanApply), DebloatVisibleCount);
    public bool HasDebloatSelection => AllTweaks.Any(t => t.Category == TweakCategory.Debloat && t.IsSelected && t.CanApply);
    public int RevertibleCount => AllTweaks.Count(t => t.CanRevert);
    public int RevertibleVisibleCount => RevertibleTweaks.Cast<Tweak>().Count();
    public string RevertibleSelectionSummary
        => L.Tr("{0} marcados · {1} visibles",
            AllTweaks.Count(t => t.CanRevert && t.IsSelected), RevertibleVisibleCount);
    public bool HasRevertSelection => AllTweaks.Any(t => t.CanRevert && t.IsSelected);
    public IReadOnlyList<NetworkAdapterInfo> NetworkAdapters { get; }
    public string NetworkSummary => NetworkAdapters.Count == 1
        ? L.Tr("1 adaptador detectado")
        : L.Tr("{0} adaptadores detectados", NetworkAdapters.Count);

    public ObservableCollection<ProcessRow> Processes { get; } = new();
    public ObservableCollection<ProcessRow> TopMemoryProcesses { get; } = new();
    public ObservableCollection<CleanCategory> CleanerCategories { get; } = new();
    public PointCollection MemoryHistoryPoints { get; private set; } = new();
    public PointCollection MemoryHistoryAreaPoints { get; private set; } = new();
    private string _memoryHistorySummary = "Recopilando muestras...";
    public string MemoryHistorySummary { get => L.Tr(_memoryHistorySummary); private set { _memoryHistorySummary = value; OnPropertyChanged(); } }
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
    public string SelectedTweakStateFilter
    {
        get => _selectedTweakStateFilter;
        set
        {
            var normalized = value ?? "Todos los estados";
            if (_selectedTweakStateFilter == normalized) return;
            _selectedTweakStateFilter = normalized;
            OnPropertyChanged();
            RunOnUI(() => FilteredTweaks.Refresh());
            OnPropertyChanged(nameof(TweakSelectionSummary));
            OnPropertyChanged(nameof(VisibleTweakCount));
        }
    }
    public string SelectedDebloatStateFilter
    {
        get => _selectedDebloatStateFilter;
        set
        {
            var normalized = value ?? "Todos los estados";
            if (_selectedDebloatStateFilter == normalized) return;
            _selectedDebloatStateFilter = normalized;
            OnPropertyChanged();
            RunOnUI(() => DebloatTweaks.Refresh());
            OnPropertyChanged(nameof(DebloatVisibleCount));
            OnPropertyChanged(nameof(DebloatSelectionSummary));
        }
    }
    public string StatusText { get => L.Tr(_statusText); set { _statusText = value; OnPropertyChanged(); } }
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            _isBusy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApplyAutopilotRecommendation));
        }
    }
    public int BusyProgress
    {
        get => _busyProgress;
        set
        {
            if (_busyProgress == value) return;
            _busyProgress = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsBusyIndeterminate));
        }
    }
    public bool IsBusyIndeterminate => BusyProgress <= 0;

    public string SystemCpuText => _systemCpuPercent is null ? "—" : $"{_systemCpuPercent:0.#} %";
    public bool EngineRunning
    {
        get => _engineRunning;
        set
        {
            if (_engineRunning == value) return;
            _engineRunning = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(EngineStatusText));
            OnPropertyChanged(nameof(RevLimiterStatusText));
            SyncResidentServicesLoop();
        }
    }
    // Texto corto: se muestra en la barra lateral y en la tarjeta de métricas, donde el
    // espacio es limitado. El detalle del segundo plano vive en Ajustes.
    public string EngineStatusText => EngineRunning ? L.Tr("Motor activo") : L.Tr("Motor detenido");

    /// <summary>true cuando la aplicación se ejecuta en modo portátil (sin motor residente).</summary>
    public bool IsPortable => AppMode.IsPortable;

    public MainViewModel()
    {
        AppVersion = AppVersionInfo.CurrentString;
        VersionLine = $"v{AppVersion}  ·  Windows 10 / 11";

        LocalizationService.Apply(Settings.Language);
        ThemeService.ThemeChanged += OnThemeChanged;
        System = _systemInfo.GetSnapshot();
        _processService.SampleSystemCpuUsage(); // línea base para que el primer ciclo muestre una carga real
        NetworkAdapters = NetworkInfoService.GetAdapters();
        _engineLauncher = new EngineLauncher();
        _tweakService = new TweakService(_backup, _systemInfo);
        var isUiShot = Environment.GetCommandLineArgs().Any(argument =>
            argument.StartsWith("--ui-shot", StringComparison.OrdinalIgnoreCase));

        if (!isUiShot)
        {
            // Restaura ajustes retirados si una versión anterior dejó un respaldo creado por GearShift.
            _ = Task.Run(() =>
            {
                try
                {
                    foreach (var message in _tweakService.RestoreRetiredTweaks())
                        AppendLog(L.Tr("[AJUSTES] {0}", message), LogLevel.Info);
                }
                catch (Exception ex)
                {
                    AppendLog(L.Tr("[AJUSTES] No se pudieron migrar los ajustes retirados: {0}", ex.Message),
                        LogLevel.Warning);
                }
            });
        }

        if (!isUiShot && !AppMode.IsPortable)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    if (Settings.RunAtStartup)
                    {
                        var status = StartupService.EnsureTaskPersists();
                        if (status == "FIXED")
                            AppendLog("[ARRANQUE] La tarea programada del motor ya no se detiene por inactividad.",
                                LogLevel.Success);
                    }
                }
                catch (Exception ex) { AppendLog(L.Tr("[ARRANQUE] {0}", ex.Message), LogLevel.Warning); }
            });
        }

        // Se conservan todos los ajustes y se marca cuáles admite este equipo. Los que no
        // corresponden a su versión o build no se pueden aplicar, pero siguen disponibles
        // para revertir si ya estaban aplicados.
        _catalogTweaks = TweakCatalog.CreateAll();
        TweakLocalization.ApplyLanguage(Settings.Language, _catalogTweaks);
        foreach (var item in Settings.CustomTurboExecutables)
        {
            if (!string.IsNullOrWhiteSpace(item)) CustomTurboExecutables.Add(item.Trim());
        }
        foreach (var tweak in _catalogTweaks) tweak.IsSupported = IsTargetSupported(tweak, System);
        foreach (var t in _catalogTweaks)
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
            && MatchesAppliedState(tweak, SelectedDebloatStateFilter)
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
        _gpuVfMaxVoltageMv = Settings.GpuVfMaxVoltageMv;
        foreach (var point in Settings.GpuFanPoints)
            GpuFanPoints.Add(new GpuFanPoint(point.TemperatureC, point.FanPercent));
        // Cantidad fija de puntos de la curva del ventilador: nunca más, nunca menos.
        EnsureFixedFanPoints();
        foreach (var rule in Settings.ProcessRules) ProcessRules.Add(rule);
        foreach (var profile in Settings.GpuProfiles) GpuProfiles.Add(profile);
        InitializeGameProfiles();
        RefreshGameEngineStatus();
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
            // El motor lee settings.json: se persiste el bloqueo para que deje de intentar
            // controlar el ventilador de un portátil en el siguiente ciclo.
            _settingsService.ScheduleSave();
        }

        _ = InitializeGpuAsync();
        if (!isUiShot) SyncResidentServicesLoop();

        AppendLog(L.Tr("Sistema detectado: {0}. Admin: {1}.",
                System.Summary, System.IsAdministrator ? L.Tr("sí") : L.Tr("no")));
        if (!System.IsSupported) AppendLog("Advertencia: versión de Windows no reconocida como Windows 10/11; algunos ajustes pueden no aplicar.", LogLevel.Warning);
        AppendLog(L.Tr("Equipo detectado: {0}. Perfil sugerido: {1}.",
            System.DeviceType, L.Tr(ProfileCatalog.Get(ProfileCatalog.Suggest(System)).Name)));
        AppendLog("Detectando estado real de los ajustes en segundo plano...");
    }

    public void RefreshStates()
    {
        StatusText = "Detectando estado real de ajustes...";
        _tweakService.RefreshAppliedStates(AllTweaks);
        var appliedCount = AllTweaks.Count(t => t.IsStateVerified && t.IsApplied);
        var unknownCount = AllTweaks.Count(t => !t.IsStateVerified);
        StatusText = unknownCount == 0
            ? L.Tr("Escaneo completado: {0} ajustes aplicados; todos verificados.", appliedCount)
            : L.Tr("Escaneo completado: {0} aplicados; {1} no se pudieron verificar.", appliedCount, unknownCount);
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
        BusyProgress = 0;
        IsBusy = true;
        try
        {
            await Task.Run(() => work(this));
        }
        catch (Exception ex)
        {
            // Una tarea de fondo no debe tumbar la interfaz ni dejar el indicador de ocupado
            // bloqueado. El detalle queda en el registro para poder diagnosticarlo.
            AppendLog(L.Tr("[TAREA] Error inesperado: {0}", ex.Message), LogLevel.Error);
            StatusText = L.Tr("La tarea no se pudo completar: {0}", ex.Message);
        }
        finally
        {
            BusyProgress = 0;
            IsBusy = false;
        }
    }

    public (int ok, int fail) ApplySelected() => ApplySelected(null);

    private (int ok, int fail) ApplySelected(TweakCategory? category)
    {
        int ok = 0, fail = 0;
        var targets = AllTweaks.Where(x => x.IsSelected && x.CanApply
            && (category.HasValue ? x.Category == category.Value : x.Category != TweakCategory.Debloat)).ToList();
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            BusyProgress = (int)Math.Round((i + 1) * 100.0 / targets.Count);
            StatusText = string.Format(LocalizationService.T("Str_Busy_ApplyingBatch", "Aplicando {0}/{1}: {2}"), i + 1, targets.Count, t.Name);
            var res = _tweakService.Apply(t, message => AppendLog(message));
            AppendLog(L.Tr("[APLICAR] {0}: {1} - {2}", t.Name, res.Success ? "OK" : "ERROR", res.Message),
                res.Success ? LogLevel.Success : LogLevel.Error);
            if (res.Success) ok++; else fail++;
            t.IsSelected = false;
        }
        BusyProgress = 0;
        _tweakService.RefreshAppliedStates(AllTweaks);
        StatusText = L.Tr("Aplicación completada. OK: {0}, errores: {1}.", ok, fail);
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
        for (int i = 0; i < targets.Count; i++)
        {
            var tweak = targets[i];
            BusyProgress = (int)Math.Round((i + 1) * 100.0 / targets.Count);
            StatusText = string.Format(LocalizationService.T("Str_Busy_RevertingBatch", "Revirtiendo {0}/{1}: {2}"), i + 1, targets.Count, tweak.Name);
            var result = _tweakService.Revert(tweak, message => AppendLog(message));
            AppendLog(L.Tr("[REVERTIR] {0}: {1} - {2}", tweak.Name, result.Success ? "OK" : "ERROR", result.Message),
                result.Success ? LogLevel.Success : LogLevel.Error);
            if (result.Success) ok++; else fail++;
            tweak.IsSelected = false;
        }
        BusyProgress = 0;

        _tweakService.RefreshAppliedStates(AllTweaks);
        StatusText = L.Tr("Reversión completada. OK: {0}, errores: {1}.", ok, fail);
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
        if (IsBusy) return (L.Tr("No se ejecutó: hay otra tarea en curso."), false);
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
            AppendLog(L.Tr("[DESHACER] Ajustes: {0} restaurados, {1} con error, {2} sin restauración automática.",
                    tweaks.Restored, tweaks.Failed, tweaks.Unavailable),
                tweaks.Failed == 0 ? LogLevel.Success : LogLevel.Warning);
            lines.Add(tweaks.Failed == 0
                ? L.Tr("Ajustes: {0} restaurados.", tweaks.Restored)
                : L.Tr("Ajustes: {0} restaurados, {1} con error.", tweaks.Restored, tweaks.Failed));
            if (tweaks.Failed > 0) complete = false;
            if (tweaks.Unavailable > 0)
                lines.Add(L.Tr("Sin restauración automática: {0} ajustes.", tweaks.Unavailable));

            if (HasStartupBackup)
            {
                var (startupOk, startupRestored) = RestoreStartup();
                lines.Add(startupOk
                    ? L.Tr("Programas de inicio: {0} restaurados.", startupRestored)
                    : L.Tr("Programas de inicio: no se pudieron restaurar."));
                if (!startupOk) complete = false;
            }

            var (systemRestored, systemFailed, exclusionsLeft) = await Task.Run(() =>
                DefenderAndStorageService.RestoreAllStored(message => AppendLog(message)));
            if (systemRestored > 0 || systemFailed > 0)
                lines.Add(L.Tr("MPO, Core Parking, Defender y NVIDIA: {0} restaurados, {1} con error.", systemRestored, systemFailed));
            if (exclusionsLeft.Count > 0)
                lines.Add(L.Tr("Exclusiones de Defender: {0} sin retirar porque Defender está desactivado. Quedan anotadas para retirarlas cuando vuelva a estar activo.", exclusionsLeft.Count));
            if (systemFailed > 0 || exclusionsLeft.Count > 0) complete = false;
            // La página NVIDIA conserva lo último leído: sin esto, «Aplicar» volvería a escribirlo.
            if (NvDrsSettings.Available) NvDrsSettings = await Task.Run(NvApiDrsService.ReadGlobalSettings);

            var (irqRestored, irqFailed) = await Task.Run(() =>
                _latencyService.RestoreAllStored(message => AppendLog(message)));
            if (irqRestored > 0 || irqFailed > 0)
                lines.Add(L.Tr("MSI-X / IRQ / RSS: {0} restaurados, {1} con error.", irqRestored, irqFailed));
            if (irqFailed > 0) complete = false;

            // ResetGpuDefaultsAsync comprueba IsBusy: hay que liberarlo antes de llamarlo.
            IsBusy = false;
            var gpu = await ResetGpuDefaultsAsync();
            IsBusy = true;
            lines.Add(gpu switch
            {
                GpuUndoOutcome.Restored => L.Tr("GPU: valores guardados restaurados."),
                GpuUndoOutcome.Nothing => L.Tr("GPU: sin cambios que restaurar."),
                GpuUndoOutcome.NoBaseline => L.Tr("GPU: no se restauró; no hay una línea base válida."),
                _ => L.Tr("GPU: no se pudo restaurar. Revisa el registro.")
            });
            if (gpu is GpuUndoOutcome.NoBaseline or GpuUndoOutcome.Failed) complete = false;

            lines.Add(engineStopped ? L.Tr("Motor: detenido.") : L.Tr("Motor: no se pudo detener."));
            if (!engineStopped) complete = false;

            await Task.Run(RefreshStates);
            lines.Add(complete ? L.Tr("Deshacer completo.") : L.Tr("Deshacer incompleto: revisa el registro."));
            StatusText = complete
                ? "Deshacer completo: ajustes, inicio y GPU restaurados, motor detenido."
                : "Deshacer incompleto: revisa qué parte falló en el resultado.";
        }
        catch (Exception ex)
        {
            AppendLog(L.Tr("[DESHACER] Error inesperado: {0}", ex.Message), LogLevel.Error);
            lines.Add(L.Tr("Error inesperado: {0}", ex.Message));
            StatusText = L.Tr("Deshacer incompleto: {0}", ex.Message);
            complete = false;
        }
        finally { IsBusy = false; }

        return (string.Join(Environment.NewLine, lines), complete);
    }

    private static void RunOnUI(Action action)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) action();
        // Sin bloquear: un Invoke desde un hilo de trabajo se queda esperando a la UI (y a sus
        // diálogos modales), que es el camino habitual a un cuelgue.
        else
        {
            try { d.BeginInvoke(action); }
            catch { } // la ventana ya se está cerrando
        }
    }

    public void Dispose()
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        try { StopResidentServicesLoop(); } catch { }
        try { _revLimiterService.Dispose(); } catch { }
        try { _gameSessionService.Dispose(); } catch { }
        try { _latencyService.Dispose(); } catch { }
        // La guarda de memoria: si el motor está activo, él gestiona (y restaura al detenerse)
        // las suspensiones; la UI no las toca para no pisar al motor. Sin motor, la UI reanuda
        // lo que haya suspendido, así cerrar la ventana no deja apps de fondo congeladas.
        if (!_engineLauncher.IsRunning)
        {
            try { _gameMemoryGuard.RestoreAll(); } catch { }
        }
        // Al cerrar, volcamos el guardado que estuviera esperando los 200 ms del debounce.
        try { _settingsService.FlushPendingSave(); } catch { }

        // El motor es un proceso independiente: cerrar la UI no debe detenerlo.
        // Si sigue activo, es él quien mantiene la curva del ventilador y no se restaura
        // el automático al cerrar la ventana (esa restauración la haría el motor).
        // Sin motor, el ventilador nunca debe quedarse en modo manual sin la app abierta.
        _gpuControl.KeepFanOnDispose = _engineLauncher.IsRunning;

        // Si el motor mantiene la curva, Dispose no debe restaurar el automático. Si no la
        // mantiene y el ventilador quedó manual, se intenta restaurar con un plazo corto:
        // cerrar la app no debe dejar el ventilador bloqueado en un nivel fijo.
        if (!_gpuControl.IsFanManual || !_gpuControl.FanControlTouched)
        {
            _gpuControl.Dispose();
            return;
        }

        var restore = Task.Run(_gpuControl.Dispose);
        try { restore.Wait(TimeSpan.FromSeconds(2)); } catch { }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        var handler = PropertyChanged;
        if (handler is null) return;
        var args = new PropertyChangedEventArgs(name);
        var d = Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) handler(this, args);
        else
        {
            try { d.BeginInvoke(new Action(() => handler(this, args))); }
            catch { }
        }
    }
}
