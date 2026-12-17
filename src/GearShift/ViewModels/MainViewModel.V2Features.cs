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
    private DateTime _lastStandbyPurgeUtc = DateTime.MinValue;
    private DateTime _lastStandbyCheckUtc = DateTime.MinValue;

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

    private string _standbyActionText = "Vigilante Standby en espera.";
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
        private set { _currentDpc = value; OnPropertyChanged(); OnPropertyChanged(nameof(DpcSummaryText)); }
    }
    public string DpcSummaryText =>
        L.Tr("DPC: {0:F2}% · ISR: {1:F2}% · {2:N0} DPC/s — {3}",
            CurrentDpc.DpcTimePercent, CurrentDpc.InterruptTimePercent, CurrentDpc.DpcsPerSec, L.Tr(CurrentDpc.HealthLabel));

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
            OnPropertyChanged(nameof(AutopilotScoreText));
            OnPropertyChanged(nameof(HasAutopilotReport));
            OnPropertyChanged(nameof(AutopilotRecommendationText));
        }
    }
    public string AutopilotScoreText => AutopilotReport is null ? "--" : $"{AutopilotReport.Score}/100";
    public bool HasAutopilotReport => AutopilotReport is not null;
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
            if (BenchmarkBefore is null && BenchmarkAfter is null)
                return L.Tr("Captura «Antes» y luego «Después» (8 s cada uno) con el sistema estable para medir cambios reales en DPC, Standby, RAM libre y precisión del temporizador.");
            if (BenchmarkBefore is not null && BenchmarkAfter is null)
                return L.Tr("Antes: DPC {0:F2}% (P99 {1:F2}%) · Timer {2:F2} ms (P99 {3:F2} ms) · Standby {4:N0} MB.",
                    BenchmarkBefore.AvgDpcPercent, BenchmarkBefore.P99DpcPercent, BenchmarkBefore.TimerWakeAvgMs,
                    BenchmarkBefore.TimerWakeP99Ms, BenchmarkBefore.AvgStandbyMb);
            if (BenchmarkBefore is null && BenchmarkAfter is not null)
                return L.Tr("Después: DPC {0:F2}% (P99 {1:F2}%) · Timer {2:F2} ms (P99 {3:F2} ms) · Standby {4:N0} MB.",
                    BenchmarkAfter.AvgDpcPercent, BenchmarkAfter.P99DpcPercent, BenchmarkAfter.TimerWakeAvgMs,
                    BenchmarkAfter.TimerWakeP99Ms, BenchmarkAfter.AvgStandbyMb);

            var dpcDelta = BenchmarkAfter!.AvgDpcPercent - BenchmarkBefore!.AvgDpcPercent;
            var timerDelta = BenchmarkAfter.TimerWakeAvgMs - BenchmarkBefore.TimerWakeAvgMs;
            var timerP99Delta = BenchmarkAfter.TimerWakeP99Ms - BenchmarkBefore.TimerWakeP99Ms;
            var sbDelta = BenchmarkAfter.AvgStandbyMb - BenchmarkBefore.AvgStandbyMb;
            return L.Tr("Delta real (Después vs Antes): DPC {0:+0.00;-0.00;0.00}% · Timer prom. {1:+0.00;-0.00;0.00} ms (P99 {2:+0.00;-0.00;0.00} ms) · Standby {3:+#,0;-#,0;0} MB",
                dpcDelta, timerDelta, timerP99Delta, sbDelta);
        }
    }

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

    public bool StandbyWatcherEnabled
    {
        get => Settings.StandbyWatcherEnabled;
        set
        {
            Settings.StandbyWatcherEnabled = value;
            if (EngineRunning)
                StandbyActionText = value
                    ? "Vigilante Standby activo en el motor en segundo plano."
                    : "Vigilante Standby en espera.";
            OnPropertyChanged();
            SaveSettings(silent: true);
            SyncResidentServicesLoop();
        }
    }

    public int StandbyPollSeconds
    {
        get => Settings.StandbyPollSeconds;
        set
        {
            Settings.StandbyPollSeconds = Math.Clamp(value, 2, 60);
            OnPropertyChanged();
            SaveSettings(silent: true);
            RestartResidentServicesLoopIfActive();
        }
    }

    public int StandbyThresholdMb
    {
        get => Settings.StandbyThresholdMb;
        set { Settings.StandbyThresholdMb = Math.Clamp(value, 256, 32768); OnPropertyChanged(); SaveSettings(silent: true); }
    }

    public int FreeRamThresholdMb
    {
        get => Settings.FreeRamThresholdMb;
        set { Settings.FreeRamThresholdMb = Math.Clamp(value, 512, 32768); OnPropertyChanged(); SaveSettings(silent: true); }
    }

    // Si el motor independiente está activo, él ejecuta RevLimiter y StandbyWatcher para
    // mantenerlos activos con la UI cerrada; el bucle local solo actúa si el motor está detenido.
    public void SyncResidentServicesLoop()
    {
        var shouldRunInUi = !EngineRunning && (Settings.RevLimiterEnabled || Settings.StandbyWatcherEnabled);
        lock (_residentLock)
        {
            if (!shouldRunInUi)
            {
                StopResidentServicesLoopLocked();
                if (EngineRunning) _revLimiterService.RestoreAll();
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

                if (Settings.StandbyWatcherEnabled
                    && (DateTime.UtcNow - _lastStandbyCheckUtc).TotalSeconds >= Math.Clamp(Settings.StandbyPollSeconds, 2, 60))
                {
                    _lastStandbyCheckUtc = DateTime.UtcNow;
                    var memList = StandbyListService.GetMemoryListSnapshot();
                    var cooldownSec = Math.Max(60, Settings.StandbyPollSeconds * 6);
                    if (memList.Supported
                        && memList.StandbyMb >= Settings.StandbyThresholdMb
                        && memList.FreeMb <= Settings.FreeRamThresholdMb
                        && (DateTime.UtcNow - _lastStandbyPurgeUtc).TotalSeconds >= cooldownSec)
                    {
                        // La purga pasa por MemoryService: respeta la protección de juegos y
                        // no toca working sets ni la caché de archivos. Nunca se usa la purga en bruto.
                        var purge = _memoryService.PurgeStandby(CustomGameSet());
                        if (purge.standbyPurged)
                        {
                            _lastStandbyPurgeUtc = DateTime.UtcNow;
                            var updated = StandbyListService.GetMemoryListSnapshot();
                            var msg = L.Tr("Vigilante Standby liberó {0:N0} MB ({1:HH:mm:ss}).", purge.recoveredMb, DateTime.Now);
                            RunOnUI(() =>
                            {
                                StandbySnapshot = updated;
                                StandbyActionText = msg;
                            });
                        }
                        else if (purge.gameDetected || purge.detectionFailed)
                        {
                            // Se aplica el mismo enfriamiento que a una purga real para no
                            // repetir la detección de procesos en cada tic.
                            _lastStandbyPurgeUtc = DateTime.UtcNow;
                            var reason = purge.gameDetected ? L.Tr("hay un juego abierto") : L.Tr("no se pudo verificar la protección");
                            RunOnUI(() => StandbyActionText = L.Tr("Vigilante Standby: purga omitida ({0}).", reason));
                        }
                        else
                        {
                            RunOnUI(() => StandbyActionText = "No se pudo purgar Standby. Ejecuta GearShift como administrador.");
                        }
                    }
                }

                if (Settings.RevLimiterEnabled)
                {
                    var customGames = Settings.CustomTurboExecutables.Count > 0
                        ? new HashSet<string>(Settings.CustomTurboExecutables, StringComparer.OrdinalIgnoreCase)
                        : null;
                    _revLimiterService.Tick(true, customGameExecutables: customGames);
                    RunOnUI(() => OnPropertyChanged(nameof(RevLimiterStatusText)));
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
        var gpuLoad = GpuStatus.IsAvailable ? (double?)GpuStatus.GpuLoadPercent : null;

        _ = Task.Run(() =>
        {
            try
            {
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
        StatusText = L.Tr("Diagnóstico completado: puntuación {0}.", AutopilotScoreText);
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
            var gpuLoad = GpuStatus.IsAvailable ? (double?)GpuStatus.GpuLoadPercent : null;
            var sample = await Task.Run(() =>
            {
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
        OnPropertyChanged(nameof(HasProcessRules));
        StatusText = ok
            ? L.Tr("Topología «{0}» aplicada y guardada para {1}.", preset, row.Name)
            : L.Tr("Regla «{0}» guardada para {1} (el proceso actual rechazó cambio directo).", preset, row.Name);
    }
}
