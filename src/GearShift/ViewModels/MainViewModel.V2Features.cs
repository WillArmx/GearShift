using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GearShift.Models;
using GearShift.Services;
using L = GearShift.Services.LocalizationService;

namespace GearShift.ViewModels;

public sealed partial class MainViewModel
{
    private readonly LatencyAndInterruptService _latencyService = new();
    private readonly RevLimiterService _revLimiterService = new();
    private readonly object _residentLock = new();
    private CancellationTokenSource? _residentCts;
    private Task? _residentTask;
    private int _v2TickRunning;
    private int _latencyRefreshRunning;
    private int _defenderRefreshRunning;
    private MemoryAutoOptimizer? _memoryAutoOptimizer;
    private MemoryAutoOptimizer MemoryOptimizer => _memoryAutoOptimizer ??= new MemoryAutoOptimizer(_memoryService);

    private CpuTopologyInfo? _cpuTopology;
    public CpuTopologyInfo CpuTopology => _cpuTopology ??= CpuTopologyService.Detect();

    public bool CanUseHybridTopology => CpuTopology.IsHybrid;
    public bool CanUseDualCcdTopology => CpuTopology.IsDualCcd;
    public bool CanUseSmtTopology => CpuTopology.HasSmt;

    public ObservableCollection<PciInterruptDevice> PciInterruptDevices { get; } = new();
    public ObservableCollection<NicRssInfo> NicRssAdapters { get; } = new();
    public ObservableCollection<GameLibraryFolder> GameFolders { get; } = new();

    private MemoryListSnapshot _standbySnapshot = new(0, 0, 0, 0, false);
    public MemoryListSnapshot StandbySnapshot
    {
        get => _standbySnapshot;
        private set { _standbySnapshot = value; OnPropertyChanged(); OnPropertyChanged(nameof(StandbySummaryText)); }
    }
    public string StandbySummaryText => StandbySnapshot.Supported
        ? L.Tr("Standby: {0:N0} MB · Modificada: {1:N0} MB · Libre: {2:N0} MB",
            StandbySnapshot.StandbyMb, StandbySnapshot.ModifiedMb, StandbySnapshot.FreeMb)
        : L.Tr("Standby List no disponible (requiere administrador).");

    private string _standbyActionText = "Optimización de memoria en espera.";
    public string StandbyActionText
    {
        get => L.Tr(_standbyActionText);
        private set { _standbyActionText = value; OnPropertyChanged(); }
    }

    private TimerMeasureResult? _lastTimerMeasure;
    public TimerMeasureResult? LastTimerMeasure
    {
        get => _lastTimerMeasure;
        private set { _lastTimerMeasure = value; OnPropertyChanged(); OnPropertyChanged(nameof(TimerMeasureSummary)); }
    }
    public string TimerMeasureSummary
    {
        get
        {
            if (LastTimerMeasure is null)
                return L.Tr("Pulsa «Medir precisión» para consultar la resolución del reloj del sistema y la latencia de despertar de Thread.Sleep(1).");

            var sysText = LastTimerMeasure.SystemTimerCurrentMs.HasValue
                ? L.Tr("Resolución del sistema (NtQueryTimerResolution): {0:F2} ms (rango {1:F2}–{2:F2} ms) · ",
                    LastTimerMeasure.SystemTimerCurrentMs, LastTimerMeasure.SystemTimerMinMs, LastTimerMeasure.SystemTimerMaxMs)
                : "";
            return sysText + L.Tr("Despertar Thread.Sleep(1): prom. {0:F2} ms · P99 {1:F2} ms · Máx {2:F2} ms · Jitter {3:F2} ms — {4}",
                LastTimerMeasure.AverageWakeMs, LastTimerMeasure.P99WakeMs, LastTimerMeasure.MaxWakeMs,
                LastTimerMeasure.JitterMs, L.Tr(LastTimerMeasure.Verdict));
        }
    }

    private DpcSample _currentDpc = new(0, 0, 0, "Sin muestrear", "");
    public DpcSample CurrentDpc
    {
        get => _currentDpc;
        private set
        {
            _currentDpc = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DpcSummaryText));
            OnPropertyChanged(nameof(DpcTimeText));
            OnPropertyChanged(nameof(InterruptTimeText));
            OnPropertyChanged(nameof(DpcsPerSecText));
        }
    }
    public string DpcTimeText => CurrentDpc.IsAvailable
        ? L.Tr("{0:F2}%", CurrentDpc.DpcTimePercent)
        : L.Tr("N/D");
    public string InterruptTimeText => CurrentDpc.IsAvailable
        ? L.Tr("{0:F2}%", CurrentDpc.InterruptTimePercent)
        : L.Tr("N/D");
    public string DpcsPerSecText => CurrentDpc.IsAvailable
        ? L.Tr("{0:N0}", CurrentDpc.DpcsPerSec)
        : L.Tr("N/D");
    public string DpcSummaryText => CurrentDpc.IsAvailable
        ? L.Tr("DPC: {0:F2}% · ISR: {1:F2}% · {2:N0} DPC/s — {3}",
            CurrentDpc.DpcTimePercent, CurrentDpc.InterruptTimePercent, CurrentDpc.DpcsPerSec, L.Tr(CurrentDpc.HealthLabel))
        : CurrentDpc.TopDriverHint;

    private NvDrsSettingsSnapshot _nvDrsSettings = new() { Available = false, StatusMessage = "Pulsa «Leer perfil DRS» para consultar nvapi64.dll." };
    public NvDrsSettingsSnapshot NvDrsSettings
    {
        get => _nvDrsSettings;
        private set { _nvDrsSettings = value; OnPropertyChanged(); }
    }

    private StorageAndDisplayStatus _storageDisplayStatus = new(false, false, true, "Pendiente de escaneo...", "Core Parking disponible");
    public StorageAndDisplayStatus StorageDisplayStatus
    {
        get => _storageDisplayStatus;
        private set { _storageDisplayStatus = value; OnPropertyChanged(); }
    }

    private AutopilotReport? _autopilotReport;
    public AutopilotReport? AutopilotReport
    {
        get => _autopilotReport;
        private set
        {
            _autopilotReport = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasAutopilotReport));
            OnPropertyChanged(nameof(AutopilotRecommendationText));
            OnPropertyChanged(nameof(CanApplyAutopilotRecommendation));
        }
    }
    public bool HasAutopilotReport => AutopilotReport is not null;
    public bool CanApplyAutopilotRecommendation => HasAutopilotReport && !IsBusy;
    public string AutopilotRecommendationText => AutopilotReport is null
        ? L.Tr("Analiza tu equipo para obtener una recomendación adaptada a tu hardware.")
        : L.Tr("Perfil recomendado: {0} · {1}", L.Tr(AutopilotReport.RecommendedProfileName), L.Tr(AutopilotReport.RecommendedReason));

    private BottleneckSnapshot _currentBottleneck = new(0, null, 0, 0, 0, 0, 0, "Pulsa actualizar o inicia un muestreo.");
    public BottleneckSnapshot CurrentBottleneck
    {
        get => _currentBottleneck;
        private set { _currentBottleneck = value; OnPropertyChanged(); }
    }

    private BenchmarkSession? _benchmarkBefore;
    public BenchmarkSession? BenchmarkBefore
    {
        get => _benchmarkBefore;
        private set { _benchmarkBefore = value; OnPropertyChanged(); OnPropertyChanged(nameof(BenchmarkComparisonText)); }
    }

    private BenchmarkSession? _benchmarkAfter;
    public BenchmarkSession? BenchmarkAfter
    {
        get => _benchmarkAfter;
        private set { _benchmarkAfter = value; OnPropertyChanged(); OnPropertyChanged(nameof(BenchmarkComparisonText)); }
    }

    private string _benchmarkStatusText = "Listo para capturar una sesión de referencia (Antes vs. Después).";
    public string BenchmarkStatusText
    {
        get => L.Tr(_benchmarkStatusText);
        private set { _benchmarkStatusText = value; OnPropertyChanged(); }
    }

    public string BenchmarkComparisonText
    {
        get
        {
            var before = BenchmarkBefore;
            var after = BenchmarkAfter;
            if (before is null)
            {
                if (after is null)
                    return L.Tr("Captura «Antes» y luego «Después» (8 s cada uno) con el sistema estable para medir cambios reales en DPC, Standby, RAM libre y precisión del temporizador.");
                return L.Tr("Después: {0} · Timer {1:F2} ms (P99 {2:F2} ms) · Standby {3:N0} MB.",
                    FormatBenchmarkDpc(after), after.TimerWakeAvgMs,
                    after.TimerWakeP99Ms, after.AvgStandbyMb);
            }
            if (after is null)
                return L.Tr("Antes: {0} · Timer {1:F2} ms (P99 {2:F2} ms) · Standby {3:N0} MB.",
                    FormatBenchmarkDpc(before), before.TimerWakeAvgMs,
                    before.TimerWakeP99Ms, before.AvgStandbyMb);

            var dpcDeltaText = after.HasDpcData && before.HasDpcData
                ? L.Tr("DPC {0:+0.00;-0.00;0.00}%",
                    after.AvgDpcPercent - before.AvgDpcPercent)
                : L.Tr("DPC N/D (dato no disponible en una o ambas muestras)");
            var timerDelta = after.TimerWakeAvgMs - before.TimerWakeAvgMs;
            var timerP99Delta = after.TimerWakeP99Ms - before.TimerWakeP99Ms;
            var sbDelta = after.AvgStandbyMb - before.AvgStandbyMb;
            return L.Tr("Delta real (Después vs Antes): {0} · Timer prom. {1:+0.00;-0.00;0.00} ms (P99 {2:+0.00;-0.00;0.00} ms) · Standby {3:+#,0;-#,0;0} MB",
                dpcDeltaText, timerDelta, timerP99Delta, sbDelta);
        }
    }

    private static string FormatBenchmarkDpc(BenchmarkSession session) => session.HasDpcData
        ? L.Tr("DPC {0:F2}% (P99 {1:F2}%)", session.AvgDpcPercent, session.P99DpcPercent)
        : L.Tr("DPC N/D");

    private PresentMonCaptureMetrics? _presentMonBefore;
    public PresentMonCaptureMetrics? PresentMonBefore
    {
        get => _presentMonBefore;
        private set { _presentMonBefore = value; OnPropertyChanged(); OnPropertyChanged(nameof(PresentMonComparisonText)); }
    }

    private PresentMonCaptureMetrics? _presentMonAfter;
    public PresentMonCaptureMetrics? PresentMonAfter
    {
        get => _presentMonAfter;
        private set { _presentMonAfter = value; OnPropertyChanged(); OnPropertyChanged(nameof(PresentMonComparisonText)); }
    }

    private string _presentMonStatusText = "Importa un CSV de PresentMon para ver FPS y latencia reales del juego.";
    public string PresentMonStatusText
    {
        get => L.Tr(_presentMonStatusText);
        private set { _presentMonStatusText = value; OnPropertyChanged(); OnPropertyChanged(nameof(PresentMonComparisonText)); }
    }

    public string PresentMonComparisonText
    {
        get
        {
            if (PresentMonBefore is null && PresentMonAfter is null) return L.Tr(_presentMonStatusText);
            if (PresentMonBefore is null) return FormatPresentMon("Después", PresentMonAfter!);
            if (PresentMonAfter is null) return FormatPresentMon("Antes", PresentMonBefore);

            var before = PresentMonBefore;
            var after = PresentMonAfter;
            if (!string.Equals(before.Application, after.Application, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(before.FrameTimeMetric, after.FrameTimeMetric, StringComparison.Ordinal))
                return L.Tr("No compares directamente: usa el mismo juego y métrica. Antes: {0} · Después: {1}",
                    FormatPresentMon("Antes", before), FormatPresentMon("Después", after));

            var averageDeltaPercent = before.AverageFps > 0
                ? (after.AverageFps / before.AverageFps - 1) * 100
                : 0;
            var lowDeltaPercent = before.OnePercentLowFps > 0
                ? (after.OnePercentLowFps / before.OnePercentLowFps - 1) * 100
                : 0;
            var comparison = L.Tr("FPS promedio {0:N1} → {1:N1} ({2:+0.0;-0.0;0}%) · 1% low {3:N1} → {4:N1} ({5:+0.0;-0.0;0}%).",
                before.AverageFps, after.AverageFps, averageDeltaPercent,
                before.OnePercentLowFps, after.OnePercentLowFps, lowDeltaPercent);
            if (before.AverageLatencyMs.HasValue && after.AverageLatencyMs.HasValue
                && string.Equals(before.LatencyMetric, after.LatencyMetric, StringComparison.Ordinal))
                comparison += " " + L.Tr("Latencia ({0}) {1:N1} → {2:N1} ms.",
                    LatencyMetricLabel(before.LatencyMetric), before.AverageLatencyMs.Value, after.AverageLatencyMs.Value);
            else if (before.AverageLatencyMs.HasValue && after.AverageLatencyMs.HasValue)
                comparison += " " + L.Tr("Latencia no comparada: PresentMon usó métricas diferentes.");
            else if (before.AverageLatencyMs.HasValue != after.AverageLatencyMs.HasValue)
                comparison += " " + L.Tr("Latencia no comparada: solo una captura incluye esa métrica.");
            if (before.HasOtherCaptures || after.HasOtherCaptures)
                comparison += " " + L.Tr("Alguna captura contenía varios procesos o cadenas; verifica el grupo analizado.");
            if (before.IsShortCapture || after.IsShortCapture)
                comparison += " " + L.Tr("Muestra corta: el 1% low es menos estable con menos de 1.000 fotogramas.");
            return comparison;
        }
    }

    public async Task<bool> ImportPresentMonCaptureAsync(string path, bool isAfter)
    {
        try
        {
            var metrics = await Task.Run(() => PresentMonCsvAnalyzer.AnalyzeFile(path));
            if (isAfter) PresentMonAfter = metrics;
            else PresentMonBefore = metrics;
            PresentMonStatusText = L.Tr("CSV cargado: {0} · {1:N0} fotogramas analizados.", metrics.Application, metrics.FrameCount);
            if (metrics.HasOtherCaptures)
                PresentMonStatusText += " " + L.Tr("El archivo tenía más procesos o cadenas; se analizó el grupo con más fotogramas.");
            if (metrics.IsShortCapture)
                PresentMonStatusText += " " + L.Tr("Para comparar, captura la misma escena durante 30–60 s.");
            StatusText = PresentMonStatusText;
            AppendLog("[JUEGO] " + PresentMonStatusText, LogLevel.Success);
            return true;
        }
        catch (Exception ex)
        {
            PresentMonStatusText = L.Tr("No se pudo leer ese CSV. Elige un archivo PresentMon con datos de fotogramas.");
            StatusText = PresentMonStatusText;
            AppendLog(L.Tr("[JUEGO] Importación PresentMon fallida: {0}", ex.Message), LogLevel.Warning);
            return false;
        }
    }

    private static string FormatPresentMon(string label, PresentMonCaptureMetrics metrics)
    {
        var text = L.Tr("{0}: {1} · {2:N0} fotogramas · {3:N1} FPS promedio · {4:N1} FPS 1% low · P99 {5:N2} ms.",
            L.Tr(label), metrics.Application, metrics.FrameCount, metrics.AverageFps,
            metrics.OnePercentLowFps, metrics.P99FrameTimeMs);
        if (metrics.AverageLatencyMs.HasValue)
            text += " " + L.Tr("Latencia {0}: promedio {1:N1} ms, P95 {2:N1} ms.",
                LatencyMetricLabel(metrics.LatencyMetric), metrics.AverageLatencyMs.Value,
                metrics.P95LatencyMs ?? metrics.AverageLatencyMs.Value);
        if (metrics.HasOtherCaptures)
            text += " " + L.Tr("Se analizó el grupo de proceso/cadena con más fotogramas.");
        if (metrics.IsShortCapture)
            text += " " + L.Tr("Muestra corta; el 1% low es orientativo.");
        return text;
    }

    private static string LatencyMetricLabel(string metric) => metric switch
    {
        "MsClickToPhotonLatency" => L.Tr("clic a fotón"),
        "MsPCLatency" => L.Tr("PC a pantalla"),
        "DisplayLatency" => L.Tr("inicio a pantalla"),
        _ => metric
    };

    private string _engineRevLimiterStatus = "";
    public string RevLimiterStatusText => L.Tr(EngineRunning
        ? (!string.IsNullOrWhiteSpace(_engineRevLimiterStatus)
            ? _engineRevLimiterStatus
            : (Settings.RevLimiterEnabled ? "RevLimiter activo en el motor en segundo plano." : "RevLimiter desactivado."))
        : _revLimiterService.LastActionSummary);

    public bool RevLimiterEnabled
    {
        get => Settings.RevLimiterEnabled;
        set
        {
            Settings.RevLimiterEnabled = value;
            if (!value)
            {
                _revLimiterService.RestoreAll();
                _engineRevLimiterStatus = "RevLimiter desactivado.";
            }
            else
            {
                _engineRevLimiterStatus = EngineRunning
                    ? "RevLimiter activo en el motor en segundo plano."
                    : "";
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(RevLimiterStatusText));
            SaveSettings(silent: true);
            SyncResidentServicesLoop();
        }
    }

    // Si el motor independiente está activo, él ejecuta RevLimiter y la optimización de
    // memoria para mantenerlos activos con la UI cerrada; el bucle local solo actúa si el
    // motor está detenido.
    public void SyncResidentServicesLoop()
    {
        var shouldRunInUi = !EngineRunning && (Settings.RevLimiterEnabled || Settings.RamAutoEnabled
            || Settings.GameEngineEnabled || Settings.GameMemoryGuardEnabled
            || Settings.ProcessRules.Count > 0);
        lock (_residentLock)
        {
            if (!shouldRunInUi)
            {
                StopResidentServicesLoopLocked();
                if (EngineRunning) _revLimiterService.RestoreAll();
                // El motor independiente toma el relevo de las sesiones de juego; si no hay
                // motor, aquí se restauran afinidad, temporizador, plan y perfiles DRS.
                try { _gameSessionService.EndAll(); } catch { }
                // Sin motor ni bucle, nadie más reanudaría las apps que suspendió la guarda.
                if (!EngineRunning) try { _gameMemoryGuard.RestoreAll(); } catch { }
                return;
            }
            if (_residentTask is not null && !_residentTask.IsCompleted)
                return;

            var cts = new CancellationTokenSource();
            _residentCts = cts;
            // El RevLimiter necesita tics de 2 s. El intervalo de Standby se aplica aparte.
            var interval = TimeSpan.FromSeconds(2);
            _residentTask = Task.Run(() => RunResidentServicesLoopAsync(interval, cts.Token), cts.Token);
        }
    }

    internal void RefreshResidentStatusFromEngine()
    {
        if (!EngineRunning) return;

        var pbText = ReadSharedStatusFile(RevLimiterService.StatusPath);
        if (!string.IsNullOrWhiteSpace(pbText) && pbText != _engineRevLimiterStatus)
        {
            _engineRevLimiterStatus = pbText;
            OnPropertyChanged(nameof(RevLimiterStatusText));
        }

        var sbText = ReadSharedStatusFile(StandbyListService.StatusPath);
        if (!string.IsNullOrWhiteSpace(sbText) && sbText != StandbyActionText)
        {
            StandbyActionText = sbText;
        }
    }

    private static string? ReadSharedStatusFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Trim();
        }
        catch { return null; }
    }

    private void RestartResidentServicesLoopIfActive()
    {
        lock (_residentLock)
        {
            StopResidentServicesLoopLocked();
        }
        SyncResidentServicesLoop();
    }

    public void StopResidentServicesLoop()
    {
        Task? toWait;
        lock (_residentLock)
        {
            toWait = _residentTask;
            StopResidentServicesLoopLocked();
        }
        try { toWait?.Wait(TimeSpan.FromSeconds(1)); } catch { }
    }

    private void StopResidentServicesLoopLocked()
    {
        try { _residentCts?.Cancel(); } catch { }
        try { _residentCts?.Dispose(); } catch { }
        _residentCts = null;
        _residentTask = null;
    }

    private async Task RunResidentServicesLoopAsync(TimeSpan interval, CancellationToken token)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                if (token.IsCancellationRequested) break;

                if (Settings.RamAutoEnabled)
                {
                    var customGames = CustomGameSet();
                    var cpu = _processService.SampleSystemCpuUsage();
                    var result = MemoryOptimizer.TryRun(Settings, DateTime.UtcNow, cpu, customGames);
                    if (result is not null)
                    {
                        var updated = StandbyListService.GetMemoryListSnapshot();
                        var snapshot = _memoryService.GetStatus();
                        if (result.DetectionFailed)
                        {
                            RunOnUI(() =>
                            {
                                StandbySnapshot = updated;
                                StandbyActionText = L.Tr("Optimización de memoria omitida (no se pudo verificar la protección).");
                            });
                        }
                        else
                        {
                            var standbyText = result.StandbyPurged ? L.Tr("Standby purgada") : L.Tr("Standby conservada");
                            var msg = result.GameDetected
                                ? L.Tr("Juego protegido · {0} MB liberados ({1} procesos ajustados; {2}).",
                                    result.RecoveredMb, result.TrimmedProcesses, standbyText)
                                : L.Tr("Optimización de memoria: {0} MB liberados ({1}; {2} procesos ajustados).",
                                    result.RecoveredMb, standbyText, result.TrimmedProcesses);
                            RunOnUI(() =>
                            {
                                ApplyMemoryStatus(snapshot);
                                StandbySnapshot = updated;
                                UpdateMemoryHistory();
                                RamCleanResultText = msg;
                                StandbyActionText = msg;
                            });
                        }
                    }
                }

                // Sin motor, las reglas guardadas se aplican mientras la ventana siga abierta.
                if (Settings.ProcessRules.Count > 0)
                    try { _processRules.Apply(Settings, _processService, message => AppendLog(message)); } catch { }

                if (Settings.RevLimiterEnabled)
                {
                    var customGames = Settings.CustomTurboExecutables.Count > 0
                        ? new HashSet<string>(Settings.CustomTurboExecutables, StringComparer.OrdinalIgnoreCase)
                        : null;
                    _revLimiterService.Tick(true, customGameExecutables: customGames);
                    RunOnUI(() => OnPropertyChanged(nameof(RevLimiterStatusText)));
                }

                if (Settings.GameEngineEnabled)
                {
                    try { _gameSessionService.Apply(Settings); } catch { }
                    RunOnUI(RefreshGameEngineStatus);
                }

                // La guarda solo escanea si está activa o queda estado pendiente de limpiar.
                if (Settings.GameMemoryGuardEnabled || File.Exists(GameMemoryGuard.StatePath))
                {
                    var guardGames = Settings.CustomTurboExecutables.Count > 0
                        ? new HashSet<string>(Settings.CustomTurboExecutables, StringComparer.OrdinalIgnoreCase)
                        : null;
                    try { _gameMemoryGuard.Tick(Settings, guardGames); } catch { }
                    RunOnUI(RefreshGameGuardStatus);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    public void RefreshV2TelemetryTick()
    {
        if (Interlocked.Exchange(ref _v2TickRunning, 1) == 1) return;

        // La CPU del sistema también alimenta el panel de Inicio y el diagnóstico de
        // cuello de botella; no debe depender de haber abierto la página de procesos.
        var sampledCpu = _processService.SampleSystemCpuUsage();
        if (sampledCpu is { } cpuValue)
        {
            _systemCpuPercent = cpuValue;
            OnPropertyChanged(nameof(SystemCpuText));
        }

        var cpuPct = _systemCpuPercent;

        _ = Task.Run(() =>
        {
            try
            {
                // Con batería no se consulta: leer la GPU NVIDIA de un portátil puede impedir que se apague.
                var gpuLoad = System.IsLaptop && !GameSessionService.IsOnAcPower() ? null : ReadGpuLoad();
                var memList = StandbyListService.GetMemoryListSnapshot();
                var dpc = _latencyService.SampleDpc();
                var bottleneck = TelemetryAndBenchmarkService.CaptureBottleneckSample(cpuPct, gpuLoad, dpc, memList);

                RunOnUI(() =>
                {
                    StandbySnapshot = memList;
                    CurrentDpc = dpc;
                    CurrentBottleneck = bottleneck;
                });
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _v2TickRunning, 0);
            }
        });
    }

    /// <summary>Carga actual de la GPU para el diagnóstico, o null si no hay un dato real.</summary>
    private double? ReadGpuLoad() => _gpuControl.IsAvailable
        ? _gpuControl.TryReadLoadPercent()
        : GpuStatus.HasGpuLoadData ? GpuStatus.GpuLoadPercent : null;

    public async Task RunTimerMeasureAsync()
    {
        StatusText = "Midiendo precisión real del temporizador...";
        LastTimerMeasure = await Task.Run(() => StandbyListService.MeasureSleepPrecision(30));
        StatusText = "Medición del temporizador completada.";
    }

    public async Task RefreshLatencyAndInterruptsAsync()
    {
        if (Interlocked.Exchange(ref _latencyRefreshRunning, 1) == 1) return;
        StatusText = "Escaneando dispositivos PCIe, colas RSS y latencia DPC...";
        try
        {
            CurrentDpc = await Task.Run(() => _latencyService.SampleDpc());

            // El DPC se puede leer en partida. PCIe y RSS usan WMI/PowerShell, así que esperan.
            var customGames = CustomGameSet();
            var session = await Task.Run(() =>
            {
                var game = ProcessProtection.IsGameSession(out var failed, customGames);
                return (Game: game, Failed: failed);
            });
            if (session.Game || session.Failed)
            {
                StatusText = session.Game
                    ? "DPC actualizado. El escaneo PCIe/RSS se pospone: hay un juego abierto."
                    : "DPC actualizado. El escaneo PCIe/RSS se pospuso por seguridad.";
                return;
            }

            var pci = await Task.Run(() => _latencyService.EnumeratePciDevices());
            var rss = await Task.Run(() => _latencyService.GetNicRssInfo());

            PciInterruptDevices.Clear();
            foreach (var d in pci) PciInterruptDevices.Add(d);

            NicRssAdapters.Clear();
            foreach (var n in rss) NicRssAdapters.Add(n);

            StatusText = L.Tr("Escaneo completado: {0} {1} y {2} {3}.",
                pci.Count, pci.Count == 1 ? L.Tr("dispositivo PCIe") : L.Tr("dispositivos PCIe"),
                rss.Count, rss.Count == 1 ? L.Tr("adaptador RSS") : L.Tr("adaptadores RSS"));
        }
        catch (Exception ex)
        {
            // Sin este aviso el pie se quedaba en «Escaneando...» si WMI/PowerShell fallaba.
            StatusText = "No se pudo completar el escaneo PCIe/RSS.";
            AppendLog(L.Tr("[LATENCIA] Error de escaneo: {0}", ex.Message), LogLevel.Error);
        }
        finally
        {
            Interlocked.Exchange(ref _latencyRefreshRunning, 0);
        }
    }

    public async Task ApplyPciInterruptPolicyAsync(PciInterruptDevice dev, bool enableMsi, long mask)
    {
        var (ok, err) = await Task.Run(() =>
        {
            var success = _latencyService.ApplyInterruptPolicy(dev, enableMsi, mask, _backup, out var e);
            return (success, e);
        });
        StatusText = ok
            ? L.Tr("Interrupt Policy actualizado para {0} (reinicia para aplicar cambios de IRQ).", dev.FriendlyName)
            : L.Tr("Error en Interrupt Policy: {0}", err);
        await RefreshLatencyAndInterruptsAsync();
    }

    public async Task ResetPciInterruptPolicyAsync(PciInterruptDevice dev)
    {
        var (ok, err) = await Task.Run(() =>
        {
            var success = _latencyService.ResetInterruptPolicy(dev, out var e);
            return (success, e);
        });
        StatusText = ok
            ? L.Tr("MSI e Interrupt Policy restaurados desde respaldo en {0} (reinicia para aplicar).", dev.FriendlyName)
            : L.Tr("Error al restaurar IRQ: {0}", err);
        await RefreshLatencyAndInterruptsAsync();
    }

    public async Task AlignNicRssAsync(NicRssInfo nic, int baseCore, int queues)
    {
        var (ok, msg) = await Task.Run(() =>
        {
            var success = _latencyService.AlignNicRss(nic, baseCore, queues, out var m);
            return (success, m);
        });
        StatusText = msg;
        if (ok) await RefreshLatencyAndInterruptsAsync();
    }

    public async Task ResetNicRssAsync(NicRssInfo nic)
    {
        var (ok, msg) = await Task.Run(() =>
        {
            var success = _latencyService.ResetNicRss(nic.AdapterName, out var m);
            return (success, m);
        });
        StatusText = msg;
        if (ok) await RefreshLatencyAndInterruptsAsync();
    }

    public async Task AutoOptimizePciInterruptsAsync()
    {
        StatusText = "Optimizando MSI/MSI-X y afinidad IRQ de GPU, USB/xHCI y Red...";
        var (_, msg) = await Task.Run(() =>
        {
            var res = _latencyService.AutoOptimizeInterrupts(CpuTopology, _backup, out var m);
            return (res, m);
        });
        await RefreshLatencyAndInterruptsAsync();
        StatusText = msg;
    }

    public async Task RestoreAllPciInterruptsAsync()
    {
        StatusText = "Restaurando políticas IRQ/MSI-X desde respaldo...";
        var (_, msg) = await Task.Run(() =>
        {
            var res = _latencyService.RestoreAllIrqPolicies(out var m);
            return (res, m);
        });
        await RefreshLatencyAndInterruptsAsync();
        StatusText = msg;
    }

    public async Task AutoAlignAllRssAsync()
    {
        StatusText = "Alineando colas RSS de adaptadores de red...";
        var (_, msg) = await Task.Run(() =>
        {
            var res = _latencyService.AutoAlignAllNicRss(CpuTopology, out var m);
            return (res, m);
        });
        await RefreshLatencyAndInterruptsAsync();
        StatusText = msg;
    }

    public async Task LoadNvDrsAsync()
    {
        StatusText = "Consultando perfil global NVIDIA vía NvAPI_DRS...";
        NvDrsSettings = await Task.Run(NvApiDrsService.ReadGlobalSettings);
        StatusText = NvDrsSettings.StatusMessage;
    }

    public async Task ApplyNvDrsAsync()
    {
        var snap = NvDrsSettings;
        var (ok, msg) = await Task.Run(() =>
        {
            var success = NvApiDrsService.ApplyGlobalSettings(snap, out var m);
            return (success, m);
        });
        StatusText = msg;
        if (ok) NvDrsSettings = await Task.Run(NvApiDrsService.ReadGlobalSettings);
    }

    public async Task RestorePreviousNvDrsAsync()
    {
        var (ok, msg) = await Task.Run(() =>
        {
            var success = NvApiDrsService.RestorePreviousBackup(out var m);
            return (success, m);
        });
        StatusText = msg;
        if (ok) NvDrsSettings = await Task.Run(NvApiDrsService.ReadGlobalSettings);
    }

    public async Task RestoreNvDrsDefaultsAsync()
    {
        var (ok, msg) = await Task.Run(() =>
        {
            var success = NvApiDrsService.RestoreGlobalDefaults(out var m);
            return (success, m);
        });
        StatusText = msg;
        if (ok) NvDrsSettings = await Task.Run(NvApiDrsService.ReadGlobalSettings);
    }

    public async Task RefreshDefenderAndStorageAsync()
    {
        if (Interlocked.Exchange(ref _defenderRefreshRunning, 1) == 1) return;
        try
        {
            // Detectar exclusiones y discos usa PowerShell. En partida, mejor no.
            var customGames = CustomGameSet();
            var session = await Task.Run(() =>
            {
                var game = ProcessProtection.IsGameSession(out var failed, customGames);
                return (Game: game, Failed: failed);
            });
            if (session.Game || session.Failed)
            {
                StatusText = session.Game
                    ? "Escaneo de Defender/almacenamiento pospuesto: hay un juego abierto."
                    : "Escaneo pospuesto: no se pudo verificar la protección de procesos.";
                return;
            }

            var folders = await Task.Run(DefenderAndStorageService.DetectGameFolders);
            // La lista se publica en cuanto está lista: GetStatus consulta discos y energía
            // y tarda más, así que la tarjeta no debe quedarse vacía mientras espera.
            GameFolders.Clear();
            foreach (var f in folders) GameFolders.Add(f);
            StorageDisplayStatus = await Task.Run(DefenderAndStorageService.GetStatus);
        }
        catch (Exception ex)
        {
            StatusText = L.Tr("No se pudo leer el estado de Defender y almacenamiento.");
            AppendLog(L.Tr("[DEFENDER] Error de escaneo: {0}", ex.Message), LogLevel.Error);
        }
        finally
        {
            Interlocked.Exchange(ref _defenderRefreshRunning, 0);
        }
    }

    public async Task ToggleDefenderExclusionAsync(GameLibraryFolder folder)
    {
        var target = !folder.IsExcludedInDefender;
        var (ok, msg) = await Task.Run(() =>
        {
            var success = DefenderAndStorageService.SetDefenderExclusion(folder.Path, target, out var m);
            return (success, m);
        });
        StatusText = msg;
        if (ok) await RefreshDefenderAndStorageAsync();
    }

    public async Task ToggleMpoAsync()
    {
        var target = !StorageDisplayStatus.IsMpoDisabled;
        var (ok, msg) = await Task.Run(() =>
        {
            var success = DefenderAndStorageService.SetMpoDisabled(target, out var m);
            return (success, m);
        });
        StatusText = msg;
        if (ok) StorageDisplayStatus = await Task.Run(DefenderAndStorageService.GetStatus);
    }

    public async Task ApplyCoreParkingAsync(int percent)
    {
        var (ok, msg) = await Task.Run(() =>
        {
            var success = DefenderAndStorageService.SetCoreParkingMinCoresPercent(percent, out var m);
            return (success, m);
        });
        StatusText = msg;
        if (ok) StorageDisplayStatus = await Task.Run(DefenderAndStorageService.GetStatus);
    }

    public async Task RestoreCoreParkingAsync()
    {
        var (ok, msg) = await Task.Run(() =>
        {
            var success = DefenderAndStorageService.RestoreCoreParking(out var m);
            return (success, m);
        });
        StatusText = msg;
        if (ok) StorageDisplayStatus = await Task.Run(DefenderAndStorageService.GetStatus);
    }

    public async Task RunAutopilotDiagnosticAsync()
    {
        // El diagnóstico lanza PowerShell/WMI. En partida se pospone.
        var customGames = CustomGameSet();
        var session = await Task.Run(() =>
        {
            var game = ProcessProtection.IsGameSession(out var failed, customGames);
            return (Game: game, Failed: failed);
        });
        if (session.Game || session.Failed)
        {
            StatusText = session.Game
                ? "Diagnóstico pospuesto: hay un juego abierto."
                : "Diagnóstico pospuesto: no se pudo verificar la protección de procesos.";
            return;
        }

        StatusText = "Ejecutando diagnóstico Autopilot del hardware...";
        var memList = await Task.Run(StandbyListService.GetMemoryListSnapshot);
        var dpc = await Task.Run(() => _latencyService.SampleDpc());
        var appliedCount = AllTweaks.Count(t => t.IsStateVerified && t.IsApplied && t.Category != TweakCategory.Debloat);
        var isLaptop = _gpuControl.IsLaptop;

        AutopilotReport = await Task.Run(() =>
            TelemetryAndBenchmarkService.RunAutopilotDiagnostic(System, CpuTopology, memList, dpc, isLaptop, appliedCount));
        StandbySnapshot = memList;
        CurrentDpc = dpc;
        StatusText = L.Tr("Diagnóstico Autopilot listo. Revisa el perfil recomendado y los hallazgos antes de aplicar.");
    }

    public (int PendingCount, string ProfileName) PreviewAutopilotProfile()
    {
        if (AutopilotReport is null) return (0, "");
        ApplyProfile(AutopilotReport.RecommendedKind);
        var pending = AllTweaks.Count(t => t.Category != TweakCategory.Debloat && t.IsSelected && t.CanApply);
        return (pending, AutopilotReport.RecommendedProfileName);
    }

    public async Task<(int Ok, int Fail)> ApplyAutopilotProfileAsync()
    {
        if (AutopilotReport is null)
            await RunAutopilotDiagnosticAsync();
        if (AutopilotReport is null) return (0, 0);

        ApplyProfile(AutopilotReport.RecommendedKind);
        int ok = 0, fail = 0;
        await RunBusyAsync(vm => (ok, fail) = vm.ApplySelected());
        await RunAutopilotDiagnosticAsync();
        return (ok, fail);
    }

    public async Task StartBenchmarkCaptureAsync(bool isAfter)
    {
        BenchmarkStatusText = isAfter
            ? "Capturando sesión «Después» durante 8 segundos..."
            : "Capturando sesión «Antes» durante 8 segundos...";
        var samples = new List<BottleneckSnapshot>();
        for (var i = 0; i < 8; i++)
        {
            var cpuPct = _systemCpuPercent;
            var sample = await Task.Run(() =>
            {
                var gpuLoad = ReadGpuLoad();
                var dpc = _latencyService.SampleDpc();
                var sb = StandbyListService.GetMemoryListSnapshot();
                return TelemetryAndBenchmarkService.CaptureBottleneckSample(cpuPct, gpuLoad, dpc, sb);
            });
            samples.Add(sample);
            await Task.Delay(1000);
        }
        var timer = await Task.Run(() => StandbyListService.MeasureSleepPrecision(20));
        var session = TelemetryAndBenchmarkService.BuildSession(isAfter ? "Después" : "Antes", samples, timer.SamplesMs);
        if (isAfter) BenchmarkAfter = session;
        else BenchmarkBefore = session;

        BenchmarkStatusText = L.Tr("Sesión «{0}» capturada ({1} muestras).", L.Tr(session.Label), session.SampleCount);
        StatusText = BenchmarkStatusText;
    }

    public void ApplyTopologyRuleToProcess(ProcessRow row, string preset)
    {
        var topo = CpuTopology;
        var mask = preset switch
        {
            "CCD0 (3D V-Cache)" => topo.Ccd0Mask,
            "CCD1 (Frecuencia)" => topo.Ccd1Mask > 0 ? topo.Ccd1Mask : topo.AllMask,
            "P-Cores" => topo.PCoresMask,
            "E-Cores" => topo.ECoresMask > 0 ? topo.ECoresMask : topo.AllMask,
            "Sin SMT/HT" => topo.NoSmtMask,
            _ => topo.AllMask
        };

        var ok = CpuTopologyService.ApplyMask(row.Id, mask, softCpuSet: true);
        var rule = new ProcessRule
        {
            ProcessName = row.Name,
            Enabled = true,
            Priority = row.Priority == "Normal" ? "" : row.Priority,
            AffinityMask = preset == "Todos" ? 0 : mask,
            AffinityPreset = preset,
            UseSoftCpuSet = true
        };
        var existing = ProcessRules.FirstOrDefault(r =>
            string.Equals(r.ProcessName, rule.ProcessName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            var idx = ProcessRules.IndexOf(existing);
            ProcessRules[idx] = rule;
        }
        else
        {
            ProcessRules.Add(rule);
        }
        Settings.ProcessRules = ProcessRules.ToList();
        SaveSettings(silent: true);
        SyncResidentServicesLoop();
        OnPropertyChanged(nameof(HasProcessRules));
        StatusText = ok
            ? L.Tr("Topología «{0}» aplicada y guardada para {1}.", preset, row.Name)
            : L.Tr("Regla «{0}» guardada para {1} (el proceso actual rechazó cambio directo).", preset, row.Name);
    }
}
