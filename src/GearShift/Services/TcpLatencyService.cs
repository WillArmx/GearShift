using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.Json;
using Microsoft.Win32;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

// Desactiva el algoritmo de Nagle y los ACK retrasados (TcpAckFrequency / TCPNoDelay /
// TcpDelAckTicks) en las interfaces de red físicas activas con respaldo por interfaz.
public static class TcpLatencyService
{
    private const string InterfacesKey = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";

    private sealed class InterfaceBackup
    {
        public string Id { get; set; } = "";
        public int? TcpAckFrequency { get; set; }
        public int? TcpNoDelay { get; set; }
        public int? TcpDelAckTicks { get; set; }
    }

    private static string BackupPath => Path.Combine(AppDataPaths.SharedDirectory, "tcp-latency-backup.json");

    public static bool HasRestoreData
    {
        get
        {
            try
            {
                if (!File.Exists(BackupPath)) return false;
                var list = JsonSerializer.Deserialize<List<InterfaceBackup>>(File.ReadAllText(BackupPath));
                return list is { Count: > 0 };
            }
            catch { return false; }
        }
    }

    public static (bool Success, string Message) Apply()
    {
        try
        {
            var ids = GetActivePhysicalInterfaceIds();
            if (ids.Count == 0)
                return (false, L.Tr("No se encontraron interfaces de red físicas activas."));

            var hadBackup = File.Exists(BackupPath);
            var backups = new List<InterfaceBackup>();
            if (hadBackup)
            {
                try
                {
                    backups = JsonSerializer.Deserialize<List<InterfaceBackup>>(File.ReadAllText(BackupPath)) ?? new();
                }
                catch (Exception ex)
                {
                    return (false, L.Tr("El respaldo TCP/IP existente no es válido; no se cambió nada: {0}", ex.Message));
                }
                if (backups.Count == 0)
                    return (false, L.Tr("El respaldo TCP/IP existente está vacío; no se cambió nada."));
            }

            var targets = new List<string>();
            foreach (var id in ids)
            {
                var subKey = $@"{InterfacesKey}\{id}";
                using var key = Registry.LocalMachine.OpenSubKey(subKey, true);
                if (key is null) continue;

                if (!backups.Any(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                {
                    backups.Add(new InterfaceBackup
                    {
                        Id = id,
                        TcpAckFrequency = RegistryHelper.ReadInt(key, "TcpAckFrequency"),
                        TcpNoDelay = RegistryHelper.ReadInt(key, "TCPNoDelay"),
                        TcpDelAckTicks = RegistryHelper.ReadInt(key, "TcpDelAckTicks")
                    });
                }
                targets.Add(id);
            }

            if (targets.Count == 0)
                return (false, L.Tr("No se pudo abrir la configuración TCP de las interfaces activas. Ejecuta GearShift como administrador."));

            // El respaldo se escribe antes de tocar el registro: si la app se cierra a medias,
            // los valores originales ya están guardados y la reversión sigue disponible.
            Directory.CreateDirectory(AppDataPaths.SharedDirectory);
            File.WriteAllText(BackupPath, JsonSerializer.Serialize(backups, new JsonSerializerOptions { WriteIndented = true }));

            try
            {
                foreach (var id in targets)
                {
                    var subKey = $@"{InterfacesKey}\{id}";
                    using var key = Registry.LocalMachine.OpenSubKey(subKey, true)
                        ?? throw new IOException(L.Tr("No se pudo abrir la interfaz {0}.", id));

                    key.SetValue("TcpAckFrequency", 1, RegistryValueKind.DWord);
                    key.SetValue("TCPNoDelay", 1, RegistryValueKind.DWord);
                    key.SetValue("TcpDelAckTicks", 0, RegistryValueKind.DWord);

                    if (RegistryHelper.ReadInt(key, "TcpAckFrequency") != 1
                        || RegistryHelper.ReadInt(key, "TCPNoDelay") != 1
                        || RegistryHelper.ReadInt(key, "TcpDelAckTicks") != 0)
                        throw new IOException(L.Tr("Windows no confirmó los valores TCP de la interfaz {0}.", id));
                }
            }
            catch (Exception ex)
            {
                // Vuelta atrás de todo lo tocado en esta ejecución, usando los originales guardados.
                var rollbackFailed = false;
                foreach (var id in targets)
                {
                    try
                    {
                        var entry = backups.FirstOrDefault(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                        using var key = Registry.LocalMachine.OpenSubKey($@"{InterfacesKey}\{id}", true);
                        if (entry is null || key is null) { rollbackFailed = true; continue; }
                        RegistryHelper.RestoreInt(key, "TcpAckFrequency", entry.TcpAckFrequency);
                        RegistryHelper.RestoreInt(key, "TCPNoDelay", entry.TcpNoDelay);
                        RegistryHelper.RestoreInt(key, "TcpDelAckTicks", entry.TcpDelAckTicks);
                    }
                    catch { rollbackFailed = true; }
                }

                if (!rollbackFailed)
                {
                    if (!hadBackup) { try { File.Delete(BackupPath); } catch { } }
                    return (false, L.Tr("No se pudo aplicar la configuración TCP. Se recuperaron los valores anteriores. {0}", ex.Message));
                }

                return (false, L.Tr("No se pudo aplicar la configuración TCP y la reversión quedó incompleta. El respaldo se conserva. {0}", ex.Message));
            }

            return (true, L.Tr("Baja latencia TCP/IP aplicada y verificada en {0} interfaz(es).", targets.Count));
        }
        catch (Exception ex)
        {
            return (false, L.Tr("Error al aplicar baja latencia TCP/IP: {0}", ex.Message));
        }
    }

    public static (bool Success, string Message) Restore()
    {
        var path = BackupPath;
        if (!File.Exists(path))
            return (false, L.Tr("No existe respaldo previo de TCP/IP."));

        try
        {
            var backups = JsonSerializer.Deserialize<List<InterfaceBackup>>(File.ReadAllText(path));
            if (backups is null || backups.Count == 0)
                return (false, L.Tr("El respaldo de TCP/IP está vacío."));

            var restored = 0;
            var missing = 0;
            foreach (var entry in backups)
            {
                var subKey = $@"{InterfacesKey}\{entry.Id}";
                using var key = Registry.LocalMachine.OpenSubKey(subKey, true);
                if (key is null) { missing++; continue; }

                RegistryHelper.RestoreInt(key, "TcpAckFrequency", entry.TcpAckFrequency);
                RegistryHelper.RestoreInt(key, "TCPNoDelay", entry.TcpNoDelay);
                RegistryHelper.RestoreInt(key, "TcpDelAckTicks", entry.TcpDelAckTicks);
                restored++;
            }

            try { File.Delete(path); } catch { }
            return (true, missing == 0
                ? L.Tr("Configuración TCP/IP restaurada en {0} interfaz(es).", restored)
                : L.Tr("Configuración TCP/IP restaurada en {0} interfaz(es); {1} ya no existen en este equipo.", restored, missing));
        }
        catch (Exception ex)
        {
            return (false, L.Tr("Error al restaurar TCP/IP: {0}", ex.Message));
        }
    }

    public static bool? DetectApplied()
    {
        try
        {
            var ids = GetActivePhysicalInterfaceIds();
            if (ids.Count == 0) return null;

            foreach (var id in ids)
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"{InterfacesKey}\{id}", false);
                if (key is null) return false;
                if (RegistryHelper.ReadInt(key, "TcpAckFrequency") != 1
                    || RegistryHelper.ReadInt(key, "TCPNoDelay") != 1
                    || RegistryHelper.ReadInt(key, "TcpDelAckTicks") != 0)
                    return false;
            }
            return true;
        }
        catch { return null; }
    }

    private static List<string> GetActivePhysicalInterfaceIds()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.GigabitEthernet
                    or NetworkInterfaceType.FastEthernetT
                    or NetworkInterfaceType.Wireless80211
                && !string.IsNullOrWhiteSpace(n.Id))
            .Select(n => n.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

}
