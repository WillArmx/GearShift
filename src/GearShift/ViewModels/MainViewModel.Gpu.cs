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
    private GpuSnapshot _gpuStatus = new();
    private string _gpuResultText = "Sin cambios aplicados en esta sesión.";
    private string _gpuVfStatusText = "Activa la curva V/F para leerla desde la GPU.";
    private int _gpuCoreOffsetMhz;
    private int _gpuMemoryOffsetMhz;
    private int _gpuVoltageOffsetMv;
    private int _gpuVfFrequencyOffsetMhz;
    private int _gpuVfMaxVoltageMv;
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

    public string GpuSaveConfirmationText
    {
        get => L.Tr(_gpuSaveConfirmationText);
        private set { _gpuSaveConfirmationText = value; OnPropertyChanged(); }
    }

    /// <summary>Estado de degradación cuando una llamada NVAPI excede su plazo.</summary>
    public string GpuFaultText => _gpuControl.IsFaulted ? L.Tr(_gpuControl.FaultMessage) : "";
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
            OnPropertyChanged(nameof(GpuLiveTemperatureC));
            OnPropertyChanged(nameof(GpuLiveFanPercent));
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
            OnPropertyChanged(nameof(GpuCanControl));
            OnPropertyChanged(nameof(GpuFanControlAvailable));
            OnPropertyChanged(nameof(GpuReadOnlyNoticeVisibility));
            OnPropertyChanged(nameof(GpuLoadText));
            OnPropertyChanged(nameof(GpuVramText));
        }
    }

    public ObservableCollection<GpuFanPoint> GpuFanPoints { get; } = new();
    public ObservableCollection<GpuVfPoint> GpuVfPoints { get; } = new();
    private bool _gpuVfReadFailed;
    public bool GpuVfReadFailed { get => _gpuVfReadFailed; private set { if (_gpuVfReadFailed == value) return; _gpuVfReadFailed = value; OnPropertyChanged(); } }
    public string GpuVfStatusText { get => L.Tr(_gpuVfStatusText); set { _gpuVfStatusText = value; OnPropertyChanged(); } }
    public string GpuNameText => GpuStatus.IsAvailable ? GpuStatus.Name : L.Tr("GPU no detectada");
    public string GpuAvailabilityText => !GpuStatus.IsAvailable
        ? L.Tr("Solo lectura / no disponible")
        : GpuStatus.IsReadOnlyNonNvidia
            ? L.Tr("Solo lectura (DXGI / Windows)")
            : System.IsAdministrator
                ? L.Tr("NVAPI activa · administrador")
                : L.Tr("NVAPI activa · se requiere administrador para aplicar");
    public string GpuTemperatureText => GpuStatus.IsAvailable && GpuStatus.SupportsControl ? $"{GpuStatus.TemperatureC} °C" : "—";
    public string GpuTemperatureValueText => GpuStatus.IsAvailable && GpuStatus.SupportsControl ? GpuStatus.TemperatureC.ToString() : "—";

    /// <summary>Temperatura actual para el marcador vivo del gráfico del ventilador.</summary>
    public double GpuLiveTemperatureC => GpuStatus.IsAvailable && GpuStatus.SupportsControl ? GpuStatus.TemperatureC : double.NaN;

    /// <summary>Porcentaje actual del ventilador para el marcador vivo del gráfico del ventilador.</summary>
    public double GpuLiveFanPercent => GpuStatus.IsAvailable && GpuStatus.SupportsControl ? GpuStatus.FanPercent : double.NaN;

    public string GpuTemperatureStatusText => !GpuStatus.IsAvailable ? L.Tr("Sin datos")
        : GpuStatus.IsReadOnlyNonNvidia ? L.Tr("Solo lectura")
        : GpuStatus.TemperatureC >= 90 ? L.Tr("Crítica")
        : GpuStatus.TemperatureC >= 83 ? L.Tr("Alta")
        : GpuStatus.TemperatureC >= 75 ? L.Tr("Elevada") : L.Tr("Estable");
    public string GpuFanPercentText => GpuStatus.IsAvailable && GpuStatus.SupportsControl ? GpuStatus.FanPercent.ToString() : "—";
    public string GpuFanRpmText => GpuStatus.IsAvailable && GpuStatus.SupportsControl ? $"{GpuStatus.FanRpm:N0} RPM" : (GpuStatus.IsReadOnlyNonNvidia ? "NVAPI" : L.Tr("Sin datos"));
    public string GpuDriverText => !GpuStatus.IsAvailable ? L.Tr("Controlador de GPU no disponible")
        : string.IsNullOrWhiteSpace(GpuStatus.DriverVersion) ? (GpuStatus.SupportsControl ? L.Tr("NVAPI conectada") : "DXGI")
        : L.Tr("Controlador {0}", GpuStatus.DriverVersion);
    public string GpuFanSpeedText => GpuStatus.IsAvailable && GpuStatus.SupportsControl
        ? $"{GpuStatus.FanPercent}% · {GpuStatus.FanRpm:N0} RPM" : "—";
    public string GpuFanCapabilityText => !GpuStatus.IsAvailable || GpuStatus.IsReadOnlyNonNvidia
        ? L.Tr("Control de ventilador exclusivo de NVIDIA NVAPI.")
        : GpuStatus.CanStopFanAtIdle
            ? L.Tr("Esta GPU puede parar el ventilador en reposo: se respeta tu curva.")
            : L.Tr("El controlador exige un giro mínimo del {0}%: se respeta tu curva.", GpuStatus.FanMinimumLevel);
    public string GpuCoreClockText => GpuStatus.IsAvailable && GpuStatus.SupportsControl ? $"{GpuStatus.CoreClockMhz:N0} MHz" : "—";
    public string GpuMemoryClockText => GpuStatus.IsAvailable && GpuStatus.SupportsControl ? $"{GpuStatus.MemoryClockMhz:N0} MHz" : "—";
    public string GpuVoltageText => !GpuStatus.IsAvailable || !GpuStatus.SupportsControl || GpuStatus.VoltageMv <= 0
        ? L.Tr("No soportado") : $"{GpuStatus.VoltageMv:N0} mV";
    public string GpuModeText => GpuStatus.IsAvailable ? L.Tr(GpuStatus.FanMode) : "—";
    public string GpuTelemetryDetail => !string.IsNullOrWhiteSpace(GpuStatus.LastError)
        ? L.Tr(GpuStatus.LastError)
        : GpuStatus.IsReadOnlyNonNvidia
            ? L.Tr("Telemetría DXGI / contadores de Windows (sin NVAPI).")
            : L.Tr("Telemetría NVAPI en tiempo real.");

    public Visibility GpuReadOnlyNoticeVisibility => GpuStatus.IsReadOnlyNonNvidia ? Visibility.Visible : Visibility.Collapsed;
    public string GpuLoadText => GpuStatus.IsReadOnlyNonNvidia && GpuStatus.HasGpuLoadData
        ? $"{GpuStatus.GpuLoadPercent}%" : "—";
    public string GpuVramText => GpuStatus.IsReadOnlyNonNvidia && GpuStatus.HasVramData && GpuStatus.VramTotalMb > 0
        ? $"{GpuStatus.VramUsedMb:N0} / {GpuStatus.VramTotalMb:N0} MB"
        : "—";

    public string GpuResultText { get => L.Tr(_gpuResultText); private set { _gpuResultText = value; OnPropertyChanged(); } }
    public bool GpuCanControl => GpuStatus.IsAvailable && GpuStatus.SupportsControl && !_gpuLaptop;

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
    public bool GpuFanControlAvailable => GpuStatus.IsAvailable && GpuStatus.SupportsControl && !_gpuLaptop;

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
                GpuResultText = L.Tr("Restaura los valores predeterminados antes de cambiar de GPU. Así el motor no puede redirigir una configuración activa a otro adaptador.");
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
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

    /// <summary>
    /// Límite de voltaje máximo de la curva V/F. Cero significa sin límite. Con un valor
    /// positivo, todos los puntos a partir de ese voltaje se aplanan en la curva aplicada
    /// para que la GPU no pida más voltaje (base del undervolt).
    /// </summary>
    public int GpuVfMaxVoltageMv
    {
        get => _gpuVfMaxVoltageMv;
        set
        {
            // El selector ofrece voltajes detectados por la GPU; conserva el valor exacto
            // en vez de redondearlo a pasos arbitrarios de 25 mV.
            var normalized = GpuVfCurveMath.NormalizeMaxVoltage(value);
            if (_gpuVfMaxVoltageMv == normalized) return;
            _gpuVfMaxVoltageMv = normalized;
            Settings.GpuVfMaxVoltageMv = normalized;
            InvalidateGpuVfApplied();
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
        // Se reemplazan las referencias en vez de vaciar los diccionarios: el guardado
        // agrupado puede estar serializando la instantánea en otro hilo.
        if (Settings.GpuVfTargets.Count > 0) Settings.GpuVfTargets = new Dictionary<int, int>();
        if (Settings.GpuVfDeltas.Count > 0) Settings.GpuVfDeltas = new Dictionary<int, int>();
    }

    /// <summary>Guarda los puntos visibles de la curva V/F (rejilla de 25 mV).</summary>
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
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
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
                GpuResultText = L.Tr("Devolviendo el ventilador al modo automático...");
                _ = SetFanAutoAsync(request);
            }
        }
    }


    /// <summary>
    /// Sin motor activo, la UI también debe dejar constancia de una parada térmica; si no,
    /// la curva se reanudaría sola al reiniciar y se saltaría la regla de seguridad.
    /// </summary>
    private void PersistFanCurveSuspension()
    {
        if (!_gpuControl.CurveSuspended || GpuRuntimeState.IsFanCurveSuspended) return;
        GpuRuntimeState.MarkFanCurveSuspended(Settings.GpuFanCurveToken,
            "La curva se detuvo por temperatura crítica. Reactívala desde GearShift para reanudarla.");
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
            AppendLog(L.Tr("[GPU] No se pudo guardar la configuración: {0}", ex.Message), LogLevel.Warning);
        }
    }

    private async Task SetFanAutoAsync(int request)
    {
        try
        {
            var restore = StartGpuWrite(_gpuControl.SetFanAuto);
            if (await Task.WhenAny(restore, Task.Delay(2500)) != restore)
            {
                if (request != Volatile.Read(ref _fanAutoRequest)) return;
                GpuResultText = "El controlador tardó demasiado; no se pudo confirmar el modo automático.";
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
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
            AppendLog(L.Tr("[GPU] {0}", result.Message),
                result.Success ? LogLevel.Info : LogLevel.Warning);
        }
        catch (Exception ex)
        {
            if (request != Volatile.Read(ref _fanAutoRequest)) return;
            GpuResultText = L.Tr("No se pudo devolver el ventilador al automático: {0}", ex.Message);
            AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
        }
    }

    public string GpuCurveStateText => L.Tr(_gpuControl.CurveSuspended
        || (_gpuFanCurveEnabled && GpuRuntimeState.IsFanCurveSuspended)
        ? "Detenida por seguridad · pulsa Aplicar curva para reanudar"
        : _gpuFanCurveEnabled ? "Manual · curva activa" : "Automático · control del controlador");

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

    private int _gpuWrites;
    private bool GpuWriteInProgress => Volatile.Read(ref _gpuWrites) > 0;

    /// <summary>
    /// Escritura NVAPI en segundo plano. Puede ocupar el controlador varios segundos: mientras
    /// dura no se lee telemetría, porque esa espera se tomaría por un controlador bloqueado.
    /// </summary>
    private Task<T> StartGpuWrite<T>(Func<T> write)
    {
        Interlocked.Increment(ref _gpuWrites);
        return Task.Run(() =>
        {
            try { return write(); }
            finally { Interlocked.Decrement(ref _gpuWrites); }
        });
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
        // Mismo identificador: el perfil elegido para el arranque sigue siendo este.
        if (existing is not null) profile.Id = existing.Id;
        // Al quitar el perfil anterior, el desplegable de arranque pierde la selección un momento:
        // no es un cambio del usuario y no debe tocar la protección de arranque.
        _replacingGpuProfile = true;
        try
        {
            if (existing is not null) GpuProfiles.Remove(existing);
            if (index >= 0) GpuProfiles.Insert(index, profile);
            else GpuProfiles.Add(profile);
        }
        finally { _replacingGpuProfile = false; }
        OnPropertyChanged(nameof(GpuStartupSelectedProfileId));

        SelectedGpuProfile = profile;
        GpuProfileName = "";
        PersistGpuProfiles();
        GpuResultText = L.Tr("Perfil «{0}» guardado: {1}.", name, profile.DetailText);
        AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Success);
    }

    public void RemoveGpuProfile(GpuProfile profile)
    {
        if (!GpuProfiles.Remove(profile)) return;
        if (ReferenceEquals(SelectedGpuProfile, profile))
            SelectedGpuProfile = GpuProfiles.FirstOrDefault();
        PersistGpuProfiles();
        GpuResultText = L.Tr("Perfil «{0}» eliminado. Los ajustes activos no cambian.", profile.Name);
        AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Info);
    }

    private void PersistGpuProfiles()
    {
        Settings.GpuProfiles = GpuProfiles.ToList();
        _settingsService.ScheduleSave();
        OnPropertyChanged(nameof(HasGpuProfiles));
        OnPropertyChanged(nameof(GpuStartupStatusText));
    }

    private readonly GpuStartupGuard _gpuStartupGuard = new(AppDataPaths.SharedDirectory);
    private readonly GpuProfileValidationStore _gpuStartupValidation = new(AppDataPaths.SharedDirectory);

    private bool _replacingGpuProfile;

    /// <summary>Identificador del perfil que se aplicará al iniciar Windows (vacío = ninguno).</summary>
    public string GpuStartupSelectedProfileId
    {
        get => Settings.GpuStartupProfileId ?? "";
        set
        {
            var normalized = string.IsNullOrEmpty(value) ? null : value;
            if (_replacingGpuProfile
                || string.Equals(Settings.GpuStartupProfileId, normalized, StringComparison.Ordinal)) return;
            Settings.GpuStartupProfileId = normalized;
            ResetGpuStartupGuard();
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            OnPropertyChanged(nameof(GpuStartupSelectedProfileName));
            OnPropertyChanged(nameof(GpuStartupStatusText));
        }
    }

    /// <summary>
    /// El usuario vuelve a habilitar el arranque: se olvidan el bloqueo y las incidencias
    /// anteriores, y el perfil queda ligado a la GPU y al controlador actuales.
    /// </summary>
    private void ResetGpuStartupGuard()
    {
        _gpuStartupGuard.ClearStaleMarker();
        _gpuStartupGuard.ResetIncidents();
        var known = Settings.GpuStartupProfileId is not null && GpuStatus.IsAvailable && GpuStatus.SupportsControl;
        Settings.GpuStartupGpuId = known ? GpuStatus.Name : null;
        Settings.GpuStartupDriverVersion = known ? GpuStatus.DriverVersion : null;
    }

    /// <summary>Nombre del perfil seleccionado para el arranque, para mostrarlo en la interfaz.</summary>
    public string GpuStartupSelectedProfileName
    {
        get
        {
            if (string.IsNullOrEmpty(Settings.GpuStartupProfileId)) return L.Tr("Sin perfil");
            return GpuProfiles.FirstOrDefault(p => p.Id == Settings.GpuStartupProfileId)?.Name ?? L.Tr("(desconocido)");
        }
    }

    /// <summary>Estado del arranque automático de GPU: listo, desactivado tras un cierre inesperado, etc.</summary>
    public string GpuStartupStatusText
    {
        get
        {
            if (_gpuStartupGuard.IsSafeMode)
                return L.Tr("Modo seguro: GearShift no escribe en la GPU esta sesión.");
            // Con la opción activa, el marcador es solo la ventana de estabilidad en curso.
            if (_gpuStartupGuard.IsBlocked && !GpuApplyOnStartup)
            {
                var name = _gpuStartupGuard.BlockedProfileId is { } id
                    && GpuProfiles.FirstOrDefault(p => p.Id == id) is { } p
                    ? p.Name : _gpuStartupGuard.BlockedProfileId ?? "";
                return L.Tr("Desactivado tras un cierre inesperado: el perfil \"{0}\" no se aplicará al arrancar. Vuelve a seleccionarlo y aplícalo para validarlo.", name);
            }
            if (_gpuStartupGuard.StartupDisabledByIncidents)
                return L.Tr("Desactivado por inestabilidad del controlador (dos incidencias). Vuelve a validar el perfil.");
            if (!GpuApplyOnStartup)
                return L.Tr("Desactivado: la personalización de GPU no se aplica al arrancar.");
            if (string.IsNullOrEmpty(Settings.GpuStartupProfileId))
                return L.Tr("Sin perfil seleccionado: elige el perfil que se aplicará al arrancar.");
            return L.Tr("Listo: se aplicará el perfil \"{0}\" al arrancar.", GpuStartupSelectedProfileName);
        }
    }

    /// <summary>Marca de agua mostrada cuando no hay perfil seleccionado para el arranque.</summary>
    public string GpuStartupNoProfileText => L.Tr("Sin perfil");

    /// <summary>Estado de validación del perfil seleccionado para el arranque.</summary>
    public string GpuStartupValidationText
    {
        get
        {
            var profileId = Settings.GpuStartupProfileId;
            if (string.IsNullOrEmpty(profileId))
                return L.Tr("Sin perfil seleccionado para validar.");
            var profile = GpuProfiles.FirstOrDefault(p => p.Id == profileId);
            if (profile is null)
                return L.Tr("Perfil no encontrado: elige otro perfil para el arranque.");
            var validated = _gpuStartupValidation.IsValidated(
                profile.Id, GpuStatus.Name, GpuStatus.DriverVersion, profile.ComputeFingerprint());
            return validated
                ? L.Tr("Validado: el perfil puede aplicarse al arrancar.")
                : L.Tr("Pendiente de validación: aplica el perfil y espera 120 s sin incidencias.");
        }
    }

    /// <summary>Notifica que el estado de arranque puede haber cambiado (se llama desde la UI al cargar la página).</summary>
    public void RefreshGpuStartupStatus() => OnPropertyChanged(nameof(GpuStartupStatusText));

    /// <summary>Puede activarse el bypass de modo seguro esta sesión.</summary>
    public bool GpuStartupCanBypassSafeMode => _gpuStartupGuard.IsSafeMode && !_gpuStartupGuard.BypassSafeModeActive;

    /// <summary>El bypass de modo seguro está activo esta sesión.</summary>
    public bool GpuStartupBypassActive => _gpuStartupGuard.BypassSafeModeActive;

    /// <summary>Activa el bypass manual de modo seguro para esta sesión (permite escrituras de GPU a pesar de estar en modo seguro).</summary>
    public void GpuStartupBypassSafeMode()
    {
        _gpuStartupGuard.BypassSafeMode();
        OnPropertyChanged(nameof(GpuStartupStatusText));
        OnPropertyChanged(nameof(GpuStartupCanBypassSafeMode));
        OnPropertyChanged(nameof(GpuStartupBypassActive));
    }

    /// <summary>
    /// Carga un perfil en el editor y lo aplica con las mismas rutinas que los botones de
    /// «Aplicar», de modo que el motor lo reaplica al iniciar Windows.
    /// </summary>
    public async Task ApplyGpuProfileAsync(GpuProfile profile)
    {
        if (IsBusy) return;

        GpuFanPoints.Clear();
        foreach (var point in FanCurvePolicy.ToFixedPoints(profile.FanPoints, FixedFanPointCount))
            GpuFanPoints.Add(point);
        GpuCoreOffsetMhz = profile.CoreOffsetMhz;
        GpuMemoryOffsetMhz = profile.MemoryOffsetMhz;
        GpuVoltageOffsetMv = profile.VoltageOffsetMv;

        AppendLog(L.Tr("[GPU] Aplicando el perfil «{0}»: {1}.", profile.Name, profile.DetailText), LogLevel.Info);
        GpuResultText = L.Tr("Aplicando el perfil «{0}»...", profile.Name);
        var applied = true;

        if (profile.FanCurveEnabled && profile.FanPoints.Count >= 2 && GpuFanControlAvailable)
        {
            if (!_gpuFanCurveEnabled) GpuFanCurveEnabled = true;
            applied = await ApplyFanCurveNowAsync();
        }
        else if (_gpuFanCurveEnabled)
        {
            applied = await RevertGpuFanCurveAsync();
        }
        var failure = applied ? "" : GpuResultText;

        if (profile.CoreOffsetMhz != 0 || profile.MemoryOffsetMhz != 0 || profile.VoltageOffsetMv != 0)
            applied &= await ApplyGpuSettingsAsync();
        else if (Settings.GpuTuningApplied)
            applied &= await RevertGpuClockSettingsAsync();

        if (!applied)
        {
            // Se conserva el motivo que dio el controlador; un perfil a medias no se valida.
            if (failure.Length == 0) failure = GpuResultText;
            _gpuStartupValidation.CancelPending();
            GpuResultText = L.Tr("El perfil «{0}» no se aplicó por completo: {1}", profile.Name, failure);
            StatusText = GpuResultText;
            AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
            return;
        }

        StatusText = L.Tr("Perfil «{0}» aplicado.", profile.Name);
        GpuResultText = StatusText;
        OnPropertyChanged(nameof(SelectedGpuProfileDetail));
        // El perfil queda en validación pendiente: solo podrá activarse para el arranque
        // después de sobrevivir a la ventana de estabilidad sin incidencias.
        _gpuStartupValidation.StartValidation(
            profile.Id,
            GpuStatus.Name,
            GpuStatus.DriverVersion,
            profile.ComputeFingerprint());
        OnPropertyChanged(nameof(GpuStartupValidationText));
        OnPropertyChanged(nameof(GpuStartupStatusText));
    }

    // ---------- Configuración ----------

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
                AppendLog(L.Tr("[GPU] {0}", _gpuControl.FaultMessage), LogLevel.Warning);
                return;
            }
            if (!initialized)
            {
                AppendLog(L.Tr("[GPU] {0}", _gpuControl.Status), LogLevel.Warning);
                // En AMD/Intel no hay NVAPI; GetSnapshot sigue ofreciendo telemetría de
                // solo lectura para que la página GPU no se quede vacía.
                var (fallbackRead, fallback) = await WaitWithTimeout(
                    Task.Run(_gpuControl.GetSnapshot), GpuReadTimeoutMs);
                if (fallbackRead) GpuStatus = fallback ?? new GpuSnapshot();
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
                AppendLog(L.Tr("[GPU] {0}", _gpuControl.FaultMessage), LogLevel.Warning);
                return;
            }
            GpuStatus = snapshot ?? new GpuSnapshot();
            AppendLog(L.Tr("[GPU] NVAPI detectó {0}. Temperatura {1} °C.", GpuStatus.Name, GpuStatus.TemperatureC),
                LogLevel.Success);

            // Si la sesión anterior terminó con el ventilador en manual (por ejemplo, modo
            // portátil sin motor), se devuelve al automático antes de permitir otra curva.
            if (!_gpuFanCurveEnabled && Settings.GpuFanManualActive)
            {
                var (restored, auto) = await WaitWithTimeout(
                    StartGpuWrite(_gpuControl.SetFanAuto), GpuWriteTimeoutMs);
                if (restored && auto is { Success: true })
                {
                    Settings.GpuFanManualActive = false;
                    _settingsService.ScheduleSave();
                    AppendLog("[GPU] Ventilador devuelto al automático al iniciar (sesión anterior sin motor).");
                }
                else
                {
                    AppendLog("[GPU] No se pudo confirmar el modo automático al iniciar; se reintentará.",
                        LogLevel.Warning);
                }
            }

            // Si el usuario dejó la curva V/F en modo manual, se lee para que la página
            // muestre los puntos reales sin tener que pulsar «Cargar curva» otra vez.
            if (_gpuVfEnabled) await LoadGpuVfCurveAsync();
        }
        catch (Exception ex)
        {
            AppendLog(L.Tr("[GPU] Error al inicializar NVAPI: {0}", ex.Message), LogLevel.Warning);
        }
    }

    /// <summary>Lee telemetría GPU en segundo plano sin bloquear la interfaz.</summary>
    public async Task RefreshGpuAsync()
    {
        if (_gpuRefreshRunning || GpuWriteInProgress) return;
        _gpuRefreshRunning = true;
        try
        {
            var (completed, snapshot) = await WaitWithTimeout(
                Task.Run(_gpuControl.GetSnapshot), GpuReadTimeoutMs);
            if (!completed)
            {
                if (GpuWriteInProgress) return; // la lectura esperaba a una escritura que empezó después
                MarkGpuFault("NVAPI tardó demasiado en responder; se detuvieron las lecturas.");
                GpuStatus = new GpuSnapshot { LastError = _gpuControl.FaultMessage };
                AppendLog(L.Tr("[GPU] {0}", _gpuControl.FaultMessage), LogLevel.Warning);
                return;
            }
            GpuStatus = snapshot ?? new GpuSnapshot();
            OnPropertyChanged(nameof(GpuCurveStateText));
        }
        catch (Exception ex)
        {
            AppendLog(L.Tr("[GPU] Error al leer telemetría: {0}", ex.Message), LogLevel.Warning);
        }
        finally { _gpuRefreshRunning = false; }
    }

    /// <summary>Llamada periódica de la ventana: mantiene viva la curva aunque cambie de página.</summary>
    public async Task TickGpuAsync()
    {
        if (!_gpuControl.IsAvailable && !GpuStatus.IsAvailable) return;
        if (GpuWriteInProgress) return;
        await RefreshGpuAsync();

        // Con el motor activo, la curva la mantiene el proceso independiente aunque la UI
        // esté cerrada. La ventana solo escribe si el motor no está disponible (respaldo).
        if (_engineLauncher.IsRunning) return;

        if (!_gpuFanCurveEnabled || _gpuControl.CurveSuspended
            || !GpuStatus.IsAvailable || GpuStatus.TemperatureC <= 0) return;

        // Un tic y "Aplicar desplazamientos" pueden pedir el mismo ventilador a la vez.
        // Solo una escritura NVAPI debe estar en vuelo. Si el controlador se cuelga, el
        // temporizador no debe quedarse atrapado: se avisa y se libera en cuanto termine.
        if (GpuWriteInProgress || Interlocked.Exchange(ref _fanApplyRunning, 1) == 1) return;
        var releaseNow = true;
        try
        {
            var curve = BuildFanCurve();
            var apply = Task.Run(() => _gpuControl.ApplyFanCurve(curve, GpuStatus.TemperatureC));
            if (await Task.WhenAny(apply, Task.Delay(2500)) != apply)
            {
                GpuResultText = "El controlador no respondió; se reintentará en el próximo ciclo.";
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
                OnPropertyChanged(nameof(GpuCurveStateText));
                releaseNow = false;
                _ = apply.ContinueWith(t =>
                {
                    Volatile.Write(ref _fanApplyRunning, 0);
                    if (t.IsFaulted)
                        AppendLog(L.Tr("[GPU] {0}", t.Exception?.GetBaseException().Message), LogLevel.Warning);
                }, TaskScheduler.Default);
                return;
            }

            var result = await apply;
            PersistFanCurveSuspension();
            GpuResultText = result.Message;
            if (!result.Success) AppendLog(L.Tr("[GPU] {0}", result.Message), LogLevel.Warning);
            OnPropertyChanged(nameof(GpuCurveStateText));
        }
        catch (Exception ex)
        {
            GpuResultText = L.Tr("No se pudo aplicar la curva del ventilador: {0}", ex.Message);
            AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
        }
        finally
        {
            if (releaseNow) Volatile.Write(ref _fanApplyRunning, 0);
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

    /// <summary>La curva del ventilador usa una cantidad fija de puntos; nunca más, nunca menos.</summary>
    private const int FixedFanPointCount = 6;

    /// <summary>Garantiza exactamente <see cref="FixedFanPointCount"/> puntos de ventilador, ordenados y monótonos.</summary>
    private void EnsureFixedFanPoints()
    {
        var converted = FanCurvePolicy.ToFixedPoints(GpuFanPoints, FixedFanPointCount);
        GpuFanPoints.Clear();
        foreach (var point in converted) GpuFanPoints.Add(point);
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
    public async Task<bool> ApplyFanCurveNowAsync()
    {
        SyncFanPoints();
        if (Interlocked.Exchange(ref _fanApplyRunning, 1) == 1)
        {
            GpuResultText = "Hay otra escritura del ventilador en curso; inténtalo de nuevo.";
            return false;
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
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
                return false;
            }

            var curve = BuildFanCurve();
            curve.Enabled = true;
            var apply = Task.Run(() => _gpuControl.ApplyFanCurve(curve, temperature));
            var (completed, result) = await WaitWithTimeout(apply, 2500);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al aplicar la curva del ventilador.");
                GpuResultText = "El controlador no respondió; se reintentará en el próximo ciclo.";
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
                releaseNow = false;
                _ = apply.ContinueWith(_ => Volatile.Write(ref _fanApplyRunning, 0), TaskScheduler.Default);
                return false;
            }

            PersistFanCurveSuspension();
            if (result is not { Success: true })
            {
                GpuResultText = result?.Message ?? "No se pudo aplicar la curva del ventilador.";
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
                return false;
            }

            // Aplicar manualmente también reanuda una curva detenida por temperatura crítica.
            GpuRuntimeState.ClearFanCurveSuspension();
            Settings.GpuFanCurveToken++;
            Settings.GpuFanManualActive = true;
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
            AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Info);
            return true;
        }
        catch (Exception ex)
        {
            GpuResultText = L.Tr("No se pudo aplicar la curva del ventilador: {0}", ex.Message);
            AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
            return false;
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
        GpuVfReadFailed = curve.Count == 0;
        GpuVfStatusText = curve.Count > 0
            ? L.Tr("Curva lista: {0} puntos. Arrastra un punto o usa el editor preciso; se guarda al aplicar.", curve.Count)
            : L.Tr("No se pudo leer la curva V/F. {0}", L.Tr(_gpuControl.VfCurveReadStatus));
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
                GpuVfReadFailed = false;
                GpuVfStatusText = "Activa el modo Manual para editar la curva V/F.";
                return;
            }

            GpuVfStatusText = "Leyendo la curva V/F de la GPU...";
            var (read, curve) = await WaitWithTimeout(
                Task.Run(ReadGpuVfCurve), GpuReadTimeoutMs);
            if (!read)
            {
                MarkGpuFault("El controlador no respondió al leer la curva V/F.");
                GpuVfReadFailed = true;
                GpuVfStatusText = _gpuControl.FaultMessage;
                return;
            }

            var points = curve ?? Array.Empty<GpuVfPoint>();
            if (points.Count == 0)
            {
                GpuVfReadFailed = true;
                GpuVfStatusText = L.Tr("No se pudo leer la curva V/F. {0}", L.Tr(_gpuControl.VfCurveReadStatus));
                AppendLog(L.Tr("[GPU] {0}", GpuVfStatusText), LogLevel.Warning);
                return;
            }

            SetGpuVfCurve(points);
            GpuVfReadFailed = false;
            GpuVfStatusText = Settings.GpuVfApplied
                ? L.Tr("Curva activa mantenida por el motor: {0} puntos. Edita y pulsa «Aplicar curva V/F».", points.Count)
                : L.Tr("Curva leída: {0} puntos. Ajusta y pulsa «Aplicar curva V/F».", points.Count);
        }
        catch (Exception ex)
        {
            GpuVfReadFailed = true;
            GpuVfStatusText = L.Tr("Error al leer la curva V/F: {0}", ex.Message);
            AppendLog(L.Tr("[GPU] {0}", GpuVfStatusText), LogLevel.Warning);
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
            var apply = StartGpuWrite(() => _gpuControl.SetVfCurveDeltas(
                new Dictionary<int, int>(Settings.GpuVfDeltas)));
            var (applied, result) = await WaitWithTimeout(apply, GpuWriteTimeoutMs);
            if (!applied)
            {
                MarkGpuFault("El controlador no respondió al reaplicar la curva V/F guardada.");
                GpuVfStatusText = "La curva guardada no se pudo reaplicar; se muestra la curva actual.";
                AppendLog(L.Tr("[GPU] {0}", GpuVfStatusText), LogLevel.Warning);
            }
            else if (result is { Success: true })
            {
                // Si el usuario ya apagó la curva o restauró la GPU mientras se reaplicaba,
                // no se debe marcar como aplicada una curva que ya no está activa.
                if (request != Volatile.Read(ref _vfToggleRequest)) return;
                Settings.GpuVfApplied = true;
                _settingsService.ScheduleSave();
                GpuVfStatusText = L.Tr("Curva guardada reaplicada. {0}", result.Message);
            }
            else
            {
                GpuVfStatusText = L.Tr("No se pudo reaplicar la curva guardada. {0}", result?.Message);
                AppendLog(L.Tr("[GPU] {0}", GpuVfStatusText), LogLevel.Warning);
            }
        }

        if (request != Volatile.Read(ref _vfToggleRequest)) return;
        var (read, curve) = await WaitWithTimeout(
            Task.Run(ReadGpuVfCurve), GpuReadTimeoutMs);
        if (!read)
        {
            MarkGpuFault("El controlador no respondió al leer la curva V/F.");
            GpuVfStatusText = "El controlador no respondió al leer la curva V/F. Se reintentará al reactivar.";
            AppendLog(L.Tr("[GPU] {0}", GpuVfStatusText), LogLevel.Warning);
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

        var restore = StartGpuWrite(_gpuControl.RestoreVfCurve);
        var (completed, result) = await WaitWithTimeout(restore, GpuWriteTimeoutMs);
        if (request != Volatile.Read(ref _vfToggleRequest)) return;
        if (!completed)
        {
            MarkGpuFault("El controlador no respondió al restaurar la curva V/F.");
            GpuVfStatusText = "El controlador no respondió; la curva V/F puede seguir aplicada.";
            AppendLog(L.Tr("[GPU] {0}", GpuVfStatusText), LogLevel.Warning);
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
        GpuVfStatusText = L.Tr("No se pudo confirmar la restauración de la curva V/F: {0}", result?.Message);
        AppendLog(L.Tr("[GPU] {0}", GpuVfStatusText), LogLevel.Warning);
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

    /// <summary>Escribe y verifica los puntos editados de la curva V/F. Devuelve si se aplicó.</summary>
    public async Task<bool> ApplyGpuVfCurveAsync(IReadOnlyDictionary<int, int> targets)
    {
        if (IsBusy) return false;
        IsBusy = true;
        StatusText = "Aplicando curva V/F...";
        try
        {
            var (completed, result) = await WaitWithTimeout(
                StartGpuWrite(() => _gpuControl.SetVfCurveTargets(targets)), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al escribir la curva V/F.");
                GpuVfStatusText = "El controlador no respondió al aplicar la curva V/F.";
                GpuResultText = GpuVfStatusText;
                AppendLog(L.Tr("[GPU] {0}", GpuVfStatusText), LogLevel.Error);
                StatusText = GpuVfStatusText;
                return false;
            }

            if (result is null) return false;
            GpuVfStatusText = result.Message;
            GpuResultText = result.Message;
            AppendLog(L.Tr("[GPU] {0}", result.Message), result.Success ? LogLevel.Success : LogLevel.Error);
            StatusText = result.Message;
            if (!result.Success) return false;

            SaveGpuVfCurve(targets);
            ShowGpuConfirmation("Curva V/F aplicada y guardada");
            return true;
        }
        catch (Exception ex)
        {
            GpuVfStatusText = L.Tr("Error al aplicar la curva V/F: {0}", ex.Message);
            AppendLog(L.Tr("[GPU] {0}", GpuVfStatusText), LogLevel.Error);
            StatusText = GpuVfStatusText;
            return false;
        }
        finally { IsBusy = false; }
    }

    public async Task<bool> ApplyGpuSettingsAsync()
    {
        if (IsBusy) return false;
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
                StartGpuWrite(() => _gpuControl.SetClockSettings(offsets)), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al aplicar relojes/voltaje.");
                GpuResultText = _gpuControl.FaultMessage;
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
                StatusText = GpuResultText;
                return false;
            }
            if (result is null) return false;
            GpuResultText = result.Message;
            AppendLog(L.Tr("[GPU] {0}", result.Message), result.Success ? LogLevel.Success : LogLevel.Error);
            if (result.Success)
            {
                // En GPU sin riel de voltaje (Maxwell/Pascal) el servicio aplica solo los
                // relojes; se registra el voltaje realmente aplicado para que el motor no
                // intente reaplicar un voltaje que esta GPU no admite.
                var voltageApplied = result.VoltageOffsetAppliedMv ?? offsets.VoltageOffsetMv;
                // El controlador puede recortar los relojes: se guarda y se muestra lo que quedó activo.
                var coreApplied = result.CoreOffsetAppliedMhz ?? offsets.CoreOffsetMhz;
                var memoryApplied = result.MemoryOffsetAppliedMhz ?? offsets.MemoryOffsetMhz;
                GpuCoreOffsetMhz = coreApplied;
                GpuMemoryOffsetMhz = memoryApplied;
                RecordGpuTuningApplied(coreApplied, memoryApplied, voltageApplied);
                // La confirmación no debe afirmar que el voltaje se aplicó cuando esta
                // GPU/controlador no lo admite.
                ShowGpuConfirmation(offsets.VoltageOffsetMv != 0 && voltageApplied == 0
                    ? "Relojes aplicados; voltaje no configurable en esta GPU"
                    : "Relojes y voltaje aplicados");
            }

            await RefreshGpuAsync();
            StatusText = GpuResultText;
            return result.Success;
        }
        catch (Exception ex)
        {
            GpuResultText = L.Tr("Error al aplicar los ajustes de GPU: {0}", ex.Message);
            AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
            StatusText = GpuResultText;
            return false;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Devuelve el ventilador al control automático sin alterar la curva V/F.</summary>
    public async Task<bool> RevertGpuFanCurveAsync()
    {
        if (IsBusy) return false;
        IsBusy = true;
        StatusText = "Restaurando el ventilador...";
        var fanReserved = await ReserveFanWritesAsync();
        try
        {
            var (completed, result) = await WaitWithTimeout(
                StartGpuWrite(_gpuControl.SetFanAuto), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al restaurar el ventilador.");
                GpuResultText = _gpuControl.FaultMessage;
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
                StatusText = GpuResultText;
                return false;
            }
            if (result is not { Success: true })
            {
                GpuResultText = result?.Message ?? "No se pudo restaurar el ventilador.";
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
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
            AppendLog(L.Tr("[GPU] {0}", result.Message), LogLevel.Success);
            await RefreshGpuAsync();
            return true;
        }
        catch (Exception ex)
        {
            GpuResultText = L.Tr("Error al restaurar el ventilador: {0}", ex.Message);
            AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
            StatusText = GpuResultText;
            return false;
        }
        finally
        {
            if (fanReserved) Volatile.Write(ref _fanApplyRunning, 0);
            IsBusy = false;
        }
    }

    /// <summary>
    /// El tic de la curva también corre con la ventana ocupada: se reserva el ventilador para que
    /// no vuelva a ponerlo en manual mientras se restaura. Con un controlador colgado no se espera más.
    /// </summary>
    private async Task<bool> ReserveFanWritesAsync()
    {
        for (var i = 0; i < 30; i++)
        {
            if (Interlocked.Exchange(ref _fanApplyRunning, 1) == 0) return true;
            await Task.Delay(100);
        }
        return false;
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
                StartGpuWrite(_gpuControl.RestoreVfCurve), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al restaurar la curva V/F.");
                GpuResultText = _gpuControl.FaultMessage;
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
                StatusText = GpuResultText;
                return false;
            }
            if (result is not { Success: true })
            {
                GpuResultText = result?.Message ?? "No se pudo restaurar la curva V/F.";
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
                StatusText = GpuResultText;
                return false;
            }

            // Keep V/F enabled (manual mode) but restore factory curve by clearing targets/deltas.
            // Se guarda ya: la GPU tiene la curva de fábrica aunque falle el paso de la memoria.
            Settings.GpuVfApplied = false;
            Settings.GpuVfTargets = new Dictionary<int, int>();
            Settings.GpuVfDeltas = new Dictionary<int, int>();
            Settings.GpuVfManualEdited = false;
            GpuVfMaxVoltageMv = 0;
            GpuVfFrequencyOffsetMhz = 0;
            _settingsService.ScheduleSave();

            // Reset también borra el desplazamiento de memoria (es el único control de reset de la
            // curva V/F): se escribe 0 en la GPU conservando núcleo y voltaje.
            if (Settings.GpuTuningApplied && Settings.GpuAppliedMemoryOffsetMhz != 0)
            {
                var clocks = new GpuClockSettings
                {
                    CoreOffsetMhz = Settings.GpuAppliedCoreOffsetMhz,
                    VoltageOffsetMv = Settings.GpuAppliedVoltageOffsetMv
                };
                var (written, memory) = await WaitWithTimeout(
                    StartGpuWrite(() => _gpuControl.SetClockSettings(clocks)), GpuWriteTimeoutMs);
                if (!written) MarkGpuFault("El controlador no respondió al aplicar relojes/voltaje.");
                if (memory is not { Success: true })
                {
                    GpuResultText = L.Tr("La curva V/F se restauró, pero la memoria sigue con su desplazamiento: {0}",
                        memory?.Message ?? _gpuControl.FaultMessage);
                    GpuVfStatusText = GpuResultText;
                    AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
                    StatusText = GpuResultText;
                    GpuVfCurveUpdated?.Invoke();
                    return false;
                }
                RecordGpuTuningApplied(clocks.CoreOffsetMhz, 0, clocks.VoltageOffsetMv);
                Settings.GpuTuningApplied = clocks.CoreOffsetMhz != 0 || clocks.VoltageOffsetMv != 0;
            }

            GpuMemoryOffsetMhz = 0;
            _settingsService.ScheduleSave();

            var (read, curve) = await WaitWithTimeout(Task.Run(ReadGpuVfCurve), GpuReadTimeoutMs);
            if (read && curve is not null) SetGpuVfCurve(curve);
            else GpuVfCurveUpdated?.Invoke();

            GpuResultText = result.Message;
            GpuVfStatusText = "Curva V/F restaurada a valores de fábrica. Modo manual mantenido.";
            StatusText = GpuResultText;
            ShowGpuConfirmation("Curva V/F restaurada a fábrica");
            AppendLog(L.Tr("[GPU] {0}", result.Message), LogLevel.Success);
            await RefreshGpuAsync();
            return true;
        }
        catch (Exception ex)
        {
            GpuResultText = L.Tr("Error al restaurar la curva V/F: {0}", ex.Message);
            AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
            StatusText = GpuResultText;
            return false;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Restituye relojes y voltaje sin modificar la curva V/F ni el ventilador.</summary>
    public async Task<bool> RevertGpuClockSettingsAsync()
    {
        if (IsBusy) return false;
        if (!Settings.GpuTuningApplied
            && _gpuCoreOffsetMhz == 0
            && _gpuMemoryOffsetMhz == 0
            && _gpuVoltageOffsetMv == 0)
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
                StartGpuWrite(_gpuControl.RestoreClockDefaults), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al restaurar los relojes y el voltaje.");
                GpuResultText = _gpuControl.FaultMessage;
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
                StatusText = GpuResultText;
                return false;
            }
            if (result is not { Success: true })
            {
                GpuResultText = result?.Message ?? "No se pudieron restaurar los relojes y el voltaje.";
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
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
            AppendLog(L.Tr("[GPU] {0}", result.Message), LogLevel.Success);
            await RefreshGpuAsync();
            return true;
        }
        catch (Exception ex)
        {
            GpuResultText = L.Tr("Error al restaurar los relojes y el voltaje: {0}", ex.Message);
            AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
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
        var fanReserved = await ReserveFanWritesAsync();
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
                GpuResultText = L.Tr("No hay una línea base válida para esta GPU: los ajustes aplicados no se pueden restaurar. No se borrará el estado persistente ni se afirmará que se restauró.");
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
                StatusText = GpuResultText;
                return GpuUndoOutcome.NoBaseline;
            }

            // Cancela cualquier activación/restauración en segundo plano pendiente para que
            // no reaplique la curva o el ventilador después de restaurar los valores de fábrica.
            Interlocked.Increment(ref _vfToggleRequest);
            Interlocked.Increment(ref _fanAutoRequest);

            var (completed, result) = await WaitWithTimeout(
                StartGpuWrite(() => _gpuControl.RestoreDefaults()), GpuWriteTimeoutMs);
            if (!completed)
            {
                MarkGpuFault("El controlador no respondió al restaurar los valores GPU.");
                GpuResultText = _gpuControl.FaultMessage;
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
                StatusText = GpuResultText;
                return GpuUndoOutcome.Failed;
            }
            if (result is not { Success: true })
            {
                // Los indicadores persistentes solo se limpian tras una restauración completa.
                GpuResultText = L.Tr("No se restauraron todos los valores GPU: {0}",
                    result?.Message ?? L.Tr("sin respuesta del controlador"));
                GpuVfStatusText = GpuResultText;
                AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Warning);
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
            Settings.GpuVfManualEdited = false;
            // Los límites de la curva V/F también vuelven a sus valores por defecto.
            GpuVfFrequencyOffsetMhz = 0;
            GpuVfMaxVoltageMv = 0;
            ClearGpuAppliedState();
            GpuVfPoints.Clear();
            _settingsService.ScheduleSave();
            OnPropertyChanged(nameof(GpuFanCurveEnabled));
            OnPropertyChanged(nameof(GpuVfEnabled));
            OnPropertyChanged(nameof(GpuVfCurveVisible));
            OnPropertyChanged(nameof(GpuCurveStateText));
            GpuVfCurveUpdated?.Invoke();
            GpuResultText = result.Message;
            GpuVfStatusText = "Curva V/F restaurada al estado guardado.";
            AppendLog(L.Tr("[GPU] Restauración: {0}", result.Message), LogLevel.Success);
            await RefreshGpuAsync();
            StatusText = GpuResultText;
            return GpuUndoOutcome.Restored;
        }
        catch (Exception ex)
        {
            GpuResultText = L.Tr("Error al restaurar la GPU: {0}", ex.Message);
            AppendLog(L.Tr("[GPU] {0}", GpuResultText), LogLevel.Error);
            StatusText = GpuResultText;
            return GpuUndoOutcome.Failed;
        }
        finally
        {
            if (fanReserved) Volatile.Write(ref _fanApplyRunning, 0);
            IsBusy = false;
        }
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

}
