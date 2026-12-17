using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

/// <summary>
/// Ajustes orientados a la velocidad de descarga: ventana TCP en ajuste automático normal,
/// búferes de recepción/transmisión al máximo admitido por el controlador y reserva QoS a 0.
/// Guarda el estado original de cada parte para poder revertirlo con exactitud.
/// </summary>
public static class DownloadSpeedService
{
    private const string QosKey = @"SOFTWARE\Policies\Microsoft\Windows\Psched";
    private const string QosValueName = "NonBestEffortLimit";

    private sealed class DownloadBackup
    {
        public bool QosValueExisted { get; set; }
        public int? QosOriginalValue { get; set; }
        public List<TcpTemplateBackup> TcpTemplates { get; set; } = new();
        public List<NicBufferBackup> NicBuffers { get; set; } = new();
    }

    private sealed class TcpTemplateBackup
    {
        public string SettingName { get; set; } = "";
        public string AutoTuningLevelLocal { get; set; } = "";
    }

    private sealed class NicBufferBackup
    {
        public string InterfaceDescription { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string RegistryKeyword { get; set; } = "";
        public List<string> OriginalValues { get; set; } = new();
    }

    private sealed class TcpTemplateInfo
    {
        public string SettingName { get; set; } = "";
        public string AutoTuningLevelLocal { get; set; } = "";
    }

    private sealed class NicBufferInfo
    {
        public string InterfaceAlias { get; set; } = "";
        public string InterfaceDescription { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string RegistryKeyword { get; set; } = "";
        public string TargetValue { get; set; } = "";
        public List<string> CurrentValues { get; set; } = new();
        public string? NumericMax { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static string BackupPath => Path.Combine(AppDataPaths.SharedDirectory, "download-speed-backup.json");

    public static bool HasRestoreData
    {
        get
        {
            try
            {
                if (!File.Exists(BackupPath)) return false;
                var backup = JsonSerializer.Deserialize<DownloadBackup>(File.ReadAllText(BackupPath), JsonOptions);
                return backup is not null;
            }
            catch { return false; }
        }
    }

    public static bool? DetectApplied()
    {
        try
        {
            var templates = ReadTcpTemplates();
            if (templates is null) return null;
            if (templates.Any(t => !string.Equals(t.AutoTuningLevelLocal, "Normal", StringComparison.OrdinalIgnoreCase)))
                return false;

            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", QosKey, QosValueName, out var qos))
                return null;
            if (qos is null || Convert.ToInt32(qos) != 0) return false;

            var buffers = ReadActiveAdapterBuffers();
            if (buffers is null) return null;
            foreach (var buffer in buffers)
            {
                if (!string.IsNullOrWhiteSpace(buffer.TargetValue)
                    && !buffer.CurrentValues.Contains(buffer.TargetValue, StringComparer.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }
        catch { return null; }
    }

    public static (bool Success, string Message) Apply()
    {
        try
        {
            var templates = ReadTcpTemplates();
            if (templates is null)
                return (false, L.Tr("No se pudieron leer los parámetros TCP de Windows."));

            var buffers = ReadActiveAdapterBuffers();
            if (buffers is null)
                return (false, L.Tr("No se pudieron leer los búferes de los adaptadores de red."));

            DownloadBackup backup;
            if (File.Exists(BackupPath))
            {
                try
                {
                    backup = JsonSerializer.Deserialize<DownloadBackup>(File.ReadAllText(BackupPath), JsonOptions)
                        ?? throw new InvalidDataException();
                }
                catch
                {
                    return (false, L.Tr("El respaldo de velocidad de descarga existente no es válido; no se cambió nada."));
                }
            }
            else
            {
                if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", QosKey, QosValueName, out var currentQos))
                    return (false, L.Tr("No se pudo leer el estado actual de la reserva QoS."));
                backup = new DownloadBackup
                {
                    QosValueExisted = currentQos is not null,
                    QosOriginalValue = currentQos is null ? null : Convert.ToInt32(currentQos)
                };
            }

            // Si ya existía un respaldo, se conservan los originales y solo se añaden las
            // plantillas o adaptadores nuevos que no estuvieran registrados todavía.
            foreach (var template in templates)
            {
                if (string.Equals(template.AutoTuningLevelLocal, "Normal", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (backup.TcpTemplates.Any(t => string.Equals(t.SettingName, template.SettingName,
                        StringComparison.OrdinalIgnoreCase)))
                    continue;
                backup.TcpTemplates.Add(new TcpTemplateBackup
                {
                    SettingName = template.SettingName,
                    AutoTuningLevelLocal = template.AutoTuningLevelLocal
                });
            }
            foreach (var buffer in buffers)
            {
                if (string.IsNullOrWhiteSpace(buffer.TargetValue)
                    || buffer.CurrentValues.Contains(buffer.TargetValue, StringComparer.OrdinalIgnoreCase))
                    continue;
                if (backup.NicBuffers.Any(b => string.Equals(b.InterfaceDescription, buffer.InterfaceDescription,
                        StringComparison.OrdinalIgnoreCase)
                    && string.Equals(b.RegistryKeyword, buffer.RegistryKeyword, StringComparison.OrdinalIgnoreCase)))
                    continue;
                backup.NicBuffers.Add(new NicBufferBackup
                {
                    InterfaceDescription = buffer.InterfaceDescription,
                    DisplayName = buffer.DisplayName,
                    RegistryKeyword = buffer.RegistryKeyword,
                    OriginalValues = buffer.CurrentValues.ToList()
                });
            }

            Directory.CreateDirectory(AppDataPaths.SharedDirectory);
            File.WriteAllText(BackupPath, JsonSerializer.Serialize(backup, JsonOptions));

            var appliedTemplates = new List<string>();
            var appliedBuffers = new List<NicBufferBackup>();
            try
            {
                if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", QosKey, QosValueName, 0,
                        RegistryValueKind.DWord))
                    throw new InvalidOperationException(L.Tr("No se pudo aplicar la reserva QoS."));

                foreach (var template in templates)
                {
                    if (string.Equals(template.AutoTuningLevelLocal, "Normal", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var result = ShellRunner.PowerShell(
                        $"Set-NetTCPSetting -SettingName '{Escape(template.SettingName)}' -AutoTuningLevelLocal Normal -ErrorAction Stop",
                        60000);
                    if (!result.ok)
                        throw new InvalidOperationException(L.Tr("No se pudo ajustar la ventana TCP: {0}", result.msg));
                    appliedTemplates.Add(template.SettingName);
                }

                var changedBuffers = 0;
                foreach (var buffer in buffers)
                {
                    if (string.IsNullOrWhiteSpace(buffer.TargetValue)
                        || buffer.CurrentValues.Contains(buffer.TargetValue, StringComparer.OrdinalIgnoreCase))
                        continue;
                    var script = """
                        $ErrorActionPreference = 'Stop'
                        $adapter = Get-NetAdapter -Physical -ErrorAction Stop |
                            Where-Object InterfaceDescription -eq '__DESC__' |
                            Select-Object -First 1
                        if ($null -eq $adapter) { throw 'Adapter not available.' }
                        Set-NetAdapterAdvancedProperty -Name $adapter.Name -RegistryKeyword '__KEYWORD__' -RegistryValue '__TARGET__' -NoRestart -ErrorAction Stop | Out-Null
                        $current = Get-NetAdapterAdvancedProperty -Name $adapter.Name -AllProperties -RegistryKeyword '__KEYWORD__' -ErrorAction Stop
                        if (@($current.RegistryValue | ForEach-Object { [string]$_ }) -notcontains '__TARGET__') { throw 'Verification failed.' }
                        """
                        .Replace("__DESC__", Escape(buffer.InterfaceDescription))
                        .Replace("__KEYWORD__", Escape(buffer.RegistryKeyword))
                        .Replace("__TARGET__", Escape(buffer.TargetValue));
                    var result = ShellRunner.PowerShell(script, 60000);
                    if (!result.ok)
                        throw new InvalidOperationException(L.Tr("No se pudo ampliar el búfer {0} en {1}: {2}",
                            buffer.RegistryKeyword, buffer.InterfaceDescription, result.msg));
                    appliedBuffers.Add(new NicBufferBackup
                    {
                        InterfaceDescription = buffer.InterfaceDescription,
                        DisplayName = buffer.DisplayName,
                        RegistryKeyword = buffer.RegistryKeyword,
                        OriginalValues = buffer.CurrentValues.ToList()
                    });
                    changedBuffers++;
                }

                var message = changedBuffers > 0 || appliedTemplates.Count > 0 || backup.QosOriginalValue != 0
                    ? L.Tr("Velocidad de descarga optimizada: TCP en ajuste automático normal, {0} búfer(es) ampliados y reserva QoS en 0.", changedBuffers)
                    : L.Tr("La configuración de velocidad de descarga ya estaba optimizada.");
                return (true, message);
            }
            catch (Exception ex)
            {
                // Restaura solo lo aplicado en esta llamada usando los originales guardados.
                var rollbackErrors = new List<string>();
                foreach (var applied in appliedBuffers)
                {
                    try
                    {
                        RestoreNicBuffer(new NicBufferBackup
                        {
                            InterfaceDescription = applied.InterfaceDescription,
                            DisplayName = applied.DisplayName,
                            RegistryKeyword = applied.RegistryKeyword,
                            OriginalValues = backup.NicBuffers.FirstOrDefault(b =>
                                string.Equals(b.InterfaceDescription, applied.InterfaceDescription, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(b.RegistryKeyword, applied.RegistryKeyword, StringComparison.OrdinalIgnoreCase))?.OriginalValues
                                ?? applied.OriginalValues
                        });
                    }
                    catch (Exception rollbackEx) { rollbackErrors.Add(rollbackEx.Message); }
                }
                foreach (var settingName in appliedTemplates)
                {
                    var original = backup.TcpTemplates.FirstOrDefault(t =>
                        string.Equals(t.SettingName, settingName, StringComparison.OrdinalIgnoreCase))?.AutoTuningLevelLocal;
                    if (string.IsNullOrWhiteSpace(original)) continue;
                    var restore = ShellRunner.PowerShell(
                        $"Set-NetTCPSetting -SettingName '{Escape(settingName)}' -AutoTuningLevelLocal '{Escape(original)}' -ErrorAction Stop",
                        60000);
                    if (!restore.ok) rollbackErrors.Add(restore.msg);
                }
                try
                {
                    if (backup.QosValueExisted && backup.QosOriginalValue.HasValue)
                        RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", QosKey, QosValueName,
                            backup.QosOriginalValue.Value, RegistryValueKind.DWord);
                    else
                    {
                        RegistryHelper.DeleteValue(RegistryHive.LocalMachine, "64", QosKey, QosValueName);
                        RegistryHelper.DeleteKeyIfEmpty(RegistryHive.LocalMachine, "64", QosKey);
                    }
                }
                catch (Exception rollbackEx) { rollbackErrors.Add(rollbackEx.Message); }

                if (rollbackErrors.Count == 0)
                {
                    try { File.Delete(BackupPath); } catch { }
                    return (false, L.Tr("No se pudo completar el ajuste de velocidad de descarga. Se recuperó la configuración anterior: {0}", ex.Message));
                }
                return (false, L.Tr("No se pudo completar el ajuste de velocidad de descarga y la restauración quedó incompleta. El respaldo se conserva: {0}", ex.Message));
            }
        }
        catch (Exception ex)
        {
            return (false, L.Tr("No se pudo aplicar el ajuste de velocidad de descarga: {0}", ex.Message));
        }
    }

    public static (bool Success, string Message) Restore()
    {
        if (!File.Exists(BackupPath))
            return (false, L.Tr("No hay un respaldo de velocidad de descarga creado por GearShift."));

        DownloadBackup backup;
        try
        {
            backup = JsonSerializer.Deserialize<DownloadBackup>(File.ReadAllText(BackupPath), JsonOptions)
                ?? throw new InvalidDataException();
        }
        catch
        {
            return (false, L.Tr("El respaldo de velocidad de descarga está dañado."));
        }

        var errors = new List<string>();
        if (backup.QosValueExisted && backup.QosOriginalValue.HasValue)
        {
            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", QosKey, QosValueName,
                    backup.QosOriginalValue.Value, RegistryValueKind.DWord))
                errors.Add(L.Tr("No se pudo restaurar la reserva QoS."));
        }
        else
        {
            RegistryHelper.DeleteValue(RegistryHive.LocalMachine, "64", QosKey, QosValueName);
            RegistryHelper.DeleteKeyIfEmpty(RegistryHive.LocalMachine, "64", QosKey);
        }

        foreach (var template in backup.TcpTemplates)
        {
            if (string.IsNullOrWhiteSpace(template.SettingName) || string.IsNullOrWhiteSpace(template.AutoTuningLevelLocal))
                continue;
            var result = ShellRunner.PowerShell(
                $"Set-NetTCPSetting -SettingName '{Escape(template.SettingName)}' -AutoTuningLevelLocal '{Escape(template.AutoTuningLevelLocal)}' -ErrorAction Stop",
                60000);
            if (!result.ok)
                errors.Add(L.Tr("No se pudo restaurar la ventana TCP de {0}: {1}", template.SettingName, result.msg));
        }

        foreach (var buffer in backup.NicBuffers)
        {
            try { RestoreNicBuffer(buffer); }
            catch (Exception ex) { errors.Add(ex.Message); }
        }

        if (errors.Count > 0)
            return (false, L.Tr("No se pudo restaurar toda la configuración de velocidad de descarga. El respaldo se conserva: {0}",
                string.Join(" | ", errors)));

        try { File.Delete(BackupPath); } catch { }
        return (true, L.Tr("Configuración de velocidad de descarga restaurada."));
    }

    private static void RestoreNicBuffer(NicBufferBackup buffer)
    {
        var originalValues = string.Join(", ", buffer.OriginalValues.Select(v => "'" + Escape(v) + "'"));
        var script = """
            $ErrorActionPreference = 'Stop'
            $adapter = Get-NetAdapter -Physical -ErrorAction Stop |
                Where-Object InterfaceDescription -eq '__DESC__' |
                Select-Object -First 1
            if ($null -eq $adapter) { exit 0 }
            $values = @(__VALUES__)
            if ($values.Count -gt 0) {
                Set-NetAdapterAdvancedProperty -Name $adapter.Name -RegistryKeyword '__KEYWORD__' -RegistryValue ([string[]]$values) -NoRestart -ErrorAction Stop | Out-Null
            } else {
                Reset-NetAdapterAdvancedProperty -Name $adapter.Name -DisplayName '__DISPLAY__' -NoRestart -ErrorAction Stop | Out-Null
            }
            """
            .Replace("__DESC__", Escape(buffer.InterfaceDescription))
            .Replace("__KEYWORD__", Escape(buffer.RegistryKeyword))
            .Replace("__DISPLAY__", Escape(buffer.DisplayName))
            .Replace("__VALUES__", originalValues);
        var result = ShellRunner.PowerShell(script, 60000);
        if (!result.ok)
            throw new InvalidOperationException(L.Tr("No se pudo restaurar el búfer {0} en {1}: {2}",
                buffer.RegistryKeyword, buffer.InterfaceDescription, result.msg));
    }

    private static List<TcpTemplateInfo>? ReadTcpTemplates()
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            $items = @(Get-NetTCPSetting -ErrorAction Stop |
                Where-Object { $_.SettingName -and $_.SettingName -ne 'Automatic' } |
                ForEach-Object {
                    [pscustomobject]@{
                        SettingName = [string]$_.SettingName
                        AutoTuningLevelLocal = [string]$_.AutoTuningLevelLocal
                    }
                })
            ConvertTo-Json -InputObject @($items) -Depth 4 -Compress
            """;
        var result = ShellRunner.PowerShell(script, 60000);
        if (!result.ok) return null;
        return ParseJsonArray<TcpTemplateInfo>(result.stdout);
    }

    private static List<NicBufferInfo>? ReadActiveAdapterBuffers()
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            $items = [System.Collections.Generic.List[object]]::new()
            foreach ($adapter in @(Get-NetAdapter -Physical -ErrorAction Stop | Where-Object { $_.Status -eq 'Up' })) {
                foreach ($keyword in @('*ReceiveBuffers', '*TransmitBuffers')) {
                    $property = Get-NetAdapterAdvancedProperty -Name $adapter.Name -AllProperties -RegistryKeyword $keyword -ErrorAction SilentlyContinue | Select-Object -First 1
                    if ($null -eq $property) { continue }
                    $max = $null
                    if ($null -ne $property.NumericParameterMaxValue) { $max = [int]$property.NumericParameterMaxValue }
                    if ($null -eq $max -or $max -le 0) {
                        $valid = @($property.ValidRegistryValues | ForEach-Object { [int]$_ } | Where-Object { $_ -gt 0 } | Sort-Object)
                        if ($valid.Count -gt 0) { $max = $valid[-1] }
                    }
                    if ($null -eq $max -or $max -le 0) { continue }
                    $items.Add([pscustomobject]@{
                        InterfaceAlias = [string]$adapter.Name
                        InterfaceDescription = [string]$adapter.InterfaceDescription
                        DisplayName = [string]$property.DisplayName
                        RegistryKeyword = [string]$keyword
                        TargetValue = [string]$max
                        NumericMax = [string]$max
                        CurrentValues = @($property.RegistryValue | ForEach-Object { [string]$_ })
                    })
                }
            }
            ConvertTo-Json -InputObject @($items.ToArray()) -Depth 6 -Compress
            """;
        var result = ShellRunner.PowerShell(script, 60000);
        if (!result.ok) return null;
        return ParseJsonArray<NicBufferInfo>(result.stdout);
    }

    private static List<T>? ParseJsonArray<T>(string json)
    {
        try
        {
            var trimmed = json.Trim();
            if (trimmed.Length == 0) return new List<T>();
            if (!trimmed.StartsWith('[')) trimmed = "[" + trimmed + "]";
            return JsonSerializer.Deserialize<List<T>>(trimmed, JsonOptions) ?? new List<T>();
        }
        catch { return null; }
    }

    private static string Escape(string value) => value.Replace("'", "''");
}
