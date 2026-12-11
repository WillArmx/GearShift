using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using GearShift.Models;
using GearShift.Services;

namespace GearShift.Tweaks;

public static partial class TweakCatalog
{
    private static IEnumerable<string> GetTcpInterfaceSubKeys()
    {
        var list = new List<string>();
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", false);
            if (key is null) return list;
            foreach (var name in key.GetSubKeyNames())
                list.Add(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + name);
        }
        catch { }
        return list;
    }

    private static Tweak TcpAckTweak() => new()
    {
        Id = "net.tcp_ack_nodelay",
        Name = "TCP: desactivar Nagle y ACK retardado",
        Description = "Aplica TCPNoDelay=1 y TcpAckFrequency=1 a las interfaces TCP/IP. Solo afecta tr├ífico TCP, no juegos que usan UDP; puede aumentar paquetes ACK y no garantiza menor ping. Reversible.",
        Category = TweakCategory.Red,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Notes = "Afecta a todas las interfaces de red del sistema.",
        Apply = ctx =>
        {
            var subs = GetTcpInterfaceSubKeys().ToList();
            if (subs.Count == 0) return new(false, "No se encontraron interfaces TCP/IP.");

            foreach (var sub in subs)
            {
                if (!ctx.Backup.BackupRegistryValue("net.tcp_ack_nodelay", RegistryHive.LocalMachine, "64", sub, "TcpAckFrequency")
                    || !ctx.Backup.BackupRegistryValue("net.tcp_ack_nodelay", RegistryHive.LocalMachine, "64", sub, "TCPNoDelay"))
                    return new(false, "No se pudo guardar el respaldo de la configuraci├│n TCP.");
            }

            foreach (var sub in subs)
            {
                var ackWritten = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "TcpAckFrequency", 1, RegistryValueKind.DWord);
                var noDelayWritten = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "TCPNoDelay", 1, RegistryValueKind.DWord);
                if (!ackWritten || !noDelayWritten)
                {
                    var restored = ctx.Backup.RestoreRegistryForTweak("net.tcp_ack_nodelay");
                    return new(false, restored
                        ? "No se pudo cambiar la configuraci├│n TCP. Se recuperaron los valores anteriores."
                        : "No se pudo cambiar la configuraci├│n TCP ni completar la restauraci├│n.");
                }
            }

            return new(true, $"TCP sin Nagle aplicado a {subs.Count} interfaces.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("net.tcp_ack_nodelay");
            return new(restored, restored ? "Se recuper├│ la configuraci├│n TCP anterior." : "No se pudo recuperar la configuraci├│n TCP anterior.");
        },
        Detect = ctx =>
        {
            var subs = GetTcpInterfaceSubKeys().ToList();
            if (subs.Count == 0) return null;
            foreach (var sub in subs)
            {
                if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "TcpAckFrequency", out var ack)
                    || !RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "TCPNoDelay", out var nodelay))
                    return null;
                if (ack is null || nodelay is null) return false;
                if (Convert.ToInt32(ack) != 1 || Convert.ToInt32(nodelay) != 1) return false;
            }
            return true;
        }
    };

    private static Tweak NicLowLatencyTweak() => new()
    {
        Id = "net.nic_low_latency",
        Name = "Adaptador de red: modo baja latencia (avanzado)",
        Description = "Desactiva propiedades compatibles de Interrupt Moderation, Energy-Efficient Ethernet, Flow Control y ahorro de energ├¡a en adaptadores f├¡sicos activos. Depende del driver y puede afectar latencia o rendimiento.",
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

    /// <summary>
    /// Retira los paquetes reales de Widgets (Web Experience Pack y Widgets Platform Runtime)
    /// y bloquea el panel/bot├│n con directivas. La detecci├│n exige las dos cosas a la vez.
    /// </summary>
}
