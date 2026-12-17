using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using GearShift.Models;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed class EngineService : IDisposable
{
    private readonly SettingsService _settings;
    private readonly MemoryService _memory;
    private readonly CleanerService _cleaner;
    private readonly ProcessManagerService _processes;

    // El motor es el único responsable de mantener las curvas cuando la interfaz está cerrada.
    // La UI puede escribir una vez al pulsar «Aplicar», pero la evaluación periódica vive aquí.
    private readonly GpuControlService _gpu = new();

    // Modo Turbo: mantiene el juego por delante del sistema (CPU, hilo, E/S y EcoQoS).
    private readonly TurboService _turbo = new();

    // Reglas por aplicación: prioridad y afinidad que el usuario guardó en el Centro de control.
    private readonly ProcessRulesService _rules = new();
    private readonly RevLimiterService _revLimiter = new();
    private readonly SystemInfoService _systemInfo = new();

    private Semaphore? _instanceGate;
    private Timer? _timer;
    private Timer? _gpuTimer;
    private Timer? _residentTimer;
    private DateTime _lastRam = DateTime.UtcNow;
    private DateTime _lastClean = DateTime.UtcNow;
    private DateTime _lastStandbyCheck = DateTime.MinValue;
    private DateTime _lastStandbyPurge = DateTime.MinValue;
    private int _ticking;
    private int _gpuTicking;
    private int _residentTicking;
    private bool _gpuStartupDone;
    private bool _gpuStartupDecisionMade;
    private bool _gpuStartupAllowed;
    private bool _gpuStartupSkippedLogged;
    private long _gpuSkippedFanToken;
    private bool _gpuFailureLogged;
    private bool _fanCurveActive;
    private bool _fanCurveSuspended;
    private long _fanCurveToken;
    private bool _vfCurveActive;
    private string _lastFanMessage = "";
    private string _lastRevLimiterStatus = "";
    private string _lastStandbyStatus = "";

    public bool IsRunning { get; private set; }

    public EngineService(SettingsService settings, MemoryService memory, CleanerService cleaner, ProcessManagerService processes)
    {
        _settings = settings;
        _memory = memory;
        _cleaner = cleaner;
        _processes = processes;
        _gpu.Log += (_, message) => EngineLog.Write(message);
    }

    public bool Start()
    {
        if (IsRunning) return true;

        // En modo portátil el motor residente no está disponible: no se registran
        // tareas programadas ni se mantiene un proceso en segundo plano.
        if (AppMode.IsPortable)
        {
            EngineLog.Write("Motor no disponible en modo portátil: no se ejecuta motor residente.");
            return false;
        }

        try
        {
            // Política de seguridad: en portátiles el control manual del ventilador queda bloqueado.
            _gpu.IsLaptop = _systemInfo.GetSnapshot().IsLaptop;

            _instanceGate = new Semaphore(1, 1, @"Local\GearShiftEngine", out _);
            if (!_instanceGate.WaitOne(0))
            {
                _instanceGate.Dispose();
                _instanceGate = null;
                return false;
            }

            _lastRam = DateTime.UtcNow;
            var startupSettings = _settings.Current;
            LocalizationService.SetLanguageCode(startupSettings.Language);
            _lastClean = startupSettings.LastCleanUtc?.ToUniversalTime() ?? DateTime.UtcNow;
            _timer = new Timer(_ => Tick(), null, 5000, 5000);
            // Las curvas de GPU se evalúan cada 3 s, aunque la interfaz esté cerrada.
            // El primer ciclo aplica la configuración guardada.
            _gpuTimer = new Timer(_ => GpuTick(), null, 1000, 3000);
            // RevLimiter y Vigilante Standby corren en el motor para seguir activos al cerrar la UI.
            _residentTimer = new Timer(_ => ResidentTick(), null, 2000, 2000);
            IsRunning = true;
            return true;
        }
        catch
        {
            try { _residentTimer?.Dispose(); } catch { }
            try { _gpuTimer?.Dispose(); } catch { }
            try { _timer?.Dispose(); } catch { }
            _residentTimer = null;
            _gpuTimer = null;
            _timer = null;
            ReleaseInstanceGate();
            IsRunning = false;
            return false;
        }
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            _settings.Reload();
            var settings = _settings.Current;
            LocalizationService.SetLanguageCode(settings.Language);

            // Turbo: el juego en ejecución mantiene prioridad de CPU, de hilo y de E/S, y sale
            // de la marca de bajo consumo. El motor lo reafirma cada ciclo y lo restaura al
            // detenerse. Sin juego detectado se mantiene el proceso en primer plano.
            try { _turbo.Apply(settings.TurboEnabled); } catch { }

            // Las reglas se aplican una sola vez por proceso: un cambio manual posterior
            // del usuario no se sobrescribe hasta que el programa vuelva a abrirse.
            try { _rules.Apply(settings, _processes, EngineLog.Write); } catch { }

            double? cpuLoad = settings.RamAutoEnabled || settings.CleanerAutoEnabled
                ? _processes.SampleSystemCpuUsage()
                : null;

            RunRamMaintenance(settings, cpuLoad);
            RunCleanerMaintenance(settings, cpuLoad);
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    /// <summary>Ejecuta un ciclo de RevLimiter y Vigilante Standby bajo demanda (pruebas e integración).</summary>
    public void RunResidentCycle() => ResidentTick();

    /// <summary>
    /// Ejecuta RevLimiter y Vigilante Standby desde el motor residente para que sigan
    /// activos cuando la ventana principal se cierra.
    /// </summary>
    internal void ResidentTick()
    {
        if (Interlocked.Exchange(ref _residentTicking, 1) == 1) return;
        try
        {
            _settings.Reload();
            var settings = _settings.Current;
            LocalizationService.SetLanguageCode(settings.Language);

            if (settings.RevLimiterEnabled)
            {
                var customGames = settings.CustomTurboExecutables.Count > 0
                    ? new HashSet<string>(settings.CustomTurboExecutables, StringComparer.OrdinalIgnoreCase)
                    : null;
                _revLimiter.Tick(true, customGameExecutables: customGames);
                PublishStatus(RevLimiterService.StatusPath, _revLimiter.LastActionSummary, ref _lastRevLimiterStatus);
            }
            else if (_revLimiter.ActiveThrottledCount > 0 || _lastRevLimiterStatus != L.Tr("RevLimiter desactivado."))
            {
                _revLimiter.Tick(false);
                PublishStatus(RevLimiterService.StatusPath, L.Tr("RevLimiter desactivado."), ref _lastRevLimiterStatus);
            }

            if (settings.StandbyWatcherEnabled)
            {
                var pollSec = Math.Clamp(settings.StandbyPollSeconds, 2, 60);
                var now = DateTime.UtcNow;
                if ((now - _lastStandbyCheck).TotalSeconds >= pollSec)
                {
                    _lastStandbyCheck = now;
                    var memList = StandbyListService.GetMemoryListSnapshot();
                    var standbyThreshold = Math.Clamp(settings.StandbyThresholdMb, 256, 32768);
                    var freeThreshold = Math.Clamp(settings.FreeRamThresholdMb, 512, 32768);
                    var cooldownSec = Math.Max(60, pollSec * 6);

                    if (memList.Supported
                        && memList.StandbyMb >= standbyThreshold
                        && memList.FreeMb <= freeThreshold
                        && (now - _lastStandbyPurge).TotalSeconds >= cooldownSec)
                    {
                        // Purga segura: respeta juegos/detección y vacía la lista Standby
                        // (incluidas las páginas de caché de archivos en espera) sin tocar
                        // los working sets de las apps. Nunca se usa la purga en bruto.
                        var purge = _memory.PurgeStandby(settings.CustomTurboExecutables.Count > 0
                            ? new HashSet<string>(settings.CustomTurboExecutables, StringComparer.OrdinalIgnoreCase)
                            : null);
                        if (purge.standbyPurged)
                        {
                            _lastStandbyPurge = now;
                            var msg = L.Tr("Vigilante Standby liberó {0:N0} MB ({1:HH:mm:ss}).", purge.recoveredMb, DateTime.Now);
                            EngineLog.Write("[STANDBY] " + msg);
                            PublishStatus(StandbyListService.StatusPath, msg, ref _lastStandbyStatus);
                        }
                        else if (purge.gameDetected || purge.detectionFailed)
                        {
                            // Mismo enfriamiento que una purga real: evita repetir la detección
                            // de procesos en cada tic mientras el juego sigue abierto.
                            _lastStandbyPurge = now;
                            var reason = purge.gameDetected ? L.Tr("hay un juego abierto") : L.Tr("no se pudo verificar la protección");
                            var msg = L.Tr("Vigilante Standby: purga omitida ({0}).", reason);
                            EngineLog.Write("[STANDBY] " + msg);
                            PublishStatus(StandbyListService.StatusPath, msg, ref _lastStandbyStatus);
                        }
                        else
                        {
                            PublishStatus(StandbyListService.StatusPath,
                                L.Tr("No se pudo purgar Standby (requiere permisos de administrador)."),
                                ref _lastStandbyStatus);
                        }
                    }
                    else if (string.IsNullOrEmpty(_lastStandbyStatus) || _lastStandbyStatus == L.Tr("Vigilante Standby en espera."))
                    {
                        PublishStatus(StandbyListService.StatusPath, L.Tr("Vigilante Standby activo en motor."), ref _lastStandbyStatus);
                    }
                }
            }
            else if (_lastStandbyStatus != L.Tr("Vigilante Standby en espera."))
            {
                PublishStatus(StandbyListService.StatusPath, L.Tr("Vigilante Standby en espera."), ref _lastStandbyStatus);
            }
        }
        catch (Exception ex)
        {
            EngineLog.Write("[RESIDENT] Error en ciclo residente: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _residentTicking, 0);
        }
    }

    private static void PublishStatus(string path, string text, ref string lastValue)
    {
        if (lastValue == text) return;
        lastValue = text;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            if (File.Exists(path))
                File.Replace(tmp, path, null, ignoreMetadataErrors: true);
            else
                File.Move(tmp, path);
        }
        catch { }
    }

    /// <summary>
    /// Limpieza automática de RAM. Espera a que el uso total de CPU baje del 82 %; si la
    /// carga no se puede medir, la limpieza se aplaza al siguiente ciclo. Solo actúa si la
    /// memoria disponible baja del umbral o el uso supera el porcentaje configurado.
    /// </summary>
    private void RunRamMaintenance(AppSettings settings, double? cpuLoad)
    {
        if (!settings.RamAutoEnabled) return;

        var interval = Math.Max(120, settings.RamIntervalSeconds);
        if ((DateTime.UtcNow - _lastRam).TotalSeconds < interval) return;
        if (cpuLoad is not < 82) return;

        var status = _memory.GetStatus();
        // Con más de 4 GB libres no hay presión: limpiar solo provoca recargas.
        if (status.AvailableMb > 4096) return;

        var lowAvailable = status.AvailableMb < Math.Max(512, settings.RamMinAvailableMb);
        var highUsage = status.UsedPercent >= Math.Clamp(settings.RamMaxUsedPercent, 70, 99);
        if ((!lowAvailable && !highUsage) || status.UsedPercent < 70) return;

        _lastRam = DateTime.UtcNow;
        try
        {
            // La limpieza automática no purga Standby ni caché de archivos; solo recorta
            // working sets grandes y sin ventana.
            var customGames = settings.CustomTurboExecutables.Count > 0
                ? new HashSet<string>(settings.CustomTurboExecutables, StringComparer.OrdinalIgnoreCase)
                : null;
            var (_, recoveredMb, trimmed, protectedCount, gameDetected, _, detectionFailed) =
                _memory.Clean(purgeStandby: false, customGameExecutables: customGames);
            if (gameDetected || detectionFailed)
            {
                EngineLog.Write(detectionFailed
                    ? "[RAM] Limpieza automática omitida: no se pudo verificar la protección de procesos."
                    : "[RAM] Limpieza automática omitida: hay un juego en ejecución.");
                return;
            }

            EngineLog.Write($"[RAM] Limpieza automática: {trimmed} procesos ajustados, {recoveredMb} MB recuperados"
                + (protectedCount > 0 ? $", {protectedCount} protegidos por juego" : "") + ".");
        }
        catch (Exception ex)
        {
            EngineLog.Write("[RAM] Error en la limpieza automática: " + ex.Message);
        }
    }

    /// <summary>
    /// Limpieza programada. Espera a que el uso total de CPU baje del 75 % y a que no haya
    /// juegos detectados; si la carga no se puede medir o la detección de procesos falla, la
    /// tarea no se ejecuta. La marca de última limpieza se guarda para que la interfaz la vea.
    /// </summary>
    private void RunCleanerMaintenance(AppSettings settings, double? cpuLoad)
    {
        if (!settings.CleanerAutoEnabled) return;

        var hours = Math.Max(1, settings.CleanerIntervalHours);
        if ((DateTime.UtcNow - _lastClean).TotalHours < hours) return;

        var customGames = settings.CustomTurboExecutables.Count > 0
            ? new HashSet<string>(settings.CustomTurboExecutables, StringComparer.OrdinalIgnoreCase)
            : null;

        if (cpuLoad is not < 75 || IsGameSession(customGames))
        {
            // Se reintenta en un minuto, no en cada ciclo del motor.
            _lastClean = DateTime.UtcNow.AddHours(-hours).AddMinutes(1);
            return;
        }

        try
        {
            var result = _cleaner.Clean(settings, customGames);
            if (result.Details.StartsWith("Limpieza omitida", StringComparison.Ordinal))
            {
                // Si el juego se abrió entre la comprobación y la limpieza, se reintenta en un minuto.
                _lastClean = DateTime.UtcNow.AddHours(-hours).AddMinutes(1);
                EngineLog.Write("[LIMPIADOR] Limpieza automática omitida: " + result.Details);
                return;
            }

            _lastClean = DateTime.UtcNow;
            _settings.UpdateLastCleanUtc(DateTime.UtcNow);
            EngineLog.Write($"[LIMPIADOR] Limpieza automática: {result.Items} elementos, {result.SizeText}.");
        }
        catch (Exception ex)
        {
            _lastClean = DateTime.UtcNow.AddHours(-hours).AddMinutes(1);
            EngineLog.Write("[LIMPIADOR] Error en la limpieza automática: " + ex.Message);
        }
    }

    /// <summary>
    /// true si hay un juego abierto o si la detección no es fiable. En ambos casos la
    /// limpieza programada no se ejecuta.
    /// </summary>
    private static bool IsGameSession(IReadOnlySet<string>? customGameExecutables = null)
    {
        var processes = Process.GetProcesses();
        try
        {
            var protection = ProcessProtection.Detect(processes, customGameExecutables);
            return protection.GameDetected || protection.DetectionFailed;
        }
        catch { return true; }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    // ---------- GPU: curvas persistentes con la interfaz cerrada ----------

    private void GpuTick()
    {
        if (Interlocked.Exchange(ref _gpuTicking, 1) == 1) return;
        try
        {
            _settings.Reload();
            var settings = _settings.Current;

            // La personalización de GPU al arrancar es opcional. La decisión se toma una vez
            // por proceso del motor: si está desactivada no se toca la GPU, salvo que el usuario
            // aplique manualmente una curva de ventilador desde la interfaz durante esta sesión.
            if (!_gpuStartupDecisionMade)
            {
                _gpuStartupDecisionMade = true;
                _gpuStartupAllowed = settings.GpuApplyOnStartup;
                _gpuSkippedFanToken = settings.GpuFanCurveToken;
            }
            if (!_gpuStartupAllowed)
            {
                if (settings.GpuFanCurveToken != _gpuSkippedFanToken)
                {
                    _gpuStartupAllowed = true;
                    _gpuStartupDone = true;
                    _fanCurveToken = settings.GpuFanCurveToken;
                    _fanCurveSuspended = false;
                    GpuRuntimeState.ClearFanCurveSuspension();
                    _gpu.ResumeCurve();
                }
                else
                {
                    if (!_gpuStartupSkippedLogged && (settings.GpuFanCurveEnabled || settings.GpuTuningApplied
                        || settings.GpuVfApplied || settings.GpuFanManualActive))
                    {
                        _gpuStartupSkippedLogged = true;
                        EngineLog.Write("[GPU] Personalización de GPU omitida al iniciar el motor: opción desactivada.");
                    }
                    return;
                }
            }

            // Sin curvas ni ajustes de GPU no hace falta cargar NVAPI cada 3 s.
            if (!settings.GpuFanCurveEnabled && !settings.GpuTuningApplied
                && !settings.GpuVfApplied && !settings.GpuFanManualActive)
                return;

            if (!_gpu.Initialize())
            {
                if (!_gpuFailureLogged)
                {
                    _gpuFailureLogged = true;
                    EngineLog.Write("[GPU] Sin control NVAPI: " + _gpu.Status);
                }
                return;
            }

            if (_gpuFailureLogged)
            {
                _gpuFailureLogged = false;
                EngineLog.Write("[GPU] NVAPI disponible: " + _gpu.Status);
            }

            if (_gpu.SelectedGpuIndex != settings.GpuSelectedIndex)
            {
                // Una selección distinta nunca debe redirigir una configuración activa.
                // La UI exige restaurar antes de cambiar; esta guarda cubre ediciones externas.
                if (_gpuStartupDone && (settings.GpuFanCurveEnabled || settings.GpuTuningApplied
                    || settings.GpuVfApplied || _fanCurveActive || _vfCurveActive || _gpu.IsFanManual))
                {
                    LogFanMessage("Cambio de GPU bloqueado mientras hay una configuración activa. Restaura antes de cambiar.");
                    return;
                }
                if (!_gpu.SelectGpu(settings.GpuSelectedIndex))
                {
                    LogFanMessage($"No se pudo seleccionar la GPU {settings.GpuSelectedIndex + 1}.");
                    return;
                }
                _gpuStartupDone = false;
                _fanCurveActive = false;
                _vfCurveActive = false;
            }

            if (!_gpuStartupDone)
            {
                _gpuStartupDone = true;
                _fanCurveToken = settings.GpuFanCurveToken;

                // Una curva detenida por temperatura crítica no vuelve a arrancar sola, ni
                // siquiera tras reiniciar Windows: solo el usuario puede reactivarla desde
                // la interfaz, lo que incrementa el token guardado.
                if (!settings.GpuFanCurveEnabled)
                {
                    GpuRuntimeState.ClearFanCurveSuspension();
                }
                else if (GpuRuntimeState.TryGetSuspendedToken(out var suspendedToken))
                {
                    if (suspendedToken != settings.GpuFanCurveToken)
                    {
                        GpuRuntimeState.ClearFanCurveSuspension();
                    }
                    else
                    {
                        _fanCurveSuspended = true;
                        _fanCurveActive = false;
                        EngineLog.Write("[GPU] La curva sigue detenida por seguridad térmica. Reactívala desde GearShift.");
                    }
                }

                ApplyStartupGpu(settings);
            }

            MaintainFanCurve(settings);
            MaintainVfCurve(settings);
        }
        catch (Exception ex)
        {
            EngineLog.Write("[GPU] Error en el ciclo de GPU del motor: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _gpuTicking, 0);
        }
    }

    private void ApplyStartupGpu(AppSettings settings)
    {
        // Solo se devuelve el ventilador al automático si la sesión anterior lo dejó fijado
        // por GearShift y el motor no llegó a liberarlo. Sin esa marca no se toca: así no se
        // pisan curvas de otras herramientas ni el control automático del driver.
        if (!settings.GpuFanCurveEnabled && settings.GpuFanManualActive)
        {
            var auto = _gpu.SetFanAuto();
            EngineLog.Write("[GPU] Arranque · ventilador: " + auto.Message);
            if (auto.Success)
            {
                settings.GpuFanManualActive = false;
                try { _settings.Save(); } catch { }
            }
        }

        if (settings.GpuTuningApplied)
        {
            var clocks = _gpu.SetClockSettings(new GpuClockSettings
            {
                CoreOffsetMhz = settings.GpuAppliedCoreOffsetMhz,
                MemoryOffsetMhz = settings.GpuAppliedMemoryOffsetMhz,
                VoltageOffsetMv = settings.GpuAppliedVoltageOffsetMv
            });
            EngineLog.Write("[GPU] Arranque · relojes y voltaje: " + clocks.Message);
        }

        // Solo se reaplica lo que el usuario confirmó con «Aplicar cambios».
        if (!settings.GpuVfEnabled || !settings.GpuVfApplied) return;

        // Los deltas son la instantánea confirmada de la curva.
        GpuControlResult? curve = null;
        if (settings.GpuVfDeltas.Count > 0)
            curve = _gpu.SetVfCurveDeltas(new Dictionary<int, int>(settings.GpuVfDeltas));
        else if (settings.GpuVfTargets.Count > 0)
            curve = _gpu.SetVfCurveTargets(new Dictionary<int, int>(settings.GpuVfTargets));
        else if (settings.GpuVfControlPoints.Count >= 2)
        {
            var current = _gpu.GetVfCurve();
            var targets = GpuVfCurveMath.BuildTargets(
                current,
                settings.GpuVfControlPoints,
                settings.GpuVfFrequencyOffsetMhz,
                settings.GpuVfManualEdited);
            if (targets.Count > 0) curve = _gpu.SetVfCurveTargets(targets);
        }

        if (curve is null)
        {
            EngineLog.Write("[GPU] Arranque · curva V/F: no hay datos suficientes para reaplicarla.");
            return;
        }

        _vfCurveActive = curve.Success;
        EngineLog.Write("[GPU] Arranque · curva V/F: " + curve.Message);
    }

    private void MaintainFanCurve(AppSettings settings)
    {
        var enabled = settings.GpuFanCurveEnabled && settings.GpuFanPoints.Count > 0;
        if (!enabled)
        {
            if (_fanCurveActive || _gpu.IsFanManual)
            {
                var auto = _gpu.SetFanAuto();
                EngineLog.Write("[GPU] Curva de ventilador desactivada: " + auto.Message);
                if (auto.Success && settings.GpuFanManualActive)
                {
                    settings.GpuFanManualActive = false;
                    try { _settings.Save(); } catch { }
                }
            }
            _fanCurveActive = false;
            _fanCurveSuspended = false;
            GpuRuntimeState.ClearFanCurveSuspension();
            return;
        }

        // Si el usuario volvió a activar la curva desde la UI, el token cambió.
        if (settings.GpuFanCurveToken != _fanCurveToken)
        {
            _fanCurveToken = settings.GpuFanCurveToken;
            _fanCurveSuspended = false;
            GpuRuntimeState.ClearFanCurveSuspension();
            _gpu.ResumeCurve();
            EngineLog.Write("[GPU] Curva reactivada manualmente desde la interfaz.");
        }

        // Tras una emergencia térmica la curva queda detenida hasta que el usuario la
        // reactive explícitamente; el motor no la reanuda sola.
        if (_fanCurveSuspended)
        {
            return;
        }

        if (_gpu.CurveSuspended)
        {
            _fanCurveSuspended = true;
            _fanCurveActive = false;
            GpuRuntimeState.MarkFanCurveSuspended(_fanCurveToken, "La curva se detuvo por temperatura crítica. Reactívala desde GearShift para reanudarla.");
            EngineLog.Write("[GPU] Curva detenida por seguridad térmica.");
            return;
        }

        var snapshot = _gpu.GetSnapshot();
        if (!snapshot.IsAvailable || snapshot.TemperatureC <= 0)
        {
            // No dejes indefinidamente el último nivel manual si desaparece la telemetría.
            var automatic = _gpu.IsFanManual
                ? _gpu.SetFanAuto()
                : GpuControlResult.Ok("Ventilador en modo automático.");
            LogFanMessage(automatic.Success
                ? "Sin temperatura; ventilador devuelto al modo automático. La curva se reintentará."
                : "Sin temperatura y sin confirmación del modo automático: " + automatic.Message);
            _fanCurveActive = false;
            return;
        }

        var result = _gpu.ApplyFanCurve(
            new GpuFanCurve
            {
                Enabled = true,
                MinimumFloor = settings.GpuFanMinimumFloor,
                Points = settings.GpuFanPoints
            },
            snapshot.TemperatureC);
        if (!result.Success)
        {
            if (_gpu.CurveSuspended)
            {
                _fanCurveSuspended = true;
                GpuRuntimeState.MarkFanCurveSuspended(_fanCurveToken, result.Message);
                EngineLog.Write("[GPU] Curva detenida por seguridad térmica: " + result.Message);
            }
            else
            {
                LogFanMessage(result.Message);
            }
            _fanCurveActive = false;
            return;
        }
        _fanCurveActive = true;
        _lastFanMessage = "";
        // El ventilador queda en control manual: el próximo arranque debe poder liberarlo
        // aunque el motor termine a la fuerza.
        if (!settings.GpuFanManualActive)
        {
            settings.GpuFanManualActive = true;
            try { _settings.Save(); } catch { }
        }
    }

    /// <summary>La curva se evalúa cada 3 s: un fallo repetido no debe llenar el registro.</summary>
    private void LogFanMessage(string message)
    {
        if (_lastFanMessage == message) return;
        _lastFanMessage = message;
        EngineLog.Write("[GPU] Curva de ventilador: " + message);
    }

    private void MaintainVfCurve(AppSettings settings)
    {
        // Editar los puntos o los sliders invalida GpuVfApplied (es un borrador), pero el
        // interruptor sigue en Manual: la GPU conserva la curva aplicada. Solo se restaura
        // al automático cuando el usuario apaga explícitamente el interruptor.
        if (settings.GpuVfEnabled || !_vfCurveActive) return;

        // El usuario desactivó la curva mientras el motor estaba activo.
        var restore = _gpu.RestoreVfCurve();
        EngineLog.Write("[GPU] Curva V/F desactivada: " + restore.Message);
        // Conserva el estado activo tras un fallo para reintentar y no perder el respaldo.
        if (restore.Success) _vfCurveActive = false;
    }

    public void Dispose()
    {
        var residentTimer = _residentTimer;
        _residentTimer = null;
        if (residentTimer is not null)
        {
            try
            {
                using var stopped = new ManualResetEvent(false);
                if (residentTimer.Dispose(stopped)) stopped.WaitOne(TimeSpan.FromSeconds(3));
            }
            catch { }
        }

        var gpuTimer = _gpuTimer;
        _gpuTimer = null;
        if (gpuTimer is not null)
        {
            try
            {
                using var stopped = new ManualResetEvent(false);
                if (gpuTimer.Dispose(stopped)) stopped.WaitOne(TimeSpan.FromSeconds(5));
            }
            catch { }
        }

        var timer = _timer;
        _timer = null;
        if (timer is not null)
        {
            try
            {
                using var stopped = new ManualResetEvent(false);
                if (timer.Dispose(stopped))
                    stopped.WaitOne(TimeSpan.FromSeconds(3));
            }
            catch { }
        }

        try { _revLimiter.Dispose(); } catch { }
        PublishStatus(RevLimiterService.StatusPath, L.Tr("RevLimiter detenido (motor detenido)."), ref _lastRevLimiterStatus);
        try { _processes.RestoreBoosted(); } catch { }
        // El Turbo devuelve al sistema las prioridades originales del juego.
        try { _turbo.Dispose(); } catch { }

        // Al detenerse el motor el ventilador vuelve al automático.
        try { _gpu.Dispose(); } catch { }

        IsRunning = false;
        ReleaseInstanceGate();
        EngineLog.Write("Motor liberado.");
    }

    private void ReleaseInstanceGate()
    {
        try
        {
            if (_instanceGate is not null)
            {
                _instanceGate.Release();
                _instanceGate.Dispose();
                _instanceGate = null;
            }
        }
        catch { }
    }
}
