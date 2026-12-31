using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using GearShift.Models;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

// Control de GPU NVIDIA usando solo NVAPI oficial (nvapi64.dll en tiempo de ejecución).
// Si el driver no soporta alguna escritura, devuelve error y sigue con telemetría de solo lectura.
//
// Compatibilidad por generación (referencia oficial: https://docs.nvidia.com/nvapi/):
//   · Maxwell (GTX 900) y Pascal (GTX 1000): la interfaz clásica de enfriadores
//     (NvAPI_GPU_GetCoolerSettings / NvAPI_GPU_SetCoolerLevels con NVAPI_COOLER_TARGET_ALL = 7)
//     es la disponible; NvAPI_GPU_GetCurrentVoltage y la API privada de rieles de voltaje
//     pueden no existir en estas generaciones.
//   · Turing y posteriores (serie GTX 16, RTX 20 en adelante): NvAPI_GPU_SetCoolerLevels
//     devuelve NVAPI_NOT_SUPPORTED y el control del ventilador pasa por
//     NvAPI_GPU_ClientFanCoolers_*.
//   · NvAPI_GPU_GetPstates20 / NvAPI_GPU_SetPstates20 aplican los desplazamientos de núcleo
//     y memoria en todas las generaciones que los exponen; si el controlador los rechaza se
//     informa el error y no queda ningún cambio a medias.
// Ninguna función se fuerza: cada escritura se verifica leyendo el estado de vuelta y se
// revierte si el controlador no la aplica. Las respuestas NVAPI_NOT_SUPPORTED se tratan como
// «no disponible en esta GPU», no como fallos.
public sealed class GpuControlService : IDisposable
{
    private const uint ClockDomainGraphics = 0;
    private const uint ClockDomainMemory = 4;
    private const uint ClockDomainMemoryLegacy = 1;
    private const uint VoltageDomainCore = 0;
    private const uint CoolerPolicyManual = 1;
    private const uint CoolerPolicyAuto = 0;
    private const uint FanControlManual = 1;
    private const uint FanControlAuto = 0;
    // Mínimo seguro por defecto. Se reduce a 0 solo si NVAPI informa de que el controlador
    // permite nivel 0 (ventilador parado en reposo) o se observa RPM 0 en reposo.
    private const int DefaultMinFanPercent = 30;
    // Única fuente de verdad: FanCurvePolicy. La gráfica dibuja exactamente esta política
    // (EffectiveCurve) para que lo mostrado sea lo que el controlador aplica.
    private const int ThermalThrottleC = FanCurvePolicy.ThermalThrottleC;
    private const int ThermalEmergencyC = FanCurvePolicy.ThermalEmergencyC;
    private const int VoltageToleranceUv = 1000;
    // Número máximo de escalones V/F que expone el controlador (índices 0..254).
    private const int VfPointCount = 255;

    // Rangos del modo avanzado. El controlador sigue imponiendo sus propios límites y toda
    // escritura se verifica, pero la interfaz ya no se queda en los antiguos valores conservadores.
    private const int CoreOffsetMinMhz = -300;
    private const int CoreOffsetMaxMhz = 300;
    private const int MemoryOffsetMinMhz = -1000;
    private const int MemoryOffsetMaxMhz = 1500;
    private const int VoltageOffsetMinMv = -200;
    private const int VoltageOffsetMaxMv = 100;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _sync = new();

    private IntPtr _gpu;
    private string _gpuName = "";
    private bool _initialized;
    private bool _disposed;
    private uint _fanCoolerId;

    // Capacidad de control del ventilador de la GPU seleccionada, sondeada una vez al
    // seleccionar el adaptador. Maxwell (GTX 900) y Pascal (GTX 1000) solo exponen la
    // interfaz clásica; Turing y posteriores (RTX y serie GTX 16) rechazan SetCoolerLevels
    // y exigen ClientFanCoolers. Sondear evita llamar cada ciclo de telemetría a una
    // interfaz que el controlador no expone.
    private bool _fanCapabilityProbed;
    private bool _supportsClientFanApi;
    private bool _supportsClassicFanApi;

    // Máscara de rieles de voltaje (API privada) en caché: en algunas generaciones el
    // controlador no la expone y cada llamada fallaría.
    private bool _voltageRailProbed;
    private uint _voltageRailMask;
    private int _lastFanLevel = -1;
    private DateTime _lastFanWriteUtc = DateTime.MinValue;
    private int _lastCurveTemperatureC = int.MinValue;
    private int _minFanPercent = DefaultMinFanPercent;
    private bool _fanManualActive;
    private bool _curveSuspended;
    private string _lastStatus = "NVAPI sin inicializar.";
    private bool _faulted;
    private string _faultMessage = "";

    // Todas las GPU NVIDIA físicas detectadas; _gpu siempre apunta a la seleccionada.
    private readonly List<(IntPtr Handle, string Name)> _gpus = new();
    private int _selectedGpuIndex;

    // En portátiles el control manual del ventilador queda bloqueado por política de seguridad:
    // la refrigeración pertenece al sistema térmico OEM compartido CPU/GPU.
    private bool _isLaptop;

    // NVAPI no ofrece cancelación: si el controlador no responde, el hilo queda atrapado
    // dentro de la llamada nativa. Como máximo se espera este tiempo a la sección crítica y
    // luego se desactivan nuevas escrituras para no acumular hilos colgados. Debe superar lo que
    // la interfaz concede a una escritura lenta (6 s), o una espera normal parecería un bloqueo.
    private const int GpuLockTimeoutMs = 7000;

    /// <summary>Cada adaptador conserva su propia línea base; no se sobrescriben entre GPU.</summary>
    private string BackupFileName => $"gpu-backup-{_selectedGpuIndex}.json";
    private string BackupPath => Path.Combine(AppDataPaths.SharedDirectory, BackupFileName);

    /// <summary>
    /// Usa el respaldo del adaptador y admite el archivo único de versiones anteriores.
    /// LoadBackup valida el nombre antes de permitir una restauración heredada.
    /// </summary>
    private string EffectiveBackupPath
    {
        get
        {
            var current = AppDataPaths.ResolveSharedFile(BackupFileName);
            if (File.Exists(current)) return current;
            var legacy = AppDataPaths.ResolveSharedFile("gpu-backup.json");
            return File.Exists(legacy) ? legacy : current;
        }
    }

    /// <summary>Evento para reflejar incidencias en el registro de la aplicación.</summary>
    public event Action<GpuLogLevel, string>? Log;

    public bool IsAvailable => _gpu != IntPtr.Zero;
    public string GpuName => _gpuName;
    public string Status => LocalizationService.Tr(_lastStatus);
    public bool IsFanManual => _fanManualActive;
    public bool CurveSuspended => _curveSuspended;
    public bool IsFaulted => _faulted;
    public string FaultMessage => LocalizationService.Tr(_faultMessage);

    private string _vfCurveReadStatus = "Sin lectura.";
    /// <summary>Detalle de la última lectura de la curva V/F para diagnóstico de compatibilidad.</summary>
    public string VfCurveReadStatus
    {
        get => LocalizationService.Tr(_vfCurveReadStatus);
        private set => _vfCurveReadStatus = value;
    }

    /// <summary>Indica si el adaptador seleccionado tiene una línea base válida para restaurar.</summary>
    public bool HasRestoreData()
    {
        if (!Initialize() || !TryEnter()) return false;
        try { return LoadBackup() is not null; }
        finally { Exit(); }
    }

    /// <summary>
    /// El motor es quien mantiene la curva cuando la ventana se cierra. La UI solo
    /// devuelve el ventilador al automático aquí si no hay motor activo (respaldo).
    /// </summary>
    public bool KeepFanOnDispose { get; set; }

    /// <summary>Marca el sistema como portátil. Cuando está activo, el control manual del
    /// ventilador queda bloqueado: la refrigeración pertenece al sistema térmico OEM compartido.</summary>
    public bool IsLaptop
    {
        get => _isLaptop;
        set
        {
            if (_isLaptop == value) return;
            _isLaptop = value;
            // Si el ventilador estaba en modo manual, devolverlo al automático al bloquearlo.
            if (value && _fanManualActive)
            {
                try { SetFanAuto(); } catch { }
            }
        }
    }

    /// <summary>Indica si alguna operación llegó a activar el control manual del ventilador.</summary>
    public bool FanControlTouched { get; private set; }

    /// <summary>Total de GPU NVIDIA físicas detectadas.</summary>
    public int GpuCount => _gpus.Count;

    /// <summary>Índice de la GPU actualmente seleccionada para control.</summary>
    public int SelectedGpuIndex
    {
        get => _selectedGpuIndex;
        private set => _selectedGpuIndex = value;
    }

    /// <summary>Nombres de todas las GPU NVIDIA detectadas.</summary>
    public IReadOnlyList<string> GpuNames => _gpus.Select(g => g.Name).ToList();

    /// <summary>
    /// Solo la carga de la GPU, sin temperatura, relojes ni ventilador. No espera: devuelve null si
    /// NVAPI no está lista, si hay otra operación en curso o si el controlador no informa la carga.
    /// </summary>
    public double? TryReadLoadPercent()
    {
        if (_faulted || _disposed || _gpu == IntPtr.Zero || !Monitor.TryEnter(_sync)) return null;
        try { return NvApi.GetGpuUtilization(_gpu, out var percent) == NvApi.Ok ? percent : null; }
        finally { Monitor.Exit(_sync); }
    }

    /// <summary>Nombre de la GPU seleccionada.</summary>
    public string SelectedGpuName => _gpuName;

    /// <summary>El control manual del ventilador está disponible para la GPU seleccionada.</summary>
    public bool SupportsManualFanControl => !_isLaptop && _gpu != IntPtr.Zero;

    /// <summary>Marca el servicio como no disponible cuando una operación excede su plazo.</summary>
    public void MarkFaulted(string message)
    {
        _faulted = true;
        _faultMessage = message;
        RaiseLog(GpuLogLevel.Error, L.Tr("[GPU] {0}", message));
    }

    /// <summary>Permite reanudar la curva tras una protección térmica o un cambio del usuario.</summary>
    public void ResumeCurve()
    {
        if (!TryEnter()) return;
        try { _curveSuspended = false; }
        finally { Exit(); }
    }

    private bool TryEnter()
    {
        if (_faulted) return false;
        if (Monitor.TryEnter(_sync, GpuLockTimeoutMs)) return true;

        _faulted = true;
        _faultMessage = "El controlador de NVIDIA no respondió. Las operaciones GPU se han detenido para proteger la interfaz; reinicia GearShift para reintentar.";
        RaiseLog(GpuLogLevel.Error, L.Tr("[GPU] {0}", _faultMessage));
        return false;
    }

    private void Exit()
    {
        if (Monitor.IsEntered(_sync)) Monitor.Exit(_sync);
    }

    /// <summary>Inicializa NVAPI y selecciona la primera GPU física. Idempotente.</summary>
    public bool Initialize()
    {
        if (_disposed || _faulted) return false;
        if (!TryEnter()) return false;
        try
        {
            if (_initialized) return _gpu != IntPtr.Zero;
            _initialized = true;

            if (!NvApi.IsAvailable)
            {
                SetStatus(L.Tr("NVAPI no disponible: {0}", NvApi.LoadError));
                return false;
            }

            var status = NvApi.Initialize();
            if (status != NvApi.Ok)
            {
                SetStatus(L.Tr("No se pudo inicializar NVAPI ({0}).", NvApi.StatusText(status)));
                return false;
            }

            var handles = new IntPtr[64];
            status = NvApi.EnumPhysicalGpus(handles, out var count);
            if (status != NvApi.Ok || count == 0)
            {
                SetStatus(L.Tr("No se detectaron GPU NVIDIA ({0}).", NvApi.StatusText(status)));
                return false;
            }

            _gpus.Clear();
            for (var i = 0; i < count; i++)
            {
                NvApi.GetFullName(handles[i], out var name);
                if (string.IsNullOrWhiteSpace(name)) name = L.Tr("GPU NVIDIA #{0}", i + 1);
                _gpus.Add((handles[i], name));
            }

            if (_selectedGpuIndex < 0 || _selectedGpuIndex >= _gpus.Count)
                _selectedGpuIndex = 0;
            _gpu = _gpus[_selectedGpuIndex].Handle;
            _gpuName = _gpus[_selectedGpuIndex].Name;

            ResetGpuCapabilityCache();
            LoadBackup();
            SetStatus(L.Tr("NVAPI listo: {0} ({1} de {2}).", _gpuName, _selectedGpuIndex + 1, _gpus.Count));
            RaiseLog(GpuLogLevel.Info, L.Tr("[GPU] {0}", _lastStatus));
            return true;
        }
        finally { Exit(); }
    }

    /// <summary>Selecciona la GPU física por índice para todas las operaciones posteriores.</summary>
    public bool SelectGpu(int index)
    {
        if (_disposed || _faulted) return false;
        if (!TryEnter()) return false;
        try
        {
            if (index < 0 || index >= _gpus.Count) return false;
            _selectedGpuIndex = index;
            _gpu = _gpus[index].Handle;
            _gpuName = _gpus[index].Name;
            ResetGpuCapabilityCache();
            LoadBackup();
            SetStatus(L.Tr("GPU seleccionada: {0} ({1} de {2}).", _gpuName, index + 1, _gpus.Count));
            RaiseLog(GpuLogLevel.Info, L.Tr("[GPU] {0}", _lastStatus));
            return true;
        }
        finally { Exit(); }
    }

    /// <summary>Descarta la caché de capacidades cuando cambia la GPU seleccionada.</summary>
    private void ResetGpuCapabilityCache()
    {
        _fanCapabilityProbed = false;
        _supportsClientFanApi = false;
        _supportsClassicFanApi = false;
        _voltageRailProbed = false;
        _voltageRailMask = 0;
    }

    /// <summary>
    /// Sondea una vez qué interfaces de ventilador expone el controlador. La interfaz
    /// clásica (NvAPI_GPU_GetCoolerSettings / SetCoolerLevels) funciona en Maxwell
    /// (GTX 900) y Pascal (GTX 1000); en Turing y posteriores (RTX y serie GTX 16)
    /// SetCoolerLevels devuelve NVAPI_NOT_SUPPORTED y debe usarse ClientFanCoolers.
    /// </summary>
    private void ProbeFanCapability()
    {
        if (_fanCapabilityProbed || _gpu == IntPtr.Zero) return;
        _fanCapabilityProbed = true;

        _supportsClientFanApi =
            NvApi.ClientFanCoolersGetStatus(_gpu, out var clientStatus) == NvApi.Ok
            && clientStatus.Count > 0;
        _supportsClassicFanApi =
            NvApi.GetCoolerSettings(_gpu, NvApi.CoolerTargetAll, out var coolers) == NvApi.Ok
            && coolers.Count > 0;

        RaiseLog(GpuLogLevel.Info,
            L.Tr("[GPU] Interfaces de ventilador de {0}: ClientFanCoolers={1}, clásica={2}.",
                _gpuName,
                _supportsClientFanApi ? L.Tr("disponible") : L.Tr("no disponible"),
                _supportsClassicFanApi ? L.Tr("disponible") : L.Tr("no disponible")));
    }

    /// <summary>Devuelve la máscara de rieles de voltaje, sondeándola una sola vez.</summary>
    private uint ProbeVoltageRailMask()
    {
        if (_voltageRailProbed) return _voltageRailMask;
        _voltageRailProbed = true;
        _voltageRailMask = NvApi.GetVoltageRailMask(_gpu, out var mask) == NvApi.Ok ? mask : 0;
        return _voltageRailMask;
    }

    /// <summary>Lee temperatura, relojes, voltaje y estado del ventilador. Nunca lanza.</summary>
    public GpuSnapshot GetSnapshot()
    {
        if (!Initialize())
        {
            if (!_faulted)
            {
                var fallback = NonNvidiaGpuTelemetry.Read();
                if (fallback.IsAvailable) return fallback;
            }
            return new GpuSnapshot { LastError = _faulted ? _faultMessage : _lastStatus };
        }

        if (!TryEnter()) return new GpuSnapshot { LastError = _faultMessage };
        try
        {
            if (_gpu == IntPtr.Zero) return new GpuSnapshot { LastError = _lastStatus };

            var temperature = 0;
            var tempStatus = NvApi.GetThermalSettings(_gpu, out var thermal);
            if ((tempStatus != NvApi.Ok || thermal.Count == 0) && tempStatus != NvApi.NotSupported)
            {
                // Algunos controladores antiguos rechazan el filtro «todos los sensores»;
                // se reintenta con el índice explícito 0 antes de dar la lectura por fallida.
                var retry = NvApi.GetThermalSettings(_gpu, out var retryThermal, 0);
                if (retry == NvApi.Ok && retryThermal.Count > 0)
                {
                    thermal = retryThermal;
                    tempStatus = retry;
                }
            }
            if (tempStatus == NvApi.Ok && thermal.Count > 0 && thermal.Sensors.Length > 0)
            {
                var sensors = thermal.Sensors.Take((int)thermal.Count).ToList();
                var gpuSensor = sensors.FirstOrDefault(s => (s.Target & 1) != 0);
                temperature = gpuSensor.Target != 0 ? gpuSensor.CurrentTemp : sensors[0].CurrentTemp;
            }

            var coreMhz = 0;
            var memoryMhz = 0;
            var clockStatus = NvApi.GetAllClockFrequencies(_gpu, out var clocks);
            if (clockStatus == NvApi.Ok && clocks.Domains.Length > 4)
            {
                if ((clocks.Domains[ClockDomainGraphics].IsPresent & 1) != 0)
                    coreMhz = (int)(clocks.Domains[ClockDomainGraphics].FrequencyKhz / 1000);
                var memoryIndex = (clocks.Domains[ClockDomainMemory].IsPresent & 1) != 0
                    ? ClockDomainMemory
                    : ClockDomainMemoryLegacy;
                if (clocks.Domains.Length > memoryIndex && (clocks.Domains[memoryIndex].IsPresent & 1) != 0)
                    memoryMhz = (int)(clocks.Domains[memoryIndex].FrequencyKhz / 1000);
            }

            var voltageMv = 0;
            var voltageStatus = NvApi.GetCurrentVoltage(_gpu, out var microVolts);
            if (voltageStatus == NvApi.Ok) voltageMv = (int)(microVolts / 1000);

            var loadStatus = NvApi.GetGpuUtilization(_gpu, out var loadPercent);

            var fanPercent = 0;
            var fanRpm = 0;
            var fanManual = _fanManualActive;
            string? fanMode = null;

            // El nivel mínimo informado por NVAPI indica si el ventilador puede pararse en reposo.
            // 0 = fan-stop admitido; valores altos (típicamente 30) = el controlador exige giro mínimo.
            var reportedMinimum = -1;

            // Se lee por la interfaz que el controlador expone de verdad: Maxwell (GTX 900) y
            // Pascal (GTX 1000) usan la clásica; Turing y posteriores (RTX y serie GTX 16)
            // rechazan las llamadas clásicas y exigen ClientFanCoolers.
            ProbeFanCapability();
            if (_supportsClientFanApi)
            {
                var fanStatus = NvApi.ClientFanCoolersGetStatus(_gpu, out var fanState);
                if (fanStatus == NvApi.Ok && fanState.Count > 0 && fanState.Entries.Length > 0)
                {
                    var entry = fanState.Entries[0];
                    fanRpm = (int)entry.CurrentRpm;
                    fanPercent = (int)entry.CurrentLevel;
                    _fanCoolerId = entry.CoolerId;
                    reportedMinimum = (int)entry.CurrentMinimumLevel;
                    var controlStatus = NvApi.ClientFanCoolersGetControl(_gpu, out var control);
                    if (controlStatus == NvApi.Ok && control.Count > 0 && control.Entries.Length > 0)
                        fanManual = (control.Entries[0].ControlMode & FanControlManual) != 0;
                    fanMode = fanManual ? L.Tr("Manual (NVAPI Client)") : L.Tr("Automático");
                }
            }

            if (fanMode is null)
            {
                var coolerStatus = NvApi.GetCoolerSettings(_gpu, NvApi.CoolerTargetAll, out var coolers);
                if (coolerStatus == NvApi.Ok && coolers.Coolers.Length > 0)
                {
                    var cooler = coolers.Coolers[0];
                    fanPercent = (int)cooler.CurrentLevel;
                    fanManual = (cooler.CurrentPolicy & CoolerPolicyManual) != 0;
                    fanMode = fanManual ? L.Tr("Manual (NVAPI)") : L.Tr("Automático");
                    reportedMinimum = (int)cooler.CurrentMinimumLevel;
                }
                else
                {
                    fanMode = L.Tr("No disponible");
                }
                var tachStatus = NvApi.GetTachReading(_gpu, out var rpm);
                if (tachStatus == NvApi.Ok) fanRpm = (int)rpm;
            }

            // Criterios para admitir parada en reposo: NVAPI informa mínimo 0, o se observa RPM 0
            // con temperatura baja (comportamiento fan-stop del controlador). Solo se activa la
            // parada cuando además el ventilador está en modo automático.
            var idleFanStop = reportedMinimum == 0
                || (!fanManual && temperature > 0 && temperature < 50 && fanRpm == 0);
            if (idleFanStop)
                _minFanPercent = 0;
            else if (reportedMinimum >= 0)
                _minFanPercent = Math.Clamp(reportedMinimum, 0, 100);

            _fanManualActive = fanManual;

            var errors = new List<string>();
            // En generaciones antiguas algunas interfaces legítimamente no existen (p. ej. la
            // lectura de voltaje en Maxwell): NVAPI_NOT_SUPPORTED se informa como «no
            // disponible», no como un error de telemetría.
            if (tempStatus != NvApi.Ok && !NvApi.IsUnsupported(tempStatus)) errors.Add(L.Tr("temperatura: {0}", NvApi.StatusText(tempStatus)));
            if (voltageStatus != NvApi.Ok && !NvApi.IsUnsupported(voltageStatus)) errors.Add(L.Tr("voltaje: {0}", NvApi.StatusText(voltageStatus)));
            if (clockStatus != NvApi.Ok && !NvApi.IsUnsupported(clockStatus)) errors.Add(L.Tr("relojes: {0}", NvApi.StatusText(clockStatus)));

            return new GpuSnapshot
            {
                IsAvailable = true,
                Name = _gpuName,
                DriverVersion = NonNvidiaGpuTelemetry.ReadDriverVersion(),
                TemperatureC = temperature,
                FanPercent = fanPercent,
                FanRpm = fanRpm,
                FanMinimumLevel = _minFanPercent,
                CoreClockMhz = coreMhz,
                MemoryClockMhz = memoryMhz,
                GpuLoadPercent = loadPercent,
                HasGpuLoadData = loadStatus == NvApi.Ok,
                VoltageMv = voltageMv,
                FanMode = fanMode,
                FanIsManual = fanManual,
                LastError = string.Join(" · ", errors)
            };
        }
        finally { Exit(); }
    }

    /// <summary>Lee la curva V/F real de la GPU, incluidos los deltas ya aplicados.</summary>
    public IReadOnlyList<GpuVfPoint> GetVfCurve()
    {
        if (!Initialize() || !TryEnter()) return Array.Empty<GpuVfPoint>();
        try
        {
            if (_gpu == IntPtr.Zero) return Array.Empty<GpuVfPoint>();
            var state = ReadVfState(out var error);
            VfCurveReadStatus = error ?? L.Tr("{0} puntos válidos.", state.Points.Count);
            return state.Points;
        }
        finally { Exit(); }
    }

    /// <summary>Estado completo de la curva V/F en un momento dado.</summary>
    private sealed class VfState
    {
        public List<GpuVfPoint> Points { get; init; } = new();
        public List<int> ValidIndices { get; init; } = new();
        public int[] OffsetsKhz { get; init; } = Array.Empty<int>();
        public int[] BaseKhz { get; init; } = Array.Empty<int>();
    }

    /// <summary>
    /// Lee puntos, línea base y deltas actuales. Se usa la familia moderna de puntos V/F
    /// (información, estado y control) y, si el controlador no la expone, se recurre a la
    /// lectura clásica de la curva.
    /// </summary>
    private VfState ReadVfState(out string? error)
    {
        error = null;
        var points = new List<GpuVfPoint>();
        var validIndices = new List<int>();

        var infoStatus = NvApi.GetVfInfo(_gpu, out validIndices, out _);
        if (infoStatus == NvApi.Ok && validIndices.Count > 0)
        {
            var status = NvApi.GetVfStatus(_gpu, validIndices, out points);
            if (status == NvApi.Ok && points.Count > 0) infoStatus = NvApi.Ok;
            else
            {
                points.Clear();
                infoStatus = status;
            }
        }

        if (points.Count == 0)
        {
            // Método clásico: la tabla de 127 escalones que publica el controlador.
            var legacyStatus = NvApi.GetVfpCurve(_gpu, out var legacy);
            if (legacyStatus != NvApi.Ok || legacy.Count == 0)
            {
                // En generaciones antiguas la curva V/F puede no estar expuesta por el
                // controlador; se informa con claridad en lugar de como un error genérico.
                error = NvApi.IsUnsupported(infoStatus) && NvApi.IsUnsupported(legacyStatus)
                    ? L.Tr("Esta GPU o el controlador no exponen la curva V/F; usa los relojes y el ventilador.")
                    : infoStatus != NvApi.Ok
                        ? L.Tr("NVAPI devolvió {0} ({1}).", infoStatus, NvApi.StatusText(infoStatus))
                        : L.Tr("NVAPI devolvió {0} ({1}).", legacyStatus, NvApi.StatusText(legacyStatus));
                return new VfState();
            }
            points = legacy;
            validIndices = legacy.Select(p => p.Index).ToList();
        }

        var offsets = new int[VfPointCount];
        var controlStatus = NvApi.GetVfControl(_gpu, validIndices, out var readOffsets);
        if (controlStatus == NvApi.Ok && readOffsets.Length >= VfPointCount)
            offsets = readOffsets;

        // La línea base es la curva de fábrica: la referencia sobre la que el controlador
        // aplica los deltas. Se conserva la capturada en el respaldo porque el controlador
        // puede ajustar (recortar) el valor solicitado y el cálculo "actual - delta" no
        // siempre coincide con la fábrica real.
        var baseKhz = new int[VfPointCount];
        var storedBase = LoadBackup()?.VfBaseFrequencies;
        foreach (var point in points)
        {
            var factory = 0;
            if (storedBase is { Length: > 0 } && point.Index < storedBase.Length)
                factory = storedBase[point.Index];
            if (factory <= 0 && offsets[point.Index] == 0) factory = point.BaseFrequencyKhz;
            if (factory <= 0) factory = point.TargetFrequencyMhz * 1000 - offsets[point.Index];
            baseKhz[point.Index] = factory;
        }

        var result = new List<GpuVfPoint>(points.Count);
        foreach (var point in points)
        {
            result.Add(new GpuVfPoint(point.Index, point.VoltageMv, baseKhz[point.Index] / 1000)
            {
                TargetFrequencyMhz = point.TargetFrequencyMhz,
                BaseFrequencyKhz = baseKhz[point.Index],
                BaseVoltageUv = point.BaseVoltageUv
            });
        }

        return new VfState
        {
            Points = result,
            ValidIndices = validIndices,
            OffsetsKhz = offsets,
            BaseKhz = baseKhz
        };
    }

    /// <summary>
    /// Aplica frecuencias objetivo punto a punto en la curva V/F. El resultado se comprueba
    /// leyendo el control y la curva de nuevo; si algo no coincide se restaura el estado
    /// anterior.
    /// </summary>
    public GpuControlResult SetVfCurveTargets(IReadOnlyDictionary<int, int> targetMhzByIndex)
    {
        if (!Initialize()) return GpuControlResult.Fail(_faulted ? _faultMessage : _lastStatus);
        var adminError = RequireAdmin(L.Tr("editar la curva V/F"));
        if (adminError is not null) return adminError;
        if (targetMhzByIndex.Count == 0)
            return GpuControlResult.Fail(L.Tr("No hay puntos modificados en la curva V/F."));
        if (!TryEnter()) return GpuControlResult.Fail(_faultMessage);

        try
        {
            var state = ReadVfState(out var error);
            if (state.Points.Count == 0)
                return GpuControlResult.Fail(L.Tr("No se pudo leer la curva V/F. {0}", error ?? ""));

            var table = BuildVfTable(state);
            var changed = 0;
            var expected = new Dictionary<int, int>();
            foreach (var (index, targetMhz) in targetMhzByIndex)
            {
                if (index < 0 || index >= VfPointCount) continue;
                var point = state.Points.FirstOrDefault(p => p.Index == index);
                if (point is null) continue;
                var deltaKhz = (targetMhz - state.BaseKhz[index] / 1000) * 1000;
                table[index] = Math.Clamp(deltaKhz, -1_000_000, 1_000_000);
                expected[index] = targetMhz;
                changed++;
            }

            if (changed == 0)
                return GpuControlResult.Fail(L.Tr("Ningún punto de la curva coincide con la GPU detectada."));

            if (!EnsureBackup(null, 0, state.OffsetsKhz, state.BaseKhz))
                return GpuControlResult.Fail(L.Tr("No se pudo guardar o validar el respaldo V/F. No se aplicó ningún cambio."));
            return ApplyVfOffsets(state, table, changed, null, expected);
        }
        finally { Exit(); }
    }

    /// <summary>Reaplica una curva guardada usando deltas ya calculados.</summary>
    public GpuControlResult SetVfCurveDeltas(IReadOnlyDictionary<int, int> deltasKhz)
    {
        if (!Initialize()) return GpuControlResult.Fail(_faulted ? _faultMessage : _lastStatus);
        var adminError = RequireAdmin(L.Tr("aplicar la curva V/F guardada"));
        if (adminError is not null) return adminError;
        if (deltasKhz.Count == 0) return GpuControlResult.Fail(L.Tr("No hay una curva V/F guardada."));
        if (!TryEnter()) return GpuControlResult.Fail(_faultMessage);

        try
        {
            var state = ReadVfState(out var error);
            if (state.Points.Count == 0)
                return GpuControlResult.Fail(L.Tr("No se pudo leer la curva V/F. {0}", error ?? ""));

            var table = BuildVfTable(state);
            var changed = 0;
            foreach (var (index, delta) in deltasKhz)
            {
                if (index < 0 || index >= VfPointCount) continue;
                if (state.Points.All(p => p.Index != index)) continue;
                table[index] = Math.Clamp(delta, -1_000_000, 1_000_000);
                changed++;
            }
            if (changed == 0) return GpuControlResult.Fail(L.Tr("La curva guardada no coincide con esta GPU."));

            if (!EnsureBackup(null, 0, state.OffsetsKhz, state.BaseKhz))
                return GpuControlResult.Fail(L.Tr("No se pudo guardar o validar el respaldo V/F. No se aplicó ningún cambio."));
            return ApplyVfOffsets(state, table, changed);
        }
        finally { Exit(); }
    }

    /// <summary>Devuelve la curva V/F al estado anterior a los cambios de GearShift.</summary>
    public GpuControlResult RestoreVfCurve()
    {
        if (!Initialize()) return GpuControlResult.Fail(_faulted ? _faultMessage : _lastStatus);
        var adminError = RequireAdmin(L.Tr("restaurar la curva V/F"));
        if (adminError is not null) return adminError;
        if (!TryEnter()) return GpuControlResult.Fail(_faultMessage);

        try
        {
            var state = ReadVfState(out var error);
            if (state.Points.Count == 0)
                return GpuControlResult.Fail(L.Tr("No se pudo leer la curva V/F. {0}", error ?? ""));

            // Estado previo a la primera modificación de GearShift (deltas originales).
            var backup = LoadBackup();
            var stored = backup?.VfDeltas;
            var table = new Dictionary<int, int>();
            var changed = 0;
            foreach (var index in state.ValidIndices)
            {
                var offset = stored is { Length: > 0 } && index < stored.Length ? stored[index] : 0;
                if (offset != state.OffsetsKhz[index]) changed++;
                table[index] = offset;
            }

            if (changed == 0)
                return GpuControlResult.Ok(L.Tr("La curva V/F ya está en su estado original."));

            return ApplyVfOffsets(state, table, changed, L.Tr("Curva V/F restaurada."));
        }
        finally { Exit(); }
    }

    /// <summary>Tabla completa de deltas: los actuales más los puntos válidos.</summary>
    private static Dictionary<int, int> BuildVfTable(VfState state)
    {
        var table = new Dictionary<int, int>();
        foreach (var index in state.ValidIndices) table[index] = state.OffsetsKhz[index];
        return table;
    }

    /// <summary>
    /// Escribe los deltas de cada punto y comprueba el resultado leyendo el control y la
    /// curva de nuevo. Si el controlador no aplica el cambio se restaura el estado anterior.
    /// <para>
    /// El controlador puede ajustar por su cuenta un valor que no admite para ese escalón
    /// (lo redondea a su rejilla o lo recorta). En ese caso se corrige el desplazamiento
    /// con la diferencia observada y se reintenta, hasta tres rondas, para acabar con la
    /// curva pedida o con el valor más cercano que el hardware permite.
    /// </para>
    /// </summary>
    private GpuControlResult ApplyVfOffsets(
        VfState state,
        IReadOnlyDictionary<int, int> table,
        int changedPoints,
        string? successMessage = null,
        IReadOnlyDictionary<int, int>? expectedTargetsMhz = null)
    {
        var current = new Dictionary<int, int>(table);
        var pending = 0;

        for (var round = 0; round < 3; round++)
        {
            // Lectura-modificación-escritura: el controlador espera que el búfer de control
            // conserve los campos que publica (tipo de punto, campos reservados).
            var status = NvApi.SetVfControlPreserving(_gpu, state.ValidIndices, current);

            if (status != NvApi.Ok)
            {
                var message = L.Tr("No se pudo escribir la curva V/F ({0}). Comprueba que no hay otra herramienta de OC controlando la GPU.", NvApi.StatusText(status));
                SetStatus(message);
                RaiseLog(GpuLogLevel.Warning, L.Tr("[GPU] {0}", message));
                return GpuControlResult.Fail(message);
            }

            if (!VfOffsetsVerified(state, current))
            {
                var rollback = new Dictionary<int, int>();
                foreach (var index in state.ValidIndices) rollback[index] = state.OffsetsKhz[index];
                NvApi.SetVfControlPreserving(_gpu, state.ValidIndices, rollback);
                var message = L.Tr("NVAPI aceptó la curva pero el controlador no la aplicó. Se ha restaurado la curva anterior.");
                SetStatus(message);
                RaiseLog(GpuLogLevel.Warning, L.Tr("[GPU] {0}", message));
                return GpuControlResult.Fail(message);
            }

            if (expectedTargetsMhz is not { Count: > 0 }) break;

            var after = ReadVfState(out _);
            pending = 0;
            foreach (var (index, targetMhz) in expectedTargetsMhz)
            {
                var point = after.Points.FirstOrDefault(p => p.Index == index);
                if (point is null) continue;
                var difference = targetMhz - point.TargetFrequencyMhz;
                if (difference == 0) continue;
                pending++;
                var corrected = current[index] + difference * 1000;
                current[index] = Math.Clamp(corrected, -1_000_000, 1_000_000);
            }
            if (pending == 0) break;
        }

        var summary = successMessage
            ?? L.Tr("Curva V/F aplicada y verificada: {0} punto(s) modificados.", changedPoints);

        // Si el controlador no admite algún valor, se informa con el detalle real en lugar
        // de dar la curva por buena.
        if (pending > 0)
        {
            summary = L.Tr("Curva V/F aplicada: {0} punto(s) quedaron en la frecuencia válida más cercana que permite el controlador.", pending);
        }

        SetStatus(summary);
        RaiseLog(GpuLogLevel.Info, L.Tr("[GPU] {0}", summary));
        return GpuControlResult.Ok(summary);
    }

    /// <summary>Comprueba que el controlador ha guardado los deltas solicitados.</summary>
    private bool VfOffsetsVerified(VfState state, IReadOnlyDictionary<int, int> table)
    {
        var status = NvApi.GetVfControl(_gpu, state.ValidIndices, out var readback);
        if (status == NvApi.Ok)
        {
            foreach (var (index, delta) in table)
                if (Math.Abs(readback[index] - delta) > 1000) return false;
            return true;
        }

        // Si el control no se puede leer se comprueba con la curva resultante.
        var verification = ReadVfState(out _);
        foreach (var (index, delta) in table)
        {
            var point = verification.Points.FirstOrDefault(p => p.Index == index);
            if (point is null) return false;
            var expectedMhz = state.BaseKhz[index] / 1000 + delta / 1000.0;
            if (Math.Abs(point.TargetFrequencyMhz - expectedMhz) > 15) return false;
        }
        return true;
    }

    private GpuControlResult? RequireAdmin(string action)
    {
        if (IsAdministrator()) return null;
        var message = L.Tr("Se necesitan permisos de administrador para {0}.", action);
        SetStatus(message);
        return GpuControlResult.Fail(message);
    }

    /// <summary>
    /// Aplica desplazamientos de núcleo y memoria con un Pstates20 V1 mínimo (verificado en
    /// RTX 2080) y el voltaje con el riel de voltaje privado de NVAPI. Todas las escrituras se
    /// comprueban leyendo el estado de vuelta; si algo falla se deshace lo anterior.
    /// </summary>
    public GpuControlResult SetClockSettings(GpuClockSettings settings)
    {
        if (!Initialize()) return GpuControlResult.Fail(_faulted ? _faultMessage : _lastStatus);
        if (!TryEnter()) return GpuControlResult.Fail(_faultMessage);
        try
        {
            if (!IsAdministrator())
            {
                var message = L.Tr("Se necesitan permisos de administrador para modificar relojes y voltaje. Cierra GearShift y vuelve a abrirlo con «Ejecutar como administrador».");
                SetStatus(message);
                return GpuControlResult.Fail(message);
            }

            var getStatus = NvApi.GetPstates20(_gpu, out var info);
            if (getStatus != NvApi.Ok)
                return GpuControlResult.Fail(L.Tr("No se pudieron leer los Pstates20 ({0}).", NvApi.StatusText(getStatus)));

            // Validar contra los límites reportados por el controlador antes de escribir.
            var (minCoreKhz, maxCoreKhz, minMemoryKhz, maxMemoryKhz) = GetDriverClockLimits(info);

            var requestedCoreKhz = settings.CoreOffsetMhz * 1000;
            var requestedMemoryKhz = settings.MemoryOffsetMhz * 1000;
            var clampedToDriver = false;

            if (requestedCoreKhz < minCoreKhz || requestedCoreKhz > maxCoreKhz)
            {
                requestedCoreKhz = Math.Clamp(requestedCoreKhz, minCoreKhz, maxCoreKhz);
                clampedToDriver = true;
            }
            if (requestedMemoryKhz < minMemoryKhz || requestedMemoryKhz > maxMemoryKhz)
            {
                requestedMemoryKhz = Math.Clamp(requestedMemoryKhz, minMemoryKhz, maxMemoryKhz);
                clampedToDriver = true;
            }

            // Aplicar los valores validados (clamped si fuera necesario).
            var coreKhz = requestedCoreKhz;
            var memoryKhz = requestedMemoryKhz;
            var voltageUv = Math.Clamp(settings.VoltageOffsetMv, VoltageOffsetMinMv, VoltageOffsetMaxMv) * 1000;

            if (clampedToDriver)
            {
                var msg = L.Tr("Un desplazamiento se ajustó a los límites del controlador: núcleo {0} kHz [{1},{2}], memoria {3} kHz [{4},{5}].",
                    coreKhz, minCoreKhz, maxCoreKhz, memoryKhz, minMemoryKhz, maxMemoryKhz);
                SetStatus(msg);
                RaiseLog(GpuLogLevel.Warning, L.Tr("[GPU] {0}", msg));
            }

            var railMask = ProbeVoltageRailMask();
            var hasVoltageRail = railMask != 0;
            // En generaciones antiguas (Maxwell GTX 900, Pascal GTX 1000) el controlador puede
            // no exponer rieles de voltaje configurables. En ese caso se aplican igualmente los
            // relojes y el voltaje se informa como omitido en lugar de bloquear la operación.
            var voltageOmitted = settings.VoltageOffsetMv != 0 && !hasVoltageRail;

            if (!EnsureBackup(info, railMask))
                return GpuControlResult.Fail(L.Tr("No se pudo guardar o validar el respaldo de relojes. No se aplicó ningún cambio."));

            ReadClockOffsetsFrom(info, out var previousCoreKhz, out var previousMemoryKhz);
            var previousVoltageUv = 0;
            var railSlot = -1;
            if (hasVoltageRail)
            {
                railSlot = FirstRailSlot(railMask);
                NvApi.GetVoltageRailOffsetMicroVolts(_gpu, railMask, railSlot, out previousVoltageUv);
            }

            var status = WriteClockOffsets(coreKhz, memoryKhz);
            if (status != NvApi.Ok)
            {
                var message = L.Tr("No se pudieron aplicar los relojes ({0}). Comprueba que GearShift se ejecuta como administrador y que no hay otra herramienta de OC activa.", NvApi.StatusText(status));
                SetStatus(message);
                return GpuControlResult.Fail(message);
            }

            if (!VerifyClockOffsets(coreKhz, memoryKhz))
            {
                WriteClockOffsets(previousCoreKhz, previousMemoryKhz);
                var message = L.Tr("NVAPI aceptó los relojes pero el controlador no los aplicó. Se han restaurado los valores anteriores.");
                SetStatus(message);
                return GpuControlResult.Fail(message);
            }

            if (hasVoltageRail)
            {
                status = NvApi.SetVoltageRailOffsetMicroVolts(
                    _gpu, railMask, railSlot, voltageUv, out var readbackUv);
                if (status != NvApi.Ok || Math.Abs(readbackUv - voltageUv) > VoltageToleranceUv)
                {
                    NvApi.SetVoltageRailOffsetMicroVolts(
                        _gpu, railMask, railSlot, previousVoltageUv, out _);
                    WriteClockOffsets(previousCoreKhz, previousMemoryKhz);
                    var detail = status == NvApi.Ok
                        ? L.Tr("lectura {0} µV, esperado {1} µV", readbackUv, voltageUv)
                        : NvApi.StatusText(status);
                    var message = L.Tr("No se pudo aplicar el voltaje ({0}). Se han restaurado los valores anteriores.", detail);
                    SetStatus(message);
                    return GpuControlResult.Fail(message);
                }
            }
            var appliedVoltageMv = hasVoltageRail ? settings.VoltageOffsetMv : 0;
            // Se informa lo que quedó en la GPU, no lo pedido: el controlador puede haberlo recortado.
            var appliedCoreMhz = coreKhz / 1000;
            var appliedMemoryMhz = memoryKhz / 1000;
            var summary = hasVoltageRail
                ? L.Tr("Desplazamientos aplicados y verificados: núcleo {0:+0;-0;0} MHz, memoria {1:+0;-0;0} MHz, voltaje {2:+0;-0;0} mV (techo del riel).",
                    appliedCoreMhz, appliedMemoryMhz, settings.VoltageOffsetMv)
                : voltageOmitted
                    ? L.Tr("Desplazamientos aplicados y verificados: núcleo {0:+0;-0;0} MHz, memoria {1:+0;-0;0} MHz. Voltaje omitido: esta GPU/controlador no expone voltaje configurable.",
                        appliedCoreMhz, appliedMemoryMhz)
                    : L.Tr("Desplazamientos aplicados y verificados: núcleo {0:+0;-0;0} MHz, memoria {1:+0;-0;0} MHz, voltaje no configurable en esta GPU.",
                        appliedCoreMhz, appliedMemoryMhz);
            SetStatus(summary);
            RaiseLog(GpuLogLevel.Info, L.Tr("[GPU] {0}", summary));
            return new GpuControlResult
            {
                Success = true,
                Message = summary,
                VoltageOffsetAppliedMv = appliedVoltageMv,
                CoreOffsetAppliedMhz = appliedCoreMhz,
                MemoryOffsetAppliedMhz = appliedMemoryMhz
            };
        }
        finally { Exit(); }
    }

    /// <summary>Escribe un Pstates20 V1 con solo P0 y los dominios de núcleo y memoria.</summary>
    private int WriteClockOffsets(int coreKhz, int memoryKhz)
    {
        var info = new NvApi.PstatesInfo
        {
            Version = (uint)(Marshal.SizeOf<NvApi.PstatesInfo>() | (1 << 16)),
            PstateCount = 1,
            ClockCount = 2,
            VoltageCount = 0,
            Pstates = new NvApi.Pstate[16]
        };
        for (var i = 0; i < info.Pstates.Length; i++)
        {
            info.Pstates[i].Clocks = new NvApi.ClockEntry[8];
            info.Pstates[i].Voltages = new NvApi.VoltageEntry[4];
            for (var c = 0; c < 8; c++) info.Pstates[i].Clocks[c].Frequency = new uint[5];
            for (var v = 0; v < 4; v++) info.Pstates[i].Voltages[v].Delta = new NvApi.ParameterDelta();
        }

        info.Pstates[0].StateId = 0;
        info.Pstates[0].Clocks[0].DomainId = ClockDomainGraphics;
        info.Pstates[0].Clocks[0].FrequencyDelta.Value = coreKhz;
        info.Pstates[0].Clocks[1].DomainId = ClockDomainMemory;
        info.Pstates[0].Clocks[1].FrequencyDelta.Value = memoryKhz;
        return NvApi.SetPstates20(_gpu, ref info);
    }

    private bool VerifyClockOffsets(int coreKhz, int memoryKhz)
    {
        var status = NvApi.GetPstates20(_gpu, out var info);
        if (status != NvApi.Ok) return false;
        ReadClockOffsetsFrom(info, out var actualCore, out var actualMemory);
        return Math.Abs(actualCore - coreKhz) <= 1000 && Math.Abs(actualMemory - memoryKhz) <= 1000;
    }

    private static void ReadClockOffsetsFrom(NvApi.PstatesInfo info, out int coreKhz, out int memoryKhz)
    {
        coreKhz = 0;
        memoryKhz = 0;
        if (info.Pstates.Length == 0) return;
        var state = info.Pstates[0];
        for (var c = 0; c < state.Clocks.Length && c < info.ClockCount; c++)
        {
            var clock = state.Clocks[c];
            if (clock.DomainId == ClockDomainGraphics) coreKhz = clock.FrequencyDelta.Value;
            else if (clock.DomainId is ClockDomainMemory or ClockDomainMemoryLegacy)
                memoryKhz = clock.FrequencyDelta.Value;
        }
    }

    /// <summary>
    /// Lee los límites de desplazamiento reportados por el controlador (en kHz) para los
    /// dominios de núcleo y memoria desde Pstates20. Si el controlador no informa un rango
    /// (o devuelve uno vacío, como 0 a 0) se usan los límites propios de la aplicación.
    /// </summary>
    private static (int MinCoreKhz, int MaxCoreKhz, int MinMemoryKhz, int MaxMemoryKhz) GetDriverClockLimits(NvApi.PstatesInfo info)
    {
        var (minCore, maxCore) = (CoreOffsetMinMhz * 1000, CoreOffsetMaxMhz * 1000);
        var (minMemory, maxMemory) = (MemoryOffsetMinMhz * 1000, MemoryOffsetMaxMhz * 1000);
        if (info.Pstates.Length == 0) return (minCore, maxCore, minMemory, maxMemory);
        var state = info.Pstates[0];

        for (var c = 0; c < state.Clocks.Length && c < info.ClockCount; c++)
        {
            var clock = state.Clocks[c];
            var delta = clock.FrequencyDelta;
            if (delta.Min >= delta.Max) continue;
            if (clock.DomainId == ClockDomainGraphics)
            {
                minCore = delta.Min;
                maxCore = delta.Max;
            }
            else if (clock.DomainId is ClockDomainMemory or ClockDomainMemoryLegacy)
            {
                minMemory = delta.Min;
                maxMemory = delta.Max;
            }
        }

        return (minCore, maxCore, minMemory, maxMemory);
    }

    private static int FirstRailSlot(uint mask)
    {
        for (var i = 0; i < 32; i++)
            if ((mask & (1u << i)) != 0) return i;
        return -1;
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Fija un nivel de ventilador usando la API clásica o el fallback de clientes.</summary>
    public GpuControlResult SetFanLevel(int percent)
    {
        FanControlTouched = true;
        if (!Initialize()) return GpuControlResult.Fail(_faulted ? _faultMessage : _lastStatus);
        if (_isLaptop)
        {
            var message = L.Tr("El control manual del ventilador está bloqueado en portátiles: la refrigeración pertenece al sistema térmico OEM compartido CPU/GPU.");
            SetStatus(message);
            return GpuControlResult.Fail(message);
        }
        if (!TryEnter()) return GpuControlResult.Fail(_faultMessage);

        var level = (uint)Math.Clamp(percent, _minFanPercent, 100);

        try
        {
            if (!EnsureFanBackup())
                return GpuControlResult.Fail(L.Tr("No se pudo guardar o validar el respaldo del ventilador. No se aplicó ningún cambio."));

            ProbeFanCapability();

            // Orden según la capacidad sondeada: Maxwell/Pascal usan la interfaz clásica;
            // Turing y posteriores (RTX, serie GTX 16) exigen ClientFanCoolers. La otra se
            // conserva como respaldo por si la sondea fue imprecisa.
            var result = _supportsClientFanApi
                ? TrySetFanLevelClient(level) ?? TrySetFanLevelClassic(level)
                : TrySetFanLevelClassic(level) ?? TrySetFanLevelClient(level);
            if (result is not null) return result;

            SetStatus(L.Tr("No se pudo controlar el ventilador: la GPU/controlador no expone ningún método compatible."));
            return GpuControlResult.Fail(_lastStatus);
        }
        finally { Exit(); }
    }

    /// <summary>Escribe el nivel por la interfaz clásica (Maxwell/Pascal). Null si no se aplicó.</summary>
    private GpuControlResult? TrySetFanLevelClassic(uint level)
    {
        var levels = NvApi.CoolerLevels.Create();
        levels.Levels[0].Level = level;
        levels.Levels[0].Policy = CoolerPolicyManual;
        var status = NvApi.SetCoolerLevels(_gpu, 0, ref levels, 1);
        if (status != NvApi.Ok) return null;

        _supportsClassicFanApi = true;
        _fanManualActive = true;
        _lastFanLevel = (int)level;
        _lastFanWriteUtc = DateTime.UtcNow;
        SetStatus(L.Tr("Ventilador fijado al {0}% (NVAPI clásica).", level));
        RaiseLog(GpuLogLevel.Info, L.Tr("[GPU] {0}", _lastStatus));
        return GpuControlResult.Ok(_lastStatus);
    }

    /// <summary>Escribe el nivel por ClientFanCoolers (Turing y posteriores). Null si no se aplicó.</summary>
    private GpuControlResult? TrySetFanLevelClient(uint level)
    {
        var controlStatus = NvApi.ClientFanCoolersGetControl(_gpu, out var control);
        if (controlStatus != NvApi.Ok || control.Count == 0 || control.Entries.Length == 0) return null;

        // Si aún no se ha leído el estado de los enfriadores, se conserva el ID que
        // publica el propio control en lugar de enviar un ID 0 inválido.
        if (_fanCoolerId == 0) _fanCoolerId = control.Entries[0].CoolerId;
        // Una tarjeta puede exponer varios enfriadores: todos siguen la curva, cada uno con su ID.
        for (var i = 0; i < control.Count && i < control.Entries.Length; i++)
        {
            control.Entries[i].Level = level;
            control.Entries[i].ControlMode = FanControlManual;
        }
        if (control.Entries[0].CoolerId == 0) control.Entries[0].CoolerId = _fanCoolerId;
        var setStatus = NvApi.ClientFanCoolersSetControl(_gpu, ref control);
        if (setStatus != NvApi.Ok) return null;

        _supportsClientFanApi = true;
        _fanManualActive = true;
        _lastFanLevel = (int)level;
        _lastFanWriteUtc = DateTime.UtcNow;
        SetStatus(L.Tr("Ventilador fijado al {0}% (NVAPI Client).", level));
        RaiseLog(GpuLogLevel.Info, L.Tr("[GPU] {0}", _lastStatus));
        return GpuControlResult.Ok(_lastStatus);
    }

    /// <summary>Devuelve el ventilador al control automático del controlador.</summary>
    public GpuControlResult SetFanAuto()
    {
        if (!Initialize()) return GpuControlResult.Fail(_faulted ? _faultMessage : _lastStatus);
        if (!TryEnter()) return GpuControlResult.Fail(_faultMessage);

        try
        {
            // La restauración intenta ambas interfaces de forma independiente y decide con
            // el estado real de cada escritura (más abajo): una sondea imprecisa de las
            // lecturas nunca debe evitar un intento de restauración.
            var details = new List<string>();
            var controlStatus = NvApi.ClientFanCoolersGetControl(_gpu, out var control);
            var clientAvailable = controlStatus == NvApi.Ok && control.Count > 0 && control.Entries.Length > 0;

            if (clientAvailable)
            {
                // Devuelve todos los enfriadores expuestos, no solo el primero.
                for (var i = 0; i < control.Count && i < control.Entries.Length; i++)
                {
                    control.Entries[i].Level = 0;
                    control.Entries[i].ControlMode = FanControlAuto;
                }
                var setStatus = NvApi.ClientFanCoolersSetControl(_gpu, ref control);
                if (setStatus != NvApi.Ok) details.Add(L.Tr("clientes: {0}", NvApi.StatusText(setStatus)));
            }
            else
            {
                details.Add(L.Tr("clientes: {0}", NvApi.StatusText(controlStatus)));
            }

            var classicStatus = NvApi.RestoreCoolerSettings(_gpu, new uint[] { 0 }, 1);
            if (classicStatus != NvApi.Ok) details.Add(L.Tr("clásica: {0}", NvApi.StatusText(classicStatus)));

            // El éxito de una escritura no basta si la otra API sigue marcando Manual.
            // Comprueba el modo resultante con la misma interfaz que expuso el control.
            var automatic = false;
            if (clientAvailable)
            {
                var verifyStatus = NvApi.ClientFanCoolersGetControl(_gpu, out var verification);
                if (verifyStatus == NvApi.Ok && verification.Count > 0 && verification.Entries.Length > 0)
                {
                    automatic = true;
                    for (var i = 0; i < verification.Count && i < verification.Entries.Length; i++)
                    {
                        if ((verification.Entries[i].ControlMode & FanControlManual) == 0) continue;
                        automatic = false;
                        break;
                    }
                }
                if (!automatic) details.Add(L.Tr("verificación cliente: {0}", NvApi.StatusText(verifyStatus)));
            }
            else if (classicStatus == NvApi.Ok)
            {
                var coolerStatus = NvApi.GetCoolerSettings(_gpu, NvApi.CoolerTargetAll, out var coolers);
                automatic = coolerStatus != NvApi.Ok;
                if (coolerStatus == NvApi.Ok && coolers.Coolers.Length > 0)
                    automatic = coolers.Coolers.All(c => (c.CurrentPolicy & CoolerPolicyManual) == 0);
                if (!automatic) details.Add(L.Tr("verificación clásica: {0}", NvApi.StatusText(coolerStatus)));
            }
            else if (controlStatus is NvApi.NotSupported or NvApi.FeatureNotSupported
                && classicStatus is NvApi.NotSupported or NvApi.FeatureNotSupported
                && !_fanManualActive)
            {
                // Sin una interfaz manual expuesta no hay un modo Manual propio que restaurar.
                SetStatus(L.Tr("La GPU no expone control manual del ventilador."));
                RaiseLog(GpuLogLevel.Info, L.Tr("[GPU] {0}", _lastStatus));
                return GpuControlResult.Ok(_lastStatus);
            }

            if (automatic)
            {
                _fanManualActive = false;
                _lastFanLevel = -1;
            }
            SetStatus(automatic
                ? L.Tr("Ventilador devuelto al control automático.")
                : L.Tr("No se pudo confirmar el modo automático: {0}", string.Join(" · ", details)));
            RaiseLog(automatic ? GpuLogLevel.Info : GpuLogLevel.Warning, L.Tr("[GPU] {0}", _lastStatus));
            return automatic ? GpuControlResult.Ok(_lastStatus) : GpuControlResult.Fail(_lastStatus);
        }
        finally { Exit(); }
    }

    /// <summary>
    /// Evalúa la curva con la temperatura actual. La curva se implementa en la aplicación
    /// porque NVAPI no expone una API pública de curvas.
    /// </summary>
    public GpuControlResult ApplyFanCurve(GpuFanCurve curve, int temperatureC)
    {
        FanControlTouched = true;
        if (!curve.Enabled || curve.Points.Count == 0)
        {
            _curveSuspended = false;
            return _fanManualActive ? SetFanAuto() : GpuControlResult.Ok(L.Tr("Curva desactivada."));
        }

        if (temperatureC <= 0)
            return GpuControlResult.Fail(L.Tr("Temperatura no disponible; la curva no puede actuar."));

        if (_isLaptop)
        {
            var message = L.Tr("El control manual del ventilador está bloqueado en portátiles: la refrigeración pertenece al sistema térmico OEM compartido CPU/GPU.");
            SetStatus(message);
            return GpuControlResult.Fail(message);
        }

        if (temperatureC >= ThermalEmergencyC)
        {
            _curveSuspended = true;
            SetFanAuto();
            RaiseLog(GpuLogLevel.Error,
                L.Tr("[GPU] Seguridad: {0} °C. Curva detenida y ventilador devuelto al automático.", temperatureC));
            return GpuControlResult.Fail(L.Tr("Temperatura crítica ({0} °C): curva detenida por seguridad.", temperatureC));
        }

        // Puntos ordenados y sin bajadas. La interfaz dibuja esta misma curva.
        var points = FanCurvePolicy.Normalize(curve.Points, _minFanPercent);
        var desired = FanCurvePolicy.PercentAt(points, temperatureC);

        if (temperatureC >= ThermalThrottleC) desired = 100;
        desired = Math.Clamp(desired, _minFanPercent, 100);

        // Si ya está en ese nivel, no hay nada que escribir. A 83 °C el objetivo se queda en 100 %.
        if (_fanManualActive && desired == _lastFanLevel)
        {
            _lastCurveTemperatureC = temperatureC;
            return GpuControlResult.Ok(L.Tr("Curva activa: {0}% a {1} °C.", _lastFanLevel, temperatureC));
        }

        // Histéresis: no movemos el ventilador por 1 °C o un 2 %. La protección a 83 °C
        // escribe siempre, sin esperar.
        var thermal = temperatureC >= ThermalThrottleC;
        if (!thermal && _fanManualActive)
        {
            var smallChange = Math.Abs(desired - _lastFanLevel) < 5
                && _lastCurveTemperatureC != int.MinValue
                && Math.Abs(temperatureC - _lastCurveTemperatureC) < 3;
            var tooSoon = (DateTime.UtcNow - _lastFanWriteUtc).TotalMilliseconds < 3500;
            _lastCurveTemperatureC = temperatureC;
            if (smallChange || tooSoon)
                return GpuControlResult.Ok(L.Tr("Curva activa: {0}% a {1} °C.", _lastFanLevel, temperatureC));
        }

        var result = SetFanLevel(desired);
        if (result.Success) _lastCurveTemperatureC = temperatureC;
        return result;
    }

    /// <summary>
    /// Restaura únicamente los relojes y el voltaje registrados en la línea base. La curva
    /// V/F y el ventilador no se modifican y el respaldo se conserva para restaurarlos después.
    /// </summary>
    public GpuControlResult RestoreClockDefaults()
    {
        if (!Initialize()) return GpuControlResult.Fail(_faulted ? _faultMessage : _lastStatus);
        if (!IsAdministrator())
            return GpuControlResult.Fail(L.Tr("Se necesitan permisos de administrador para restaurar relojes y voltaje."));
        if (!TryEnter()) return GpuControlResult.Fail(_faultMessage);

        try
        {
            var backup = LoadBackup();
            if (backup is null || backup.OriginalDeltas.Count == 0)
                return GpuControlResult.Fail(L.Tr("No hay una línea base válida para restaurar los relojes."));

            var result = RestoreClockValues(backup);
            SetStatus(result.Message);
            RaiseLog(result.Success ? GpuLogLevel.Info : GpuLogLevel.Warning,
                L.Tr("[GPU] Restauración de relojes: {0}", result.Message));
            return result;
        }
        finally { Exit(); }
    }

    /// <summary>Restaura relojes, riel de voltaje y ventilador usando el backup previo.</summary>
    public GpuControlResult RestoreDefaults()
    {
        if (!Initialize()) return GpuControlResult.Fail(_faulted ? _faultMessage : _lastStatus);
        GpuControlResult? fanResult = null;
        GpuControlResult? clockResult = null;

        if (!TryEnter()) return GpuControlResult.Fail(_faultMessage);
        try
        {
            var backup = LoadBackup();
            if (!IsAdministrator())
            {
                var adminMessage = L.Tr("Se necesitan permisos de administrador para restaurar relojes y voltaje.");
                SetStatus(adminMessage);
                return GpuControlResult.Fail(adminMessage);
            }

            if (backup is not null)
            {
                clockResult = RestoreClockValues(backup);

                if (backup.VfDeltas.Length > 0)
                {
                    var vfRestore = RestoreVfCurve();
                    if (!vfRestore.Success)
                    {
                        clockResult = GpuControlResult.Fail(vfRestore.Message);
                    }
                    else if (clockResult?.Success == true)
                    {
                        clockResult = GpuControlResult.Ok(L.Tr("{0} Curva V/F restaurada.", clockResult.Message));
                    }
                }
            }

            fanResult = SetFanAuto();
            _curveSuspended = false;

            var fullyRestored = fanResult.Success && clockResult?.Success != false;
            // Si alguna restauración falla se conserva el respaldo para poder reintentarla.
            // Un respaldo de otro adaptador (o ilegible) nunca se borra desde esta GPU.
            var restoredBackupPath = EffectiveBackupPath;
            if (fullyRestored && backup is not null && File.Exists(restoredBackupPath))
            {
                try { File.Delete(restoredBackupPath); }
                catch (Exception ex)
                {
                    RaiseLog(GpuLogLevel.Warning, L.Tr("[GPU] No se pudo eliminar el respaldo restaurado: {0}", ex.Message));
                }
            }

            var message = $"{fanResult.Message} {clockResult?.Message}".Trim();
            SetStatus(message);
            RaiseLog(fullyRestored ? GpuLogLevel.Info : GpuLogLevel.Warning, L.Tr("[GPU] Restauración: {0}", message));
            return fullyRestored ? GpuControlResult.Ok(message) : GpuControlResult.Fail(message);
        }
        finally { Exit(); }
    }

    /// <summary>Restaura los dominios de reloj y el riel de voltaje desde una línea base válida.</summary>
    private GpuControlResult RestoreClockValues(GpuBackup backup)
    {
        var getStatus = NvApi.GetPstates20(_gpu, out var info);
        if (getStatus != NvApi.Ok)
            return GpuControlResult.Fail(L.Tr("No se pudieron leer los Pstates20 ({0}).", NvApi.StatusText(getStatus)));

        var coreOriginal = backup.OriginalDeltas.TryGetValue("C:0:0", out var c) ? c : 0;
        var memoryOriginal = backup.OriginalDeltas.TryGetValue("C:0:1", out var m) ? m : 0;
        // Si el orden de dominios cambiara, busca el índice real en la lectura actual.
        if (info.Pstates.Length > 0)
        {
            var state = info.Pstates[0];
            for (var i = 0; i < state.Clocks.Length && i < info.ClockCount; i++)
            {
                if (state.Clocks[i].DomainId == ClockDomainGraphics
                    && backup.OriginalDeltas.TryGetValue($"C:0:{i}", out var coreValue))
                    coreOriginal = coreValue;
                if (state.Clocks[i].DomainId is ClockDomainMemory or ClockDomainMemoryLegacy
                    && backup.OriginalDeltas.TryGetValue($"C:0:{i}", out var memoryValue))
                    memoryOriginal = memoryValue;
            }
        }

        var setStatus = WriteClockOffsets(coreOriginal, memoryOriginal);
        var verified = setStatus == NvApi.Ok && VerifyClockOffsets(coreOriginal, memoryOriginal);
        if (!verified)
            return GpuControlResult.Fail(L.Tr("No se pudieron restaurar los relojes ({0}).", NvApi.StatusText(setStatus)));

        if (backup.VoltageRailMask != 0)
        {
            var slot = FirstRailSlot(backup.VoltageRailMask);
            var voltageStatus = NvApi.SetVoltageRailOffsetMicroVolts(
                _gpu, backup.VoltageRailMask, slot, backup.VoltageRailOffsetUv, out var readbackUv);
            if (voltageStatus != NvApi.Ok
                || Math.Abs(readbackUv - backup.VoltageRailOffsetUv) > VoltageToleranceUv)
            {
                var detail = voltageStatus == NvApi.Ok
                    ? L.Tr("lectura {0} µV, esperado {1} µV", readbackUv, backup.VoltageRailOffsetUv)
                    : NvApi.StatusText(voltageStatus);
                return GpuControlResult.Fail(L.Tr("No se pudo restaurar el voltaje ({0}).", detail));
            }
        }

        return GpuControlResult.Ok(L.Tr("Relojes y voltaje restaurados al estado guardado."));
    }

    public void Dispose()
    {
        if (_disposed) return;
        try
        {
            if (_gpu != IntPtr.Zero && FanControlTouched && _fanManualActive && !KeepFanOnDispose)
            {
                var result = SetFanAuto();
                RaiseLog(result.Success ? GpuLogLevel.Info : GpuLogLevel.Warning,
                    L.Tr("[GPU] Cierre de la aplicación: {0}", result.Message));
            }
        }
        catch { }
        finally { _disposed = true; }
        // No llamamos a NvAPI_Unload: otros componentes del proceso pueden seguir usando NVAPI.
    }

    private bool EnsureBackup(
        NvApi.PstatesInfo? info,
        uint railMask,
        int[]? vfDeltas = null,
        int[]? vfBaseFrequencies = null)
    {
        GpuBackup backup;
        var existed = File.Exists(EffectiveBackupPath);
        if (existed)
        {
            // Nunca sobrescribe un respaldo ilegible o perteneciente a otra GPU con el
            // estado ya modificado: sin una línea base válida no se autoriza la escritura.
            var existingBackup = LoadBackup();
            if (existingBackup is null) return false;
            backup = existingBackup;
        }
        else
        {
            backup = new GpuBackup
            {
                GpuName = _gpuName,
                CreatedUtc = DateTime.UtcNow,
                OriginalDeltas = new Dictionary<string, int>()
            };
        }

        var changed = false;
        if (info.HasValue && backup.OriginalDeltas.Count == 0)
        {
            FillClockDeltas(backup, info.Value);
            changed = true;
        }
        if (railMask != 0 && backup.VoltageRailMask == 0)
        {
            backup.VoltageRailMask = railMask;
            var slot = FirstRailSlot(railMask);
            if (slot >= 0 && NvApi.GetVoltageRailOffsetMicroVolts(_gpu, railMask, slot, out var offsetUv) == NvApi.Ok)
                backup.VoltageRailOffsetUv = offsetUv;
            changed = true;
        }
        if (vfDeltas is not null && backup.VfDeltas.Length == 0)
        {
            backup.VfDeltas = vfDeltas;
            changed = true;
        }
        if (vfBaseFrequencies is not null && backup.VfBaseFrequencies.Length == 0)
        {
            backup.VfBaseFrequencies = vfBaseFrequencies;
            changed = true;
        }

        if (existed) return !changed || SaveBackup(backup);
        return EnsureFanBackup(backup);
    }

    private static void FillClockDeltas(GpuBackup backup, NvApi.PstatesInfo info)
    {
        for (var p = 0; p < info.Pstates.Length && p < info.PstateCount; p++)
        {
            var state = info.Pstates[p];
            for (var c = 0; c < state.Clocks.Length && c < info.ClockCount; c++)
                backup.OriginalDeltas[$"C:{p}:{c}"] = state.Clocks[c].FrequencyDelta.Value;
            for (var v = 0; v < state.Voltages.Length && v < info.VoltageCount; v++)
                backup.OriginalDeltas[$"V:{p}:{v}"] = state.Voltages[v].Delta.Value;
        }
    }

    private bool EnsureFanBackup()
    {
        var path = EffectiveBackupPath;
        if (File.Exists(path)) return LoadBackup() is not null;
        return EnsureFanBackup(new GpuBackup
        {
            GpuName = _gpuName,
            CreatedUtc = DateTime.UtcNow,
            OriginalDeltas = new Dictionary<string, int>()
        });
    }

    private bool EnsureFanBackup(GpuBackup backup)
    {
        var status = NvApi.GetCoolerSettings(_gpu, NvApi.CoolerTargetAll, out var coolers);
        if (status == NvApi.Ok && coolers.Coolers.Length > 0)
        {
            var cooler = coolers.Coolers[0];
            backup.FanWasManual = (cooler.CurrentPolicy & CoolerPolicyManual) != 0;
            backup.FanPolicy = cooler.DefaultPolicy;
            backup.FanLevelPercent = cooler.DefaultMinimumLevel;
        }
        if (backup.FanCoolerId == 0) backup.FanCoolerId = _fanCoolerId;
        return SaveBackup(backup);
    }

    private GpuBackup? LoadBackup()
    {
        try
        {
            var path = EffectiveBackupPath;
            if (!File.Exists(path)) return null;
            var backup = JsonSerializer.Deserialize<GpuBackup>(File.ReadAllText(path));
            if (backup is null) return null;
            if (!string.IsNullOrEmpty(backup.GpuName)
                && !string.Equals(backup.GpuName, _gpuName, StringComparison.OrdinalIgnoreCase))
                return null;
            return backup;
        }
        catch { return null; }
    }

    private bool SaveBackup(GpuBackup backup)
    {
        try
        {
            var previousPath = EffectiveBackupPath;
            var path = BackupPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(backup, JsonOptions));
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak", true);
            else File.Move(temp, path);

            // Migra el archivo único heredado solo cuando pertenece a este mismo modelo.
            if (!string.Equals(previousPath, path, StringComparison.OrdinalIgnoreCase)
                && File.Exists(previousPath))
            {
                try
                {
                    var legacy = JsonSerializer.Deserialize<GpuBackup>(File.ReadAllText(previousPath));
                    if (legacy is not null && string.Equals(legacy.GpuName, backup.GpuName, StringComparison.OrdinalIgnoreCase))
                        File.Delete(previousPath);
                }
                catch (Exception ex)
                {
                    RaiseLog(GpuLogLevel.Warning, L.Tr("[GPU] No se pudo retirar el respaldo heredado: {0}", ex.Message));
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            RaiseLog(GpuLogLevel.Warning, L.Tr("[GPU] No se pudo guardar la copia de seguridad: {0}", ex.Message));
            return false;
        }
    }

    private void SetStatus(string message) => _lastStatus = message;

    private void RaiseLog(GpuLogLevel level, string message) => Log?.Invoke(level, message);
}
