using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.Json;
using Microsoft.Win32;
using L = GearShift.Services.LocalizationService;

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

    public static bool HasRestoreData
    {
        get
        {
            try
            {
                if (!File.Exists(BackupPath)) return false;
                var list = JsonSerializer.Deserialize<List<UsbDeviceBackup>>(File.ReadAllText(BackupPath));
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
                return (false, L.Tr("No se detectaron periféricos USB/HID compatibles."));

            var hadBackup = File.Exists(BackupPath);
            var backups = new List<UsbDeviceBackup>();
            if (hadBackup)
            {
                try
                {
                    backups = JsonSerializer.Deserialize<List<UsbDeviceBackup>>(File.ReadAllText(BackupPath)) ?? new();
                }
                catch (Exception ex)
                {
                    // Un respaldo ilegible no se pisa con los valores ya modificados: sin una
                    // línea base válida no se puede garantizar la reversión.
                    return (false, L.Tr("El respaldo de energía USB/HID no es válido; no se cambió nada: {0}", ex.Message));
                }
            }

            var added = new List<UsbDeviceBackup>();
            foreach (var regPath in paths)
            {
                if (backups.Any(b => b.DeviceParamsPath.Equals(regPath, StringComparison.OrdinalIgnoreCase)))
                    continue;

                using var key = Registry.LocalMachine.OpenSubKey(regPath, true);
                if (key is null) continue;

                var entry = new UsbDeviceBackup
                {
                    DeviceParamsPath = regPath,
                    EnhancedPowerManagementEnabled = RegistryHelper.ReadInt(key, "EnhancedPowerManagementEnabled"),
                    AllowIdleIrpInD3 = RegistryHelper.ReadInt(key, "AllowIdleIrpInD3"),
                    DeviceSelectiveSuspended = RegistryHelper.ReadInt(key, "DeviceSelectiveSuspended")
                };
                backups.Add(entry);
                added.Add(entry);
            }

            if (backups.Count == 0)
                return (false, L.Tr("No se pudieron leer los parámetros de los periféricos USB/HID."));

            // El respaldo se escribe antes de tocar el Registro. Si falla, no se aplica nada.
            if (added.Count > 0 || !hadBackup)
            {
                try
                {
                    Directory.CreateDirectory(AppDataPaths.SharedDirectory);
                    File.WriteAllText(BackupPath, JsonSerializer.Serialize(backups,
                        new JsonSerializerOptions { WriteIndented = true }));
                }
                catch (Exception ex)
                {
                    return (false, L.Tr("No se pudo guardar el respaldo de energía USB/HID; no se cambió nada: {0}", ex.Message));
                }
            }

            var applied = new List<UsbDeviceBackup>();
            try
            {
                foreach (var entry in backups)
                {
                    using var key = Registry.LocalMachine.OpenSubKey(entry.DeviceParamsPath, true);
                    if (key is null) continue;

                    key.SetValue("EnhancedPowerManagementEnabled", 0, RegistryValueKind.DWord);
                    key.SetValue("AllowIdleIrpInD3", 0, RegistryValueKind.DWord);
                    key.SetValue("DeviceSelectiveSuspended", 0, RegistryValueKind.DWord);
                    if (RegistryHelper.ReadInt(key, "EnhancedPowerManagementEnabled") != 0
                        || RegistryHelper.ReadInt(key, "AllowIdleIrpInD3") != 0
                        || RegistryHelper.ReadInt(key, "DeviceSelectiveSuspended") != 0)
                        throw new IOException(L.Tr("Windows no confirmó los valores de energía del dispositivo {0}.", entry.DeviceParamsPath));

                    applied.Add(entry);
                }
            }
            catch (Exception ex)
            {
                var rollbackFailed = false;
                foreach (var entry in applied)
                {
                    try
                    {
                        using var key = Registry.LocalMachine.OpenSubKey(entry.DeviceParamsPath, true);
                        if (key is null) { rollbackFailed = true; continue; }
                        RegistryHelper.RestoreInt(key, "EnhancedPowerManagementEnabled", entry.EnhancedPowerManagementEnabled);
                        RegistryHelper.RestoreInt(key, "AllowIdleIrpInD3", entry.AllowIdleIrpInD3);
                        RegistryHelper.RestoreInt(key, "DeviceSelectiveSuspended", entry.DeviceSelectiveSuspended);
                    }
                    catch { rollbackFailed = true; }
                }

                if (!rollbackFailed)
                {
                    if (!hadBackup) { try { File.Delete(BackupPath); } catch { } }
                    return (false, L.Tr("No se pudo aplicar el ajuste USB/HID; se recuperaron los valores anteriores. {0}", ex.Message));
                }

                return (false, L.Tr("No se pudo aplicar el ajuste USB/HID y la reversión quedó incompleta. El respaldo se conserva. {0}", ex.Message));
            }

            if (applied.Count == 0)
                return (false, L.Tr("No se pudieron actualizar los parámetros de energía USB/HID."));

            return (true, L.Tr("Ahorro de energía desactivado en {0} periférico(s) USB/HID (requiere reconexión o reinicio).", applied.Count));
        }
        catch (Exception ex)
        {
            return (false, L.Tr("Error al configurar periféricos USB/HID: {0}", ex.Message));
        }
    }

    public static (bool Success, string Message) Restore()
    {
        var path = BackupPath;
        if (!File.Exists(path))
            return (false, L.Tr("No existe respaldo previo de energía USB/HID."));

        try
        {
            var backups = JsonSerializer.Deserialize<List<UsbDeviceBackup>>(File.ReadAllText(path));
            if (backups is null || backups.Count == 0)
                return (false, L.Tr("El respaldo de energía USB/HID está vacío."));

            var restored = 0;
            foreach (var entry in backups)
            {
                using var key = Registry.LocalMachine.OpenSubKey(entry.DeviceParamsPath, true);
                if (key is null) continue;

                RegistryHelper.RestoreInt(key, "EnhancedPowerManagementEnabled", entry.EnhancedPowerManagementEnabled);
                RegistryHelper.RestoreInt(key, "AllowIdleIrpInD3", entry.AllowIdleIrpInD3);
                RegistryHelper.RestoreInt(key, "DeviceSelectiveSuspended", entry.DeviceSelectiveSuspended);
                restored++;
            }

            try { File.Delete(path); } catch { }
            return (true, L.Tr("Energía USB/HID restaurada en {0} dispositivo(s).", restored));
        }
        catch (Exception ex)
        {
            return (false, L.Tr("Error al restaurar energía USB/HID: {0}", ex.Message));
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
                if (RegistryHelper.ReadInt(key, "EnhancedPowerManagementEnabled") != 0
                    || RegistryHelper.ReadInt(key, "AllowIdleIrpInD3") != 0
                    || RegistryHelper.ReadInt(key, "DeviceSelectiveSuspended") != 0)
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

}
