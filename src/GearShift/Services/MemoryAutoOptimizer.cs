using System;
using System.Collections.Generic;
using GearShift.Models;

namespace GearShift.Services;

/// <summary>Resultado de una pasada de la optimización automática de memoria.</summary>
public sealed record MemoryAutoCleanupResult(
    long RecoveredMb,
    int TrimmedProcesses,
    int ProtectedProcesses,
    bool StandbyPurged,
    bool GameDetected,
    bool DetectionFailed);

/// <summary>
/// Automatización única de memoria: agrupa el recorte de working sets y la purga de la
/// lista Standby en una sola pasada. Solo actúa cuando hay presión real de memoria y la CPU
/// está por debajo del 85 %. Con un juego abierto protege el juego y sus hijos, recorta
/// solo procesos ocultos y omite la purga de Standby para no provocar tirones.
/// </summary>
public sealed class MemoryAutoOptimizer
{
    private readonly MemoryService _memory;
    private DateTime _lastAttemptUtc = DateTime.MinValue;

    public MemoryAutoOptimizer(MemoryService memory)
    {
        _memory = memory;
    }

    public void ResetCooldown() => _lastAttemptUtc = DateTime.MinValue;

    public MemoryAutoCleanupResult? TryRun(
        AppSettings settings,
        DateTime nowUtc,
        double? cpuLoad,
        IReadOnlySet<string>? customGameExecutables)
    {
        if (!settings.RamAutoEnabled) return null;
        var interval = TimeSpan.FromSeconds(Math.Max(60, settings.RamIntervalSeconds));
        if (nowUtc - _lastAttemptUtc < interval) return null;

        var status = _memory.GetStatus();
        if (status.TotalMb <= 0) return null;

        var lowAvailable = status.AvailableMb < Math.Max(512, settings.RamMinAvailableMb);
        var highUsage = status.UsedPercent >= Math.Clamp(settings.RamMaxUsedPercent, 70, 99);
        if (!lowAvailable && !highUsage) return null;

        // Si la CPU está ocupada (85 % o más), se pospone sin consumir el intervalo.
        if (cpuLoad is not < 85) return null;

        _lastAttemptUtc = nowUtc;
        var result = _memory.Clean(purgeStandby: true, customGameExecutables: customGameExecutables);
        return new MemoryAutoCleanupResult(
            result.recoveredMb,
            result.trimmedProcesses,
            result.protectedProcesses,
            result.standbyPurged,
            result.gameDetected,
            result.detectionFailed);
    }
}
