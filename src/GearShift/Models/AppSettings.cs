using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GearShift.Models;

public sealed class AppSettings
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? LegacyExtra { get; set; }
    // Motor. Todo es opt-in: por defecto nada se ejecuta en segundo plano ni al arrancar.
    public bool RunAtStartup { get; set; }
    public bool TurboEnabled { get; set; }
    public bool RevLimiterEnabled { get; set; }
    public List<string> CustomTurboExecutables { get; set; } = new();
    public int Win32PriorityPreset { get; set; } = 38;

    // Reglas permanentes de prioridad y afinidad por programa. Sin reglas, GearShift no
    // cambia nada de los procesos del sistema.
    public List<ProcessRule> ProcessRules { get; set; } = new();

    // Motor de juego opcional: al detectar un juego aplica un perfil automático o propio y lo
    // restaura al cerrarlo. Todo queda desactivado hasta que el usuario lo enciende.
    public bool GameEngineEnabled { get; set; }
    public bool GameEngineAutoDetect { get; set; } = true;
    public bool GameEngineCpuAffinity { get; set; } = true;
    public string GameEngineCpuPreset { get; set; } = "Auto";
    public bool GameEngineTimer { get; set; } = true;
    public double GameEngineTimerMs { get; set; } = 1.0;
    public bool GameEnginePowerPlan { get; set; } = true;
    public string GameEnginePowerPlanMode { get; set; } = "Auto";
    public bool GameEngineNvDrs { get; set; } = true;

    /// <summary>Caché de shaders NVIDIA para todos los juegos: 0 = controlador, 1 = 10 GB, 2 = ilimitada.</summary>
    public int GameEngineShaderCache { get; set; }

    public bool GameEngineOnlyOnAc { get; set; } = true;
    public bool GameEngineAutoAlignInterrupts { get; set; }
    public List<GameProfile> GameProfiles { get; set; } = new();

    /// <summary>
    /// Guarda de memoria por sesión de juego: con un juego abierto, suspende y recorta las apps
    /// de fondo no esenciales (navegadores, sincronización en la nube) para liberar RAM, y las
    /// reanuda al terminar. Opt-in; desactivada por defecto.
    /// </summary>
    public bool GameMemoryGuardEnabled { get; set; }

    // Optimización automática de memoria: una sola tarea combina la limpieza de RAM y la
    // purga de la lista Standby.
    public bool RamAutoEnabled { get; set; }
    public int RamMinAvailableMb { get; set; } = 1024;
    public int RamMaxUsedPercent { get; set; } = 85;
    public int RamIntervalSeconds { get; set; } = 60;

    // Campos heredados del antiguo vigilante Standby independiente. Se conservan solo para
    // migrar configuraciones anteriores; el motor usa la optimización unificada.
    public bool StandbyWatcherEnabled { get; set; }
    public int StandbyThresholdMb { get; set; } = 1024;
    public int FreeRamThresholdMb { get; set; } = 4096;
    public int StandbyPollSeconds { get; set; } = 5;

    // Limpiador
    public bool CleanerAutoEnabled { get; set; }
    public int CleanerIntervalHours { get; set; } = 24;
    public bool CleanTemp { get; set; } = true;
    public bool CleanBrowserCache { get; set; } = true;
    public bool CleanRecycleBin { get; set; }
    public bool CleanDns { get; set; } = true;
    public bool CleanThumbnails { get; set; } = true;
    public bool CleanCrashDumps { get; set; }
    public bool CleanShaderCache { get; set; }
    public bool CleanAppCaches { get; set; }
    public DateTime? LastCleanUtc { get; set; }

    // Interfaz
    public int LastPage { get; set; }
    public string Theme { get; set; } = "Dark";
    public string Language { get; set; } = "es";
    public bool FollowSystemAccent { get; set; } = false;
    public double WindowWidth { get; set; } = 1440;
    public double WindowHeight { get; set; } = 900;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }

    // GPU
    /// <summary>
    /// Si está activo, el motor reaplica y mantiene al arrancar la personalización de GPU
    /// guardada (curva de ventilador, relojes/voltaje y curva V/F). Desactivarlo permite usar
    /// el motor en segundo plano sin tocar la GPU hasta que se aplique algo manualmente.
    /// </summary>
    public bool GpuApplyOnStartup { get; set; } = true;

    /// <summary>Adaptador NVAPI cuyas confirmaciones persistentes debe mantener el motor.</summary>
    public int GpuSelectedIndex { get; set; }

    public int GpuCoreOffsetMhz { get; set; }
    public int GpuMemoryOffsetMhz { get; set; }
    public int GpuVoltageOffsetMv { get; set; }
    public bool GpuFanCurveEnabled { get; set; }

    /// <summary>
    /// Se incrementa cada vez que el usuario activa o reaplica la curva del ventilador.
    /// El motor lo compara para reanudar la curva tras una parada de seguridad térmica.
    /// </summary>
    public long GpuFanCurveToken { get; set; }

    /// <summary>
    /// El ventilador quedó en control manual de GearShift. El motor solo devuelve al
    /// automático en el arranque cuando este valor es true, para no pisar curvas de otras
    /// herramientas ni el control automático del driver.
    /// </summary>
    public bool GpuFanManualActive { get; set; }

    /// <summary>
    /// Mínimo del 30 % desde 55 °C en la curva del ventilador. Está activo por defecto porque
    /// evita el throttling térmico, pero el usuario puede desactivarlo y verlo en la gráfica.
    /// </summary>
    public bool GpuFanMinimumFloor { get; set; } = true;

    public List<GpuFanPoint> GpuFanPoints { get; set; } = new()
    {
        new GpuFanPoint(40, 30),
        new GpuFanPoint(55, 45),
        new GpuFanPoint(65, 60),
        new GpuFanPoint(75, 75),
        new GpuFanPoint(85, 90),
        new GpuFanPoint(95, 100)
    };

    // La curva V/F se guarda como frecuencias objetivo por índice de punto. El motor la
    // reaplica al iniciar Windows; al desactivarla se devuelve la curva original de la GPU.
    public bool GpuVfEnabled { get; set; }

    /// <summary>La configuración V/F guardada se aplicó correctamente y debe reaplicarse al arrancar.</summary>
    public bool GpuVfApplied { get; set; }

    /// <summary>Puntos visibles de la curva V/F (4 por defecto, máximo 8).</summary>
    public List<GpuVfControlPoint> GpuVfControlPoints { get; set; } = new();

    /// <summary>Número de puntos de control distribuidos uniformemente sobre los voltajes reales.</summary>
    public int GpuVfPointCount { get; set; } = 4;

    /// <summary>
    /// Límite opcional de voltaje (mV). Cero significa sin límite. Con un valor positivo,
    /// todos los puntos de la curva por encima se aplanan a la frecuencia del límite para
    /// que la GPU no pida más voltaje (base del undervolt).
    /// </summary>
    public int GpuVfMaxVoltageMv { get; set; }

    /// <summary>Desplazamiento global de frecuencia que se suma a todos los puntos V/F.</summary>
    public int GpuVfFrequencyOffsetMhz { get; set; }

    /// <summary>Indica que el usuario editó la forma de la curva V/F.</summary>
    public bool GpuVfManualEdited { get; set; }

    public Dictionary<int, int> GpuVfTargets { get; set; } = new();

    // Deltas en kHz leídos de la GPU al guardar; permiten reaplicar la curva sin reconstruirla.
    public Dictionary<int, int> GpuVfDeltas { get; set; } = new();

    // Relojes y voltaje realmente aplicados. Los sliders pueden cambiar sin aplicar; el motor
    // solo debe restaurar al arrancar lo que el usuario confirmó con «Aplicar cambios».
    public bool GpuTuningApplied { get; set; }

    /// <summary>Perfiles con nombre que el usuario guarda desde la página GPU.</summary>
    public List<GpuProfile> GpuProfiles { get; set; } = new();

    public int GpuAppliedCoreOffsetMhz { get; set; }
    public int GpuAppliedMemoryOffsetMhz { get; set; }
    public int GpuAppliedVoltageOffsetMv { get; set; }
}
