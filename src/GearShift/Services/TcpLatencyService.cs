using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.Json;
using Microsoft.Win32;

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
    private static string ExistingBackupPath => AppDataPaths.ResolveSharedFile("tcp-latency-backup.json");

    public static bool HasRestoreData
    {
        get
        {
            try
            {
                if (!File.Exists(ExistingBackupPath)) return false;
                var list = JsonSerializer.Deserialize<List<InterfaceBackup>>(File.ReadAllText(ExistingBackupPath));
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
                return (false, "No se encontraron interfaces de red físicas activas.");

            var backups = new List<InterfaceBackup>();
            if (File.Exists(ExistingBackupPath))
            {
                try
                {
                    backups = JsonSerializer.Deserialize<List<InterfaceBackup>>(File.ReadAllText(ExistingBackupPath)) ?? new();
                }
                catch { backups = new(); }
            }

            var applied = 0;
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
                        TcpAckFrequency = ReadInt(key, "TcpAckFrequency"),
                        TcpNoDelay = ReadInt(key, "TCPNoDelay"),
                        TcpDelAckTicks = ReadInt(key, "TcpDelAckTicks")
                    });
                }

                key.SetValue("TcpAckFrequency", 1, RegistryValueKind.DWord);
                key.SetValue("TCPNoDelay", 1, RegistryValueKind.DWord);
                key.SetValue("TcpDelAckTicks", 0, RegistryValueKind.DWord);
                applied++;
            }

            if (applied == 0)
                return (false, "No se pudo escribir la configuración TCP en las interfaces activas.");

            Directory.CreateDirectory(AppDataPaths.SharedDirectory);
            File.WriteAllText(BackupPath, JsonSerializer.Serialize(backups, new JsonSerializerOptions { WriteIndented = true }));
            return (true, $"Baja latencia TCP/IP aplicada en {applied} interfaz(es).");
        }
        catch (Exception ex)
        {
            return (false, "Error al aplicar baja latencia TCP/IP: " + ex.Message);
        }
    }

    public static (bool Success, string Message) Restore()
    {
        var path = ExistingBackupPath;
        if (!File.Exists(path))
            return (false, "No existe respaldo previo de TCP/IP.");

        try
        {
            var backups = JsonSerializer.Deserialize<List<InterfaceBackup>>(File.ReadAllText(path));
            if (backups is null || backups.Count == 0)
                return (false, "El respaldo de TCP/IP está vacío.");

            var restored = 0;
            foreach (var entry in backups)
            {
                var subKey = $@"{InterfacesKey}\{entry.Id}";
                using var key = Registry.LocalMachine.OpenSubKey(subKey, true);
                if (key is null) continue;

                RestoreOrDelete(key, "TcpAckFrequency", entry.TcpAckFrequency);
                RestoreOrDelete(key, "TCPNoDelay", entry.TcpNoDelay);
                RestoreOrDelete(key, "TcpDelAckTicks", entry.TcpDelAckTicks);
                restored++;
            }

            try { File.Delete(path); } catch { }
            return (true, $"Configuración TCP/IP restaurada en {restored} interfaz(es).");
        }
        catch (Exception ex)
        {
            return (false, "Error al restaurar TCP/IP: " + ex.Message);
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
                if (ReadInt(key, "TcpAckFrequency") != 1
                    || ReadInt(key, "TCPNoDelay") != 1
                    || ReadInt(key, "TcpDelAckTicks") != 0)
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

    private static int? ReadInt(RegistryKey key, string name)
    {
        var val = key.GetValue(name);
        if (val is null) return null;
        try { return Convert.ToInt32(val); }
        catch { return null; }
    }

    private static void RestoreOrDelete(RegistryKey key, string name, int? value)
    {
        if (value.HasValue) key.SetValue(name, value.Value, RegistryValueKind.DWord);
        else key.DeleteValue(name, false);
    }
}
