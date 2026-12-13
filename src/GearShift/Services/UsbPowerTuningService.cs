using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.Json;
using Microsoft.Win32;

namespace GearShift.Services;

// Desactiva la suspensión selectiva y el ahorro de energía D3 en dispositivos USB/HID
// (ratones, teclados y mandos) para eliminar microcortes y latencia al despertar.
public static class UsbPowerTuningService
{
    private sealed class UsbDeviceBackup
    {
        public string DeviceParamsPath { get; set; } = "";
        public int? EnhancedPowerManagementEnabled { get; set; }
        public int? AllowIdleIrpInD3 { get; set; }
        public int? DeviceSelectiveSuspended { get; set; }
    }

    private static string BackupPath => Path.Combine(AppDataPaths.SharedDirectory, "usb-input-power-backup.json");
    private static string ExistingBackupPath => AppDataPaths.ResolveSharedFile("usb-input-power-backup.json");

    public static bool HasRestoreData
    {
        get
        {
            try
            {
                if (!File.Exists(ExistingBackupPath)) return false;
                var list = JsonSerializer.Deserialize<List<UsbDeviceBackup>>(File.ReadAllText(ExistingBackupPath));
                return list is { Count: > 0 };
            }
            catch { return false; }
        }
    }

    public static (bool Success, string Message) Apply()
    {
        try
        {
            var paths = EnumerateInputDeviceParamPaths();
            if (paths.Count == 0)
                return (false, "No se detectaron periféricos USB/HID compatibles.");

            var backups = new List<UsbDeviceBackup>();
            if (File.Exists(ExistingBackupPath))
            {
                try
                {
                    backups = JsonSerializer.Deserialize<List<UsbDeviceBackup>>(File.ReadAllText(ExistingBackupPath)) ?? new();
                }
                catch { backups = new(); }
            }

            var applied = 0;
            foreach (var regPath in paths)
            {
                using var key = Registry.LocalMachine.CreateSubKey(regPath, true);
                if (key is null) continue;

                if (!backups.Any(b => b.DeviceParamsPath.Equals(regPath, StringComparison.OrdinalIgnoreCase)))
                {
                    backups.Add(new UsbDeviceBackup
                    {
                        DeviceParamsPath = regPath,
                        EnhancedPowerManagementEnabled = ReadInt(key, "EnhancedPowerManagementEnabled"),
                        AllowIdleIrpInD3 = ReadInt(key, "AllowIdleIrpInD3"),
                        DeviceSelectiveSuspended = ReadInt(key, "DeviceSelectiveSuspended")
                    });
                }

                key.SetValue("EnhancedPowerManagementEnabled", 0, RegistryValueKind.DWord);
                key.SetValue("AllowIdleIrpInD3", 0, RegistryValueKind.DWord);
                key.SetValue("DeviceSelectiveSuspended", 0, RegistryValueKind.DWord);
                applied++;
            }

            if (applied == 0)
                return (false, "No se pudieron actualizar los parámetros de energía USB/HID.");

            Directory.CreateDirectory(AppDataPaths.SharedDirectory);
            File.WriteAllText(BackupPath, JsonSerializer.Serialize(backups, new JsonSerializerOptions { WriteIndented = true }));
            return (true, $"Ahorro de energía desactivado en {applied} periférico(s) USB/HID (requiere reconexión o reinicio).");
        }
        catch (Exception ex)
        {
            return (false, "Error al configurar periféricos USB/HID: " + ex.Message);
        }
    }

    public static (bool Success, string Message) Restore()
    {
        var path = ExistingBackupPath;
        if (!File.Exists(path))
            return (false, "No existe respaldo previo de energía USB/HID.");

        try
        {
            var backups = JsonSerializer.Deserialize<List<UsbDeviceBackup>>(File.ReadAllText(path));
            if (backups is null || backups.Count == 0)
                return (false, "El respaldo de energía USB/HID está vacío.");

            var restored = 0;
            foreach (var entry in backups)
            {
                using var key = Registry.LocalMachine.OpenSubKey(entry.DeviceParamsPath, true);
                if (key is null) continue;

                RestoreOrDelete(key, "EnhancedPowerManagementEnabled", entry.EnhancedPowerManagementEnabled);
                RestoreOrDelete(key, "AllowIdleIrpInD3", entry.AllowIdleIrpInD3);
                RestoreOrDelete(key, "DeviceSelectiveSuspended", entry.DeviceSelectiveSuspended);
                restored++;
            }

            try { File.Delete(path); } catch { }
            return (true, $"Energía USB/HID restaurada en {restored} dispositivo(s).");
        }
        catch (Exception ex)
        {
            return (false, "Error al restaurar energía USB/HID: " + ex.Message);
        }
    }

    public static bool? DetectApplied()
    {
        try
        {
            var paths = EnumerateInputDeviceParamPaths();
            if (paths.Count == 0) return null;

            foreach (var regPath in paths)
            {
                using var key = Registry.LocalMachine.OpenSubKey(regPath, false);
                if (key is null) return false;
                if (ReadInt(key, "EnhancedPowerManagementEnabled") != 0
                    || ReadInt(key, "AllowIdleIrpInD3") != 0
                    || ReadInt(key, "DeviceSelectiveSuspended") != 0)
                    return false;
            }
            return true;
        }
        catch { return null; }
    }

    private static List<string> EnumerateInputDeviceParamPaths()
    {
        var list = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT PNPDeviceID FROM Win32_PnPEntity WHERE (PNPClass='Mouse' OR PNPClass='Keyboard' OR PNPClass='HIDClass') AND PNPDeviceID LIKE 'USB\\\\%'");
            foreach (var obj in searcher.Get().Cast<ManagementObject>())
            {
                var pnpId = obj["PNPDeviceID"]?.ToString();
                if (string.IsNullOrWhiteSpace(pnpId)) continue;
                var regPath = $@"SYSTEM\CurrentControlSet\Enum\{pnpId}\Device Parameters";
                if (!list.Contains(regPath, StringComparer.OrdinalIgnoreCase))
                    list.Add(regPath);
            }
        }
        catch { }
        return list;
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
