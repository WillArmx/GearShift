using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GearShift.Models;

/// <summary>Telemetría leída de la GPU NVIDIA en un instante concreto.</summary>
public sealed class GpuSnapshot
{
    public bool IsAvailable { get; init; }
    public bool SupportsControl { get; init; } = true;
    public bool IsReadOnlyNonNvidia => IsAvailable && !SupportsControl;
    public string Name { get; init; } = "No detectada";
    public string DriverVersion { get; init; } = "";
    public int TemperatureC { get; init; }
    public int FanPercent { get; init; }
    public int FanRpm { get; init; }
    public int GpuLoadPercent { get; init; }
    public int VramUsedMb { get; init; }
    public int VramTotalMb { get; init; }

    /// <summary>Nivel mínimo que el controlador admite para el ventilador (0 = parada en reposo).</summary>
    public int FanMinimumLevel { get; init; } = 30;

    /// <summary>El controlador permite apagar el ventilador en reposo.</summary>
    public bool CanStopFanAtIdle => FanMinimumLevel <= 0;
    public int CoreClockMhz { get; init; }
    public int MemoryClockMhz { get; init; }
    public int VoltageMv { get; init; }
    public string FanMode { get; init; } = "Automático";
    public bool FanIsManual { get; init; }
    public string LastError { get; init; } = "";
}

/// <summary>Desplazamientos (- undervolt / + overclock) aplicados a los estados P0.</summary>
public sealed class GpuClockSettings
{
    public int CoreOffsetMhz { get; set; }
    public int MemoryOffsetMhz { get; set; }
    public int VoltageOffsetMv { get; set; }
}

/// <summary>Punto editable de la curva tensión/frecuencia leída de NVAPI.</summary>
public sealed class GpuVfPoint : INotifyPropertyChanged
{
    private int _targetFrequencyMhz;

    /// <summary>Índice del punto en la tabla de deltas del controlador.</summary>
    public int Index { get; init; }
    public int VoltageMv { get; init; }
    public int BaseFrequencyMhz { get; init; }

    /// <summary>Frecuencia de fábrica en kHz (valor crudo del controlador).</summary>
    public int BaseFrequencyKhz { get; set; }

    /// <summary>Voltaje de fábrica en µV (valor crudo del controlador).</summary>
    public int BaseVoltageUv { get; set; }

    /// <summary>Frecuencia objetivo tras aplicar el delta (MHz).</summary>
    public int TargetFrequencyMhz
    {
        get => _targetFrequencyMhz;
        set
        {
            if (_targetFrequencyMhz == value) return;
            _targetFrequencyMhz = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DeltaMhz));
        }
    }

    public int DeltaMhz => TargetFrequencyMhz - BaseFrequencyMhz;

    public GpuVfPoint(int index, int voltageMv, int frequencyMhz)
    {
        Index = index;
        VoltageMv = voltageMv;
        BaseFrequencyMhz = frequencyMhz;
        _targetFrequencyMhz = frequencyMhz;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Punto de control editable de la curva V/F. La GPU tiene muchos escalones, pero la interfaz
/// expone solo estos puntos (4 por defecto, máximo 8); el resto se interpola en línea recta.
/// </summary>
public sealed class GpuVfControlPoint : INotifyPropertyChanged
{
    private int _voltageMv;
    private int _frequencyMhz;
    private int _baseFrequencyMhz;

    /// <summary>Voltaje real del controlador al que está asociado este punto.</summary>
    public int VoltageMv
    {
        get => _voltageMv;
        set { if (_voltageMv == value) return; _voltageMv = value; OnPropertyChanged(); }
    }

    /// <summary>Frecuencia objetivo del punto (MHz).</summary>
    public int FrequencyMhz
    {
        get => _frequencyMhz;
        set
        {
            if (_frequencyMhz == value) return;
            _frequencyMhz = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FrequencyDeltaMhz));
        }
    }

    /// <summary>
    /// Frecuencia de fábrica para este voltaje. Permite conservar la curva real cuando
    /// los controles no se han modificado y mostrar el cambio relativo en la interfaz.
    /// </summary>
    public int BaseFrequencyMhz
    {
        get => _baseFrequencyMhz;
        set
        {
            if (_baseFrequencyMhz == value) return;
            _baseFrequencyMhz = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FrequencyDeltaMhz));
        }
    }

    /// <summary>Cambio del punto respecto a la curva de fábrica.</summary>
    public int FrequencyDeltaMhz => _baseFrequencyMhz > 0
        ? _frequencyMhz - _baseFrequencyMhz
        : 0;

    public GpuVfControlPoint() { }

    public GpuVfControlPoint(int voltageMv, int frequencyMhz, int baseFrequencyMhz = 0)
    {
        _voltageMv = voltageMv;
        _frequencyMhz = frequencyMhz;
        _baseFrequencyMhz = baseFrequencyMhz;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Un punto de la curva de ventilador gestionada por la aplicación.</summary>
public sealed class GpuFanPoint : INotifyPropertyChanged
{
    private int _temperatureC;
    private int _fanPercent;

    public GpuFanPoint() { }

    public GpuFanPoint(int temperatureC, int fanPercent)
    {
        _temperatureC = temperatureC;
        _fanPercent = fanPercent;
    }

    public int TemperatureC
    {
        get => _temperatureC;
        set { if (_temperatureC == value) return; _temperatureC = value; OnPropertyChanged(); }
    }

    public int FanPercent
    {
        get => _fanPercent;
        set { if (_fanPercent == value) return; _fanPercent = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Configuración de la curva de ventilador.</summary>
public sealed class GpuFanCurve
{
    public bool Enabled { get; set; }
    public IReadOnlyList<GpuFanPoint> Points { get; set; } = Array.Empty<GpuFanPoint>();
}

/// <summary>Resultado de una escritura en la GPU.</summary>
public sealed class GpuControlResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";

    public static GpuControlResult Ok(string message) => new() { Success = true, Message = message };
    public static GpuControlResult Fail(string message) => new() { Success = false, Message = message };
}

/// <summary>Estado de la GPU guardado antes de la primera escritura.</summary>
public sealed class GpuBackup
{
    public string GpuName { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public int CoreOffsetMhz { get; set; }
    public int MemoryOffsetMhz { get; set; }
    public int VoltageOffsetMv { get; set; }
    public bool FanWasManual { get; set; }
    public uint FanPolicy { get; set; }
    public uint FanLevelPercent { get; set; }
    public uint FanControlMode { get; set; }
    public uint FanCoolerId { get; set; }

    /// <summary>Máscara y desplazamiento originales del primer riel de voltaje (API privada).</summary>
    public uint VoltageRailMask { get; set; }
    public int VoltageRailOffsetUv { get; set; }

    /// <summary>Deltas originales de la curva V/F (una entrada por punto, en kHz).</summary>
    public int[] VfDeltas { get; set; } = Array.Empty<int>();

    /// <summary>
    /// Frecuencias de fábrica de la curva V/F (una entrada por punto, en kHz). Sirven de
    /// línea base para calcular los deltas: el controlador los aplica respecto a la curva
    /// de fábrica, no respecto a la curva que se esté leyendo en ese momento.
    /// </summary>
    public int[] VfBaseFrequencies { get; set; } = Array.Empty<int>();

    /// <summary>
    /// Delta original de cada entrada Pstates20, con claves "C:p:c" (reloj) y "V:p:v" (voltaje).
    /// Permite restaurar exactamente el estado previo incluso si el usuario tenía otros offsets.
    /// </summary>
    public Dictionary<string, int> OriginalDeltas { get; set; } = new();
}

/// <summary>Nivel de un evento del servicio GPU (para el registro de la aplicación).</summary>
public enum GpuLogLevel { Info, Warning, Error }
