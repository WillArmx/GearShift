using System;
using System.IO;
using System.Text.Json;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

// Activa MSI Mode (Message Signaled Interrupts) en GPUs PCIe activas y respalda el estado original.
public static class GpuMsiService
{
    private static readonly string BackupPath = Path.Combine(
        AppDataPaths.SharedDirectory,
        "gpu-msi-backup.json");

    public static bool HasRestoreData
    {
        get
        {
            try
            {
                if (!File.Exists(BackupPath)) return false;
                using var doc = JsonDocument.Parse(File.ReadAllText(BackupPath));
                return doc.RootElement.ValueKind == JsonValueKind.Array
                    && doc.RootElement.GetArrayLength() > 0;
            }
            catch { return false; }
        }
    }

    public static bool? DetectApplied()
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            $gpus = @(Get-PnpDevice -Class Display -Status OK -ErrorAction SilentlyContinue |
                Where-Object { $_.InstanceId -like 'PCI\*' })
            $gpuAudio = @(Get-PnpDevice -Class MEDIA -Status OK -ErrorAction SilentlyContinue |
                Where-Object { $_.InstanceId -like 'PCI\VEN_10DE*' -or $_.InstanceId -like 'PCI\VEN_1002*' })
            $targets = @($gpus + $gpuAudio)
            if ($targets.Count -eq 0) { return }
            foreach ($dev in $targets) {
                $path = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($dev.InstanceId)\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties"
                if (-not (Test-Path -LiteralPath $path)) { $false | ConvertTo-Json -Compress; return }
                $prop = Get-ItemProperty -LiteralPath $path -Name MSISupported -ErrorAction SilentlyContinue
                if ($null -eq $prop -or [int]$prop.MSISupported -ne 1) {
                    $false | ConvertTo-Json -Compress
                    return
                }
            }
            $true | ConvertTo-Json -Compress
            """;
        var r = ShellRunner.PowerShell(script);
        if (!r.ok || string.IsNullOrWhiteSpace(r.stdout)) return null;
        return bool.TryParse(r.stdout.Trim(), out var v) ? v : null;
    }

    public static (bool ok, string msg) Apply()
    {
        var script = """
            $ErrorActionPreference = 'Stop'
            $backupPath = '__BACKUP_PATH__'
            if (Test-Path -LiteralPath $backupPath) {
                throw 'Ya existe un respaldo de MSI Mode. Revierte el ajuste antes de volver a aplicarlo.'
            }

            $gpus = @(Get-PnpDevice -Class Display -Status OK -ErrorAction Stop |
                Where-Object { $_.InstanceId -like 'PCI\*' })
            if ($gpus.Count -eq 0) { throw 'No se encontraron GPUs PCIe activas.' }
            $gpuAudio = @(Get-PnpDevice -Class MEDIA -Status OK -ErrorAction SilentlyContinue |
                Where-Object { $_.InstanceId -like 'PCI\VEN_10DE*' -or $_.InstanceId -like 'PCI\VEN_1002*' })
            $targets = @($gpus + $gpuAudio)

            $entries = [System.Collections.Generic.List[object]]::new()
            foreach ($gpu in $targets) {
                $msiPath = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($gpu.InstanceId)\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties"
                $keyExisted = Test-Path -LiteralPath $msiPath
                $valExisted = $false
                $origVal = 0
                if ($keyExisted) {
                    $prop = Get-ItemProperty -LiteralPath $msiPath -Name MSISupported -ErrorAction SilentlyContinue
                    if ($null -ne $prop -and $null -ne $prop.PSObject.Properties['MSISupported']) {
                        $valExisted = $true
                        $origVal = [int]$prop.MSISupported
                    }
                }
                $entries.Add([pscustomobject]@{
                    InstanceId = [string]$gpu.InstanceId
                    Name = [string]$gpu.FriendlyName
                    ValueExisted = $valExisted
                    OriginalValue = $origVal
                })
            }

            $dir = Split-Path -Parent $backupPath
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            ConvertTo-Json -InputObject @($entries.ToArray()) -Depth 4 | Set-Content -LiteralPath $backupPath -Encoding UTF8

            try {
                foreach ($entry in $entries) {
                    $msiPath = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($entry.InstanceId)\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties"
                    if (-not (Test-Path -LiteralPath $msiPath)) {
                        New-Item -Path $msiPath -Force | Out-Null
                    }
                    New-ItemProperty -LiteralPath $msiPath -Name 'MSISupported' -Value 1 -PropertyType DWord -Force | Out-Null
                }
            }
            catch {
                $original = $_.Exception.Message
                $rollbackOk = $true
                try {
                    foreach ($entry in $entries) {
                        $msiPath = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($entry.InstanceId)\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties"
                        if (-not (Test-Path -LiteralPath $msiPath)) { continue }
                        if ($entry.ValueExisted) {
                            New-ItemProperty -LiteralPath $msiPath -Name 'MSISupported' -Value ([int]$entry.OriginalValue) -PropertyType DWord -Force -ErrorAction Stop | Out-Null
                        } else {
                            Remove-ItemProperty -LiteralPath $msiPath -Name 'MSISupported' -ErrorAction SilentlyContinue
                        }
                    }
                } catch { $rollbackOk = $false }

                if ($rollbackOk) {
                    Remove-Item -LiteralPath $backupPath -Force -ErrorAction SilentlyContinue
                    throw "No se pudo activar MSI Mode ($original). Se restauró el estado original."
                }
                throw "No se pudo activar MSI Mode ($original) y la vuelta atrás falló. El respaldo se conserva para revertir."
            }

            Write-Output ("VO_RESULT|APPLIED|" + $entries.Count)
            """.Replace("__BACKUP_PATH__", BackupPath.Replace("'", "''"));

        var r = ShellRunner.PowerShell(script, 60000);
        if (!r.ok) return (false, r.msg);

        var parts = r.stdout.Trim().Split('|');
        return parts.Length == 3 && parts[0] == "VO_RESULT" && parts[1] == "APPLIED"
            ? (true, L.Tr("MSI Mode activado en {0} GPU(s) PCIe. Requiere reinicio.", parts[2]))
            : (false, L.Tr("No se pudo confirmar la activación de MSI Mode."));
    }

    public static (bool ok, string msg) Restore()
    {
        var script = """
            $ErrorActionPreference = 'Stop'
            $backupPath = '__BACKUP_PATH__'
            if (!(Test-Path -LiteralPath $backupPath)) { throw 'No existe un respaldo de MSI Mode.' }

            $entries = @(Get-Content -LiteralPath $backupPath -Raw | ConvertFrom-Json)
            if ($entries.Count -eq 0) { throw 'El respaldo de MSI Mode está vacío.' }

            foreach ($entry in $entries) {
                $msiPath = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($entry.InstanceId)\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties"
                if (-not (Test-Path -LiteralPath $msiPath)) { continue }

                if ($entry.ValueExisted) {
                    New-ItemProperty -LiteralPath $msiPath -Name 'MSISupported' -Value ([int]$entry.OriginalValue) -PropertyType DWord -Force | Out-Null
                } else {
                    Remove-ItemProperty -LiteralPath $msiPath -Name 'MSISupported' -ErrorAction SilentlyContinue
                }
            }

            Remove-Item -LiteralPath $backupPath -Force -ErrorAction Stop
            Write-Output ("VO_RESULT|RESTORED|" + $entries.Count)
            """.Replace("__BACKUP_PATH__", BackupPath.Replace("'", "''"));

        var r = ShellRunner.PowerShell(script, 60000);
        if (!r.ok) return (false, r.msg);

        var parts = r.stdout.Trim().Split('|');
        return parts.Length == 3 && parts[0] == "VO_RESULT" && parts[1] == "RESTORED"
            ? (true, L.Tr("Estado original de MSI Mode restaurado en {0} GPU(s). Requiere reinicio.", parts[2]))
            : (false, L.Tr("No se confirmó la restauración de MSI Mode."));
    }
}
