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
    private readonly MemoryAutoOptimizer _memoryOptimizer;

    // El motor es el único responsable de mantener las curvas cuando la interfaz está cerrada.
    // La UI puede escribir una vez al pulsar «Aplicar», pero la evaluación periódica vive aquí.
    private readonly GpuControlService _gpu = new();

    // Modo Turbo: mantiene el juego por delante del sistema (CPU, hilo, E/S y EcoQoS).
    private readonly TurboService _turbo = new();

    // Reglas por aplicación: prioridad y afinidad que el usuario guardó en el Centro de control.
    private readonly ProcessRulesService _rules = new();

    // Sesiones de juego opcionales: afinidad CPU, temporizador, plan de energía y DRS NVIDIA.
    private readonly GameSessionService _gameSessions = new();

    // Guarda de memoria por sesión de juego: con un juego abierto suspende y recorta apps de
    // fondo no esenciales y las reanuda al terminar. Opt-in (desactivada por defecto).
    private readonly GameMemoryGuard _gameMemoryGuard = new();

    private readonly RevLimiterService _revLimiter = new();
    private readonly SystemInfoService _systemInfo = new();

    private Semaphore? _instanceGate;
    private Timer? _timer;
    private Timer? _gpuTimer;
    private Timer? _residentTimer;
    private DateTime _lastRam = DateTime.UtcNow;
    private DateTime _lastClean = DateTime.UtcNow;
    private int _ticking;
    private int _gpuTicking;
    private int _gpuStalledTicks;
    private int _residentTicking;
    private bool _gpuStartupDone;
    private bool _gpuStartupDecisionMade;
    private bool _gpuStartupAllowed;
    private bool _gpuStartupSkippedLogged;
    private long _gpuSkippedFanToken;
    private readonly GpuStartupGuard _gpuStartupGuard;
    private bool _gpuStartupSafetyChecked;
    private bool _gpuStartupSafeModeLogged;
    private GpuProfile? _gpuStartupProfile;
    private bool _gpuActiveProfileMarked;
    private volatile bool _stopping;
    private bool _gpuLastFaulted;
    private readonly GpuProfileValidationStore _gpuProfileValidation;
    private bool _gpuFailureLogged;
    private bool _fanCurveActive;
    private bool _fanCurveSuspended;
    private long _fanCurveToken;
    private bool _vfCurveActive;
    private string _lastFanMessage = "";
    private string _lastRevLimiterStatus = "";
    private string _lastMemoryStatus = "";

    public bool IsRunning { get; private set; }

    /// <summary>
    /// false cuando la interfaz arranca el motor en mitad de la sesión: el perfil de arranque
    /// solo se carga al iniciar Windows, para no pisar lo que el usuario acaba de aplicar.
    /// </summary>
    public bool LoadStartupProfile { get; init; } = true;

    // Identificador del marcador cuando se reaplica lo último confirmado y no un perfil con nombre.
    private const string LastAppliedProfileId = "ultima-configuracion";

    // Ciclos de 3 s seguidos sin terminar (30 s) para dar por colgado al controlador.
    private const int GpuStalledTickLimit = 10;

    public EngineService(SettingsService settings, MemoryService memory, CleanerService cleaner, ProcessManagerService processes)
    {
        _settings = settings;
        _memory = memory;
        _memoryOptimizer = new MemoryAutoOptimizer(memory);
        _cleaner = cleaner;
        _processes = processes;
        _gpu.Log += (_, message) => EngineLog.Write(message);
        // Marcador de arranque, contador de incidencias y modo seguro: estado duradero
        // compartido con la UI a través del directorio de datos de la aplicación.
        _gpuStartupGuard = new GpuStartupGuard(AppDataPaths.SharedDirectory);
        _gpuProfileValidation = new GpuProfileValidationStore(AppDataPaths.SharedDirectory);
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
            // RevLimiter y la optimización de memoria corren en el motor para seguir activos al cerrar la UI.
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

            RunMemoryOptimization(settings, cpuLoad);
            RunCleanerMaintenance(settings, cpuLoad);
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    /// <summary>Ejecuta un ciclo de RevLimiter bajo demanda (pruebas e integración).</summary>
    public void RunResidentCycle() => ResidentTick();

    /// <summary>
    /// Ejecuta el RevLimiter desde el motor residente para que siga activo cuando la
    /// ventana principal se cierra. La optimización de memoria se ejecuta en el ciclo principal.
    /// </summary>
    internal void ResidentTick()
    {
        if (Interlocked.Exchange(ref _residentTicking, 1) == 1) return;
        try
        {
            _settings.Reload();
            var settings = _settings.Current;
            LocalizationService.SetLanguageCode(settings.Language);

            try { _gameSessions.Apply(settings); } catch { }

            // La guarda solo escanea si está activa o queda estado pendiente de limpiar
            // (p. ej. suspensiones huérfanas de un cierre inesperado).
            if (settings.GameMemoryGuardEnabled || File.Exists(GameMemoryGuard.StatePath))
            {
                var guardGames = settings.CustomTurboExecutables.Count > 0
                    ? new HashSet<string>(settings.CustomTurboExecutables, StringComparer.OrdinalIgnoreCase)
                    : null;
                try { _gameMemoryGuard.Tick(settings, guardGames); } catch { }
            }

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
    /// Optimización automática de memoria: recorta working sets y purga Standby en una sola
    /// pasada cuando hay presión y la CPU está por debajo del 85 %. Con un juego abierto
    /// protege el juego y sus hijos, recorta solo procesos secundarios ocultos y conserva
    /// Standby. Sustituye a las dos automatizaciones anteriores.
    /// </summary>
    private void RunMemoryOptimization(AppSettings settings, double? cpuLoad)
    {
        if (!settings.RamAutoEnabled)
        {
            PublishStatus(StandbyListService.StatusPath, L.Tr("Optimización de memoria en espera."), ref _lastMemoryStatus);
            return;
        }

        var waiting = L.Tr("Optimización de memoria en espera.");
        if (string.IsNullOrEmpty(_lastMemoryStatus) || _lastMemoryStatus == waiting)
            PublishStatus(StandbyListService.StatusPath, L.Tr("Optimización de memoria activa en el motor."), ref _lastMemoryStatus);

        try
        {
            var customGames = settings.CustomTurboExecutables.Count > 0
                ? new HashSet<string>(settings.CustomTurboExecutables, StringComparer.OrdinalIgnoreCase)
                : null;
            var result = _memoryOptimizer.TryRun(settings, DateTime.UtcNow, cpuLoad, customGames);
            if (result is null) return;

            if (result.DetectionFailed)
            {
                EngineLog.Write("[RAM] Optimización automática omitida: no se pudo verificar la protección de procesos.");
                PublishStatus(StandbyListService.StatusPath,
                    L.Tr("Optimización de memoria omitida (no se pudo verificar la protección)."), ref _lastMemoryStatus);
                return;
            }

            var standbyText = result.StandbyPurged ? L.Tr("Standby purgada") : L.Tr("Standby conservada");
            var msg = result.GameDetected
                ? L.Tr("Juego protegido · {0} MB liberados ({1} procesos ajustados; {2}).",
                    result.RecoveredMb, result.TrimmedProcesses, standbyText)
                : L.Tr("Optimización de memoria: {0} MB liberados ({1}; {2} procesos ajustados).",
                    result.RecoveredMb, standbyText, result.TrimmedProcesses);
            EngineLog.Write(result.GameDetected
                ? $"[RAM] Optimización automática con juego protegido: {result.TrimmedProcesses} procesos secundarios ajustados, {result.RecoveredMb} MB recuperados ({standbyText})."
                : $"[RAM] Optimización automática: {result.TrimmedProcesses} procesos ajustados, {result.RecoveredMb} MB recuperados ({standbyText}).");
            PublishStatus(StandbyListService.StatusPath, msg, ref _lastMemoryStatus);
        }
        catch (Exception ex)
        {
            EngineLog.Write("[RAM] Error en la optimización automática: " + ex.Message);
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
        if (_stopping) return;
        if (Interlocked.Exchange(ref _gpuTicking, 1) == 1)
        {
            // Una llamada NVAPI que no vuelve es la señal de un controlador bloqueado o reiniciado.
            if (Interlocked.Increment(ref _gpuStalledTicks) == GpuStalledTickLimit)
                RecordGpuIncident("El controlador de NVIDIA no respondió.");
            return;
        }
        Interlocked.Exchange(ref _gpuStalledTicks, 0);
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
                // Se elige aquí: cambiar el perfil de arranque durante la sesión no lo aplica.
                if (_gpuStartupAllowed && LoadStartupProfile)
                    _gpuStartupProfile = settings.GpuProfiles
                        .FirstOrDefault(p => p.Id == settings.GpuStartupProfileId);
            }

            // ----- Seguridad de arranque de GPU -----
            // El modo seguro se vuelve a comprobar en cada tic: un bypass manual de esta
            // sesión debe poder activarse desde la interfaz sin reiniciar el motor.
            if (_gpuStartupGuard.IsSafeMode)
            {
                if (!_gpuStartupSafeModeLogged)
                {
                    _gpuStartupSafeModeLogged = true;
                    EngineLog.Write("[GPU] Modo seguro detectado: se omiten las escrituras de GPU al arrancar.");
                }
                return;
            }
            _gpuStartupSafeModeLogged = false;

            if (!_gpuStartupSafetyChecked)
            {
                _gpuStartupSafetyChecked = true;

                if (_gpuStartupGuard.RecordUnexpectedShutdown())
                {
                    _gpuProfileValidation.CancelPending();
                    EngineLog.Write("[GPU] Incidencia: el equipo se reinició de forma inesperada con un perfil de GPU activo.");
                }

                // Marcador pendiente: el arranque anterior no completó la ventana de
                // estabilidad (fallo del motor o apagado inesperado). No se aplica nada;
                // se desactiva el arranque automático y se avisa. El perfil se conserva
                // para editarlo desde la interfaz.
                if (_gpuStartupGuard.IsBlocked)
                {
                    _gpuStartupGuard.TryReadMarker(out var marker);
                    _gpuProfileValidation.CancelPending();
                    DisableGpuStartup(settings, "la aplicación previa del perfil \"" +
                        (marker?.ProfileId ?? "(desconocido)") + "\" no completó la ventana de estabilidad (120 s).");
                    return;
                }
            }

            // Un servicio marcado como averiado ya no inicializa: se comprueba antes de Initialize().
            if (_gpu.IsFaulted && !_gpuLastFaulted) RecordGpuIncident(_gpu.FaultMessage);
            _gpuLastFaulted = _gpu.IsFaulted;

            if (_gpuStartupGuard.StartupDisabledByIncidents && settings.GpuApplyOnStartup)
                DisableGpuStartup(settings, "dos incidencias con un perfil activo.");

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
                    // Nadie mantiene ya la curva: el ventilador no puede quedarse fijo en el último nivel.
                    ReleaseLeftoverFan(settings);
                    // El usuario puede aplicar y validar un perfil aunque el arranque esté apagado.
                    _gpuProfileValidation.PromoteIfStable();
                    return;
                }
            }

            // Sin curvas ni ajustes de GPU no hace falta cargar NVAPI cada 3 s.
            if (_gpuStartupProfile is null && !settings.GpuFanCurveEnabled && !settings.GpuTuningApplied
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
                _fanCurveActive = false;
                _vfCurveActive = false;
            }

            GpuProfile? startupProfile = null;
            var startupApplied = false;
            if (!_gpuStartupDone)
            {
                if (!PrepareGpuStartup(settings, out startupProfile)) return;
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

                // Si el usuario apagó la opción, no se reaplica nada: lo que siga activo lo
                // escribió él mismo desde la interfaz.
                if (settings.GpuApplyOnStartup)
                {
                    startupApplied = ApplyStartupGpu(settings, fromProfile: startupProfile is not null);
                    // Con los relojes rechazados y sin curva V/F no hay nada que pueda bloquear el equipo.
                    if (!startupApplied && !_vfCurveActive) ClearSafetyRecords();
                }
            }

            MaintainFanCurve(settings);
            MaintainVfCurve(settings);
            // Solo se valida un perfil que el controlador aceptó por completo.
            if (startupProfile is not null && startupApplied
                && (!settings.GpuFanCurveEnabled || _fanCurveActive))
                StartProfileValidation(settings, startupProfile.Id,
                    settings.GpuStartupGpuId ?? "", settings.GpuStartupDriverVersion ?? "");
            // Si la aplicación ya superó la ventana de estabilidad, la validación
            // pendiente se promueve; así el perfil queda listo para el siguiente arranque.
            _gpuProfileValidation.PromoteIfStable();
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

    /// <summary>Anota una incidencia del controlador y descarta la validación en curso.</summary>
    private void RecordGpuIncident(string message)
    {
        _gpuStartupGuard.RecordIncident();
        _gpuProfileValidation.CancelPending();
        EngineLog.Write("[GPU] Incidencia de controlador detectada: " + message);
    }

    /// <summary>Apaga «aplicar al arranque» y, si aún no se aplicó nada, deja la GPU de fábrica.</summary>
    private void DisableGpuStartup(AppSettings settings, string reason)
    {
        settings.GpuApplyOnStartup = false;
        settings.GpuStartupProfileId = null;
        settings.GpuStartupGpuId = null;
        settings.GpuStartupDriverVersion = null;
        try { _settings.Save(); } catch { }
        EngineLog.Write("[GPU] Arranque automático de GPU desactivado: " + reason);
        if (!_gpuStartupDone) SkipGpuStartup(settings);
    }

    /// <summary>El motor no toca la GPU hasta que el usuario aplique algo desde la interfaz.</summary>
    private void SkipGpuStartup(AppSettings settings)
    {
        _gpuStartupProfile = null;
        _gpuStartupAllowed = false;
        _gpuSkippedFanToken = settings.GpuFanCurveToken;
    }

    /// <summary>
    /// Devuelve al automático un ventilador que GearShift dejó en manual. Si el motor se cerró a
    /// la fuerza sin reiniciar Windows, seguiría fijo en el último nivel aunque la GPU se caliente.
    /// </summary>
    private void ReleaseLeftoverFan(AppSettings settings)
    {
        if (!settings.GpuFanManualActive || !_gpu.Initialize()) return;
        if (_gpu.SelectedGpuIndex != settings.GpuSelectedIndex && !_gpu.SelectGpu(settings.GpuSelectedIndex)) return;

        var auto = _gpu.SetFanAuto();
        LogFanMessage(auto.Message);
        if (!auto.Success) return; // se reintenta en el siguiente ciclo
        settings.GpuFanManualActive = false;
        try { _settings.Save(); } catch { }
    }

    /// <summary>
    /// Escribe el marcador de "aplicando en curso" antes de tocar la GPU y carga el perfil de
    /// arranque. La ventana de estabilidad (120 s) limpia el marcador; si el equipo se bloquea
    /// antes, persiste y el siguiente arranque no aplica nada. Devuelve false si no se debe aplicar.
    /// </summary>
    private bool PrepareGpuStartup(AppSettings settings, out GpuProfile? profile)
    {
        profile = null;
        if (!settings.GpuApplyOnStartup) return true;

        var snap = _gpu.GetSnapshot();
        profile = _gpuStartupProfile;
        _gpuStartupProfile = null;

        // Revalida si cambió la GPU o el controlador: el perfil de arranque no se aplica a
        // ciegas sobre un hardware distinto. Un dato vacío (aún sin guardar o que Windows no
        // pudo leer) no se considera un cambio.
        static bool Changed(string? saved, string current) => !string.IsNullOrEmpty(saved)
            && !string.IsNullOrEmpty(current) && !string.Equals(saved, current, StringComparison.Ordinal);
        if (profile is not null && (Changed(settings.GpuStartupGpuId, snap.Name)
            || Changed(settings.GpuStartupDriverVersion, snap.DriverVersion)))
        {
            DisableGpuStartup(settings, "cambió la GPU o el controlador; revalide el perfil.");
            return false;
        }

        // Solo relojes, voltaje y curva V/F pueden volver inestable el equipo; con el ventilador
        // solo, un apagón no debe contar como incidencia ni bloquear el siguiente arranque.
        var risky = (settings.GpuVfEnabled && settings.GpuVfApplied) || (profile is null
            ? settings.GpuTuningApplied
            : profile.CoreOffsetMhz != 0 || profile.MemoryOffsetMhz != 0 || profile.VoltageOffsetMv != 0);

        // El motor se está cerrando: un marcador escrito ahora parecería un bloqueo.
        if (_stopping) return false;
        if (risky && !_gpuStartupGuard.BeginApply(profile?.Id ?? LastAppliedProfileId, snap.Name, snap.DriverVersion))
        {
            EngineLog.Write("[GPU] Arranque automático omitido: no se pudo escribir el marcador de seguridad. " + _gpuStartupGuard.LastError);
            SkipGpuStartup(settings);
            return false;
        }

        if (profile is not null)
        {
            CopyProfileToSettings(profile, settings);
            settings.GpuStartupGpuId = snap.Name;
            settings.GpuStartupDriverVersion = snap.DriverVersion;
            try { _settings.Save(); } catch { }
        }

        if (risky)
            _gpuActiveProfileMarked = _gpuStartupGuard.MarkProfileActive(
                profile?.Id ?? LastAppliedProfileId, snap.Name, snap.DriverVersion);
        return true;
    }

    /// <summary>El perfil de arranque pasa a ser la configuración confirmada. No incluye curva V/F.</summary>
    private void CopyProfileToSettings(GpuProfile profile, AppSettings settings)
    {
        settings.GpuFanCurveEnabled = profile.FanCurveEnabled && profile.FanPoints.Count >= 2 && !_gpu.IsLaptop;
        if (settings.GpuFanCurveEnabled)
            settings.GpuFanPoints = profile.FanPoints
                .Select(p => new GpuFanPoint(p.TemperatureC, p.FanPercent)).ToList();
        settings.GpuCoreOffsetMhz = settings.GpuAppliedCoreOffsetMhz = profile.CoreOffsetMhz;
        settings.GpuMemoryOffsetMhz = settings.GpuAppliedMemoryOffsetMhz = profile.MemoryOffsetMhz;
        settings.GpuVoltageOffsetMv = settings.GpuAppliedVoltageOffsetMv = profile.VoltageOffsetMv;
        settings.GpuTuningApplied = profile.CoreOffsetMhz != 0 || profile.MemoryOffsetMhz != 0
            || profile.VoltageOffsetMv != 0;
    }

    /// <summary>
    /// Cierre ordenado (parada del motor o fin de sesión de Windows): no es un bloqueo, así que
    /// se retiran el perfil activo y el marcador. Tras una incidencia el marcador se conserva.
    /// </summary>
    public void MarkCleanStop()
    {
        _stopping = true;
        ClearSafetyRecords();
    }

    private void ClearSafetyRecords()
    {
        if (_gpuActiveProfileMarked) _gpuStartupGuard.ClearActiveProfile();
        _gpuActiveProfileMarked = false;
        if (_gpuStartupGuard.StabilityWindowActive) _gpuStartupGuard.ClearMarker();
    }

    /// <summary>Registra la validación pendiente de un perfil al aplicarse en el motor.</summary>
    private void StartProfileValidation(AppSettings settings, string profileId, string gpuId, string driverVersion)
    {
        var profile = settings.GpuProfiles.FirstOrDefault(p => p.Id == profileId);
        _gpuProfileValidation.StartValidation(
            profileId, gpuId, driverVersion, profile?.ComputeFingerprint() ?? "");
    }

    /// <summary>
    /// Reaplica la configuración guardada. Devuelve false si el controlador rechazó los relojes;
    /// si los recortó, guarda los que quedaron activos.
    /// </summary>
    private bool ApplyStartupGpu(AppSettings settings, bool fromProfile)
    {
        var clocksApplied = true;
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
            clocksApplied = clocks.Success;
            if (clocks.Success)
            {
                var core = clocks.CoreOffsetAppliedMhz ?? settings.GpuAppliedCoreOffsetMhz;
                var memory = clocks.MemoryOffsetAppliedMhz ?? settings.GpuAppliedMemoryOffsetMhz;
                var voltage = clocks.VoltageOffsetAppliedMv ?? settings.GpuAppliedVoltageOffsetMv;
                if ((core, memory, voltage) != (settings.GpuAppliedCoreOffsetMhz,
                    settings.GpuAppliedMemoryOffsetMhz, settings.GpuAppliedVoltageOffsetMv))
                {
                    settings.GpuAppliedCoreOffsetMhz = core;
                    settings.GpuAppliedMemoryOffsetMhz = memory;
                    settings.GpuAppliedVoltageOffsetMv = voltage;
                    try { _settings.Save(); } catch { }
                }
            }
            else if (fromProfile)
            {
                // El perfil no llegó a la GPU: no puede constar como aplicado.
                settings.GpuTuningApplied = false;
                try { _settings.Save(); } catch { }
            }
        }

        // Solo se reaplica lo que el usuario confirmó con «Aplicar cambios».
        if (!settings.GpuVfEnabled || !settings.GpuVfApplied) return clocksApplied;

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
                settings.GpuVfMaxVoltageMv);
            if (targets.Count > 0) curve = _gpu.SetVfCurveTargets(targets);
        }

        if (curve is null)
        {
            EngineLog.Write("[GPU] Arranque · curva V/F: no hay datos suficientes para reaplicarla.");
            return clocksApplied;
        }

        _vfCurveActive = curve.Success;
        EngineLog.Write("[GPU] Arranque · curva V/F: " + curve.Message);
        return clocksApplied;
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
        // Lo primero: Windows puede terminar el proceso antes de que acabe el resto del cierre.
        try { MarkCleanStop(); } catch { }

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
        // Un ciclo que ya estaba en marcha pudo escribir el marcador después de la primera limpieza.
        try { ClearSafetyRecords(); } catch { }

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
        PublishStatus(StandbyListService.StatusPath, L.Tr("Optimización de memoria en espera."), ref _lastMemoryStatus);
        try { _processes.RestoreBoosted(); } catch { }
        // El Turbo devuelve al sistema las prioridades originales del juego.
        try { _turbo.Dispose(); } catch { }
        // Restaura afinidad, temporizador, plan de energía y perfiles DRS de juego.
        try { _gameSessions.Dispose(); } catch { }
        // La guarda de memoria reanuda las apps de fondo que haya suspendido.
        try { _gameMemoryGuard.RestoreAll(); } catch { }

        try { _gpuStartupGuard.Dispose(); } catch { }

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
