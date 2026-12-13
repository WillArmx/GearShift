using System;
using GearShift.Models;
using GearShift.Services;

namespace GearShift.Tweaks;

public static partial class TweakCatalog
{
    private static Tweak NicLowLatencyTweak() => new()
    {
        Id = "net.nic_low_latency",
        Name = "Adaptador de red: modo baja latencia (avanzado)",
        Description = "Desactiva propiedades compatibles de Interrupt Moderation, Energy-Efficient Ethernet, Flow Control y ahorro de energía en adaptadores físicos activos. Depende del driver y puede afectar latencia o rendimiento.",
        Category = TweakCategory.Red,
        Risk = RiskLevel.Avanzado,
        Recommended = false,
        Reversible = true,
        Notes = "Guarda los valores originales por adaptador y propiedad. Puede requerir reiniciar el adaptador o Windows para surtir efecto; solo cambia propiedades compatibles con el controlador y no se usa en perfiles.",
        Apply = _ =>
        {
            var result = NetworkAdapterTuningService.ApplyLowLatency();
            return new(result.Success, result.Message);
        },
        Revert = _ =>
        {
            var result = NetworkAdapterTuningService.Restore();
            return new(result.Success, result.Message);
        },
        HasCustomRestoreData = () => NetworkAdapterTuningService.HasRestoreData,
        Detect = _ => NetworkAdapterTuningService.DetectApplied()
    };
}
