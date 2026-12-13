using System;
using System.IO;
using System.Text.Json;

namespace GearShift.Services;

public sealed record NetworkAdapterTuningResult(bool Success, string Message);

public static class NetworkAdapterTuningService
{
    private static readonly string BackupPath = Path.Combine(
        AppDataPaths.SharedDirectory,
        "nic-advanced-backup.json");

    /// <summary>
    /// Respaldo existente: el de la carpeta compartida vigente o, si ahí no está, el de la
    /// anterior. Solo se lee; el ajuste se sigue guardando en la carpeta vigente.
    /// </summary>
    private static string ExistingBackupPath => AppDataPaths.ResolveSharedFile("nic-advanced-backup.json");

    public static bool HasRestoreData
    {
        get
        {
            try
            {
                if (!File.Exists(ExistingBackupPath)) return false;
                using var document = JsonDocument.Parse(File.ReadAllText(ExistingBackupPath));
                if (document.RootElement.ValueKind != JsonValueKind.Array
                    || document.RootElement.GetArrayLength() == 0)
                    return false;

                foreach (var entry in document.RootElement.EnumerateArray())
                {
                    if (!entry.TryGetProperty("InterfaceDescription", out var adapter)
                        || string.IsNullOrWhiteSpace(adapter.GetString())
                        || !entry.TryGetProperty("RegistryKeyword", out var keyword)
                        || string.IsNullOrWhiteSpace(keyword.GetString())
                        || !entry.TryGetProperty("OriginalValues", out var values)
                        || values.ValueKind != JsonValueKind.Array)
                        return false;
                }
                return true;
            }
            catch { return false; }
        }
    }

    /// <summary>Comprueba los valores actuales; la mera existencia del respaldo no confirma que el ajuste siga activo.</summary>
    public static bool? DetectApplied()
    {
        var script = """
            $ErrorActionPreference = 'Stop'
            $backupPath = '__EXISTING_BACKUP_PATH__'
            if (!(Test-Path -LiteralPath $backupPath)) {
                $false | ConvertTo-Json -Compress
                return
            }

            $entries = @(Get-Content -LiteralPath $backupPath -Raw | ConvertFrom-Json)
            if ($entries.Count -eq 0) { throw 'El respaldo de propiedades de red está vacío.' }

            foreach ($entry in $entries) {
                $adapter = Get-NetAdapter -Physical -ErrorAction Stop |
                    Where-Object InterfaceDescription -eq $entry.InterfaceDescription |
                    Select-Object -First 1
                if ($null -eq $adapter) { throw ('Adaptador no disponible: ' + $entry.InterfaceDescription) }

                $property = Get-NetAdapterAdvancedProperty -Name $adapter.Name -AllProperties -RegistryKeyword $entry.RegistryKeyword -ErrorAction Stop
                if ($null -eq $property) {
                    $false | ConvertTo-Json -Compress
                    return
                }

                $targetValue = if ($null -ne $entry.PSObject.Properties['TargetValue'] -and -not [string]::IsNullOrWhiteSpace($entry.TargetValue)) { [string]$entry.TargetValue } else { '0' }
                $values = @($property.RegistryValue | ForEach-Object { [string]$_ })
                if ($values -notcontains $targetValue) {
                    $false | ConvertTo-Json -Compress
                    return
                }
            }

            $true | ConvertTo-Json -Compress
            """.Replace("__EXISTING_BACKUP_PATH__", ExistingBackupPath.Replace("'", "''"));

        var result = ShellRunner.PowerShell(script);
        if (!result.ok || !bool.TryParse(result.stdout.Trim(), out var applied))
            return null;
        return applied;
    }

    public static NetworkAdapterTuningResult ApplyLowLatency()
    {
        var script = """
            $ErrorActionPreference = 'Stop'
            $backupPath = '__BACKUP_PATH__'
            $existingBackupPath = '__EXISTING_BACKUP_PATH__'
            if ((Test-Path -LiteralPath $backupPath) -or (Test-Path -LiteralPath $existingBackupPath)) { throw 'Ya existe un respaldo de propiedades de red. Revierte el ajuste antes de volver a aplicarlo.' }

            $wifiSkippedKeys = @('*PowerSaveMode', '*ULPMode', '*FlowControl')
            $targets = @(
                @{ Keyword = '*InterruptModeration'; Value = '0' },
                @{ Keyword = '*EEE'; Value = '0' },
                @{ Keyword = '*FlowControl'; Value = '0' },
                @{ Keyword = '*PowerSaveMode'; Value = '0' },
                @{ Keyword = '*ULPMode'; Value = '0' },
                @{ Keyword = '*GigaLite'; Value = '0' },
                @{ Keyword = '*GreenEthernet'; Value = '0' },
                @{ Keyword = '*RSS'; Value = '1' }
            )
            $entries = [System.Collections.Generic.List[object]]::new()
            $adapterTags = [System.Collections.Generic.List[string]]::new()
            $skipped = 0

            foreach ($adapter in @(Get-NetAdapter -Physical -ErrorAction Stop | Where-Object Status -eq 'Up')) {
                $isWifi = ($adapter.PhysicalMediaType -match '802\.11|Wireless') -or ($adapter.InterfaceDescription -match 'Wi-Fi|Wireless|WLAN')
                $adapterTags.Add(($adapter.Name + $(if ($isWifi) { ' (Wi-Fi)' } else { ' (Ethernet)' })))
                $properties = @(Get-NetAdapterAdvancedProperty -Name $adapter.Name -AllProperties -ErrorAction Stop)
                foreach ($target in $targets) {
                    $keyword = $target.Keyword
                    $targetValue = $target.Value
                    # En Wi-Fi evitamos tocar ahorro de energía / flow control porque suelen causar cortes.
                    if ($isWifi -and ($wifiSkippedKeys -contains $keyword)) { $skipped++; continue }

                    $property = $properties | Where-Object RegistryKeyword -eq $keyword | Select-Object -First 1
                    if ($null -eq $property) { $skipped++; continue }

                    $valid = @($property.ValidRegistryValues | ForEach-Object { [string]$_ })
                    if ($valid -notcontains $targetValue) { $skipped++; continue }

                    $entries.Add([pscustomobject]@{
                        InterfaceDescription = [string]$adapter.InterfaceDescription
                        RegistryKeyword = [string]$keyword
                        DisplayName = [string]$property.DisplayName
                        TargetValue = [string]$targetValue
                        OriginalValues = @($property.RegistryValue | ForEach-Object { [string]$_ })
                    })
                }
            }

            if ($entries.Count -eq 0) { throw 'No hay adaptadores activos con propiedades compatibles que acepten el valor desactivado.' }

            $directory = Split-Path -Parent $backupPath
            New-Item -ItemType Directory -Path $directory -Force | Out-Null
            ConvertTo-Json -InputObject @($entries.ToArray()) -Depth 6 | Set-Content -LiteralPath $backupPath -Encoding UTF8

            $applied = [System.Collections.Generic.List[object]]::new()
            try {
                foreach ($entry in $entries) {
                    $adapter = Get-NetAdapter -Physical -ErrorAction Stop |
                        Where-Object InterfaceDescription -eq $entry.InterfaceDescription |
                        Select-Object -First 1
                    if ($null -eq $adapter) { throw "Adaptador no disponible: $($entry.InterfaceDescription)" }

                    $targetVal = if ($null -ne $entry.PSObject.Properties['TargetValue']) { [string]$entry.TargetValue } else { '0' }
                    Set-NetAdapterAdvancedProperty -Name $adapter.Name -RegistryKeyword $entry.RegistryKeyword -RegistryValue $targetVal -NoRestart -ErrorAction Stop | Out-Null
                    $applied.Add($entry)

                    $current = Get-NetAdapterAdvancedProperty -Name $adapter.Name -AllProperties -RegistryKeyword $entry.RegistryKeyword -ErrorAction Stop
                    if (@($current.RegistryValue | ForEach-Object { [string]$_ }) -notcontains $targetVal) {
                        throw "No se pudo verificar $($entry.RegistryKeyword) en $($adapter.Name)."
                    }
                }
            }
            catch {
                $rollbackErrors = [System.Collections.Generic.List[string]]::new()
                $appliedEntries = @($applied.ToArray())
                [array]::Reverse($appliedEntries)
                foreach ($entry in $appliedEntries) {
                    try {
                        $adapter = Get-NetAdapter -Physical -ErrorAction Stop |
                            Where-Object InterfaceDescription -eq $entry.InterfaceDescription |
                            Select-Object -First 1
                        if ($null -eq $adapter) { throw "Adaptador no disponible: $($entry.InterfaceDescription)" }

                        if (@($entry.OriginalValues).Count -gt 0) {
                            Set-NetAdapterAdvancedProperty -Name $adapter.Name -RegistryKeyword $entry.RegistryKeyword -RegistryValue ([string[]]$entry.OriginalValues) -NoRestart -ErrorAction Stop | Out-Null
                        } else {
                            Reset-NetAdapterAdvancedProperty -Name $adapter.Name -DisplayName $entry.DisplayName -NoRestart -ErrorAction Stop | Out-Null
                        }
                    }
                    catch { $rollbackErrors.Add($_.Exception.Message) }
                }

                if ($rollbackErrors.Count -eq 0) {
                    Remove-Item -LiteralPath $backupPath -Force -ErrorAction SilentlyContinue
                    throw "No se pudo completar el ajuste. Los cambios aplicados se revirtieron. $($_.Exception.Message)"
                }

                throw "Falló el ajuste y la restauración quedó incompleta. El respaldo se conserva en $backupPath. $($_.Exception.Message)"
            }

            Write-Output ("VO_RESULT|APPLIED|{0}|{1}|{2}" -f $entries.Count, $skipped, ($adapterTags -join ', '))
            """.Replace("__BACKUP_PATH__", BackupPath.Replace("'", "''"))
                .Replace("__EXISTING_BACKUP_PATH__", ExistingBackupPath.Replace("'", "''"));

        // Recorre todas las tarjetas y verifica cada propiedad: con varias NIC y WPF
        // lento el ajuste puede pasar del minuto, y un corte a medias dejaría parte
        // de la configuración aplicada sin confirmar.
        var result = ShellRunner.PowerShell(script, 180000);
        if (!result.ok)
            return new(false, result.msg);

        var summary = result.stdout.Trim();
        var parts = summary.Split('|');
        var confirmed = parts.Length >= 4 && parts[0] == "VO_RESULT" && parts[1] == "APPLIED";
        var adaptersNote = parts.Length >= 5 && !string.IsNullOrWhiteSpace(parts[4]) ? $" Adaptadores: {parts[4]}." : "";
        return new(confirmed, confirmed
            ? $"{parts[2]} propiedades ajustadas (incl. RSS); {parts[3]} omitidas.{adaptersNote} Respaldo guardado."
            : "No se confirmó la aplicación de los cambios.");
    }

    public static NetworkAdapterTuningResult Restore()
    {
        var script = """
            $ErrorActionPreference = 'Stop'
            $backupPath = '__EXISTING_BACKUP_PATH__'
            if (!(Test-Path -LiteralPath $backupPath)) { throw 'No existe un respaldo de propiedades de red.' }

            $entries = @(Get-Content -LiteralPath $backupPath -Raw | ConvertFrom-Json)
            if ($entries.Count -eq 0) { throw 'El respaldo de propiedades de red está vacío.' }

            $errors = [System.Collections.Generic.List[string]]::new()
            foreach ($entry in $entries) {
                try {
                    $adapter = Get-NetAdapter -Physical -ErrorAction Stop |
                        Where-Object InterfaceDescription -eq $entry.InterfaceDescription |
                        Select-Object -First 1
                    if ($null -eq $adapter) { throw "Adaptador no disponible: $($entry.InterfaceDescription)" }

                    if (@($entry.OriginalValues).Count -gt 0) {
                        Set-NetAdapterAdvancedProperty -Name $adapter.Name -RegistryKeyword $entry.RegistryKeyword -RegistryValue ([string[]]$entry.OriginalValues) -NoRestart -ErrorAction Stop | Out-Null
                    } else {
                        Reset-NetAdapterAdvancedProperty -Name $adapter.Name -DisplayName $entry.DisplayName -NoRestart -ErrorAction Stop | Out-Null
                    }
                }
                catch { $errors.Add($_.Exception.Message) }
            }

            if ($errors.Count -gt 0) {
                throw ("No se pudieron restaurar todas las propiedades. El respaldo se conserva. " + ($errors -join ' | '))
            }

            Remove-Item -LiteralPath $backupPath -Force -ErrorAction Stop
            Write-Output ("VO_RESULT|RESTORED|{0}" -f $entries.Count)
            """.Replace("__EXISTING_BACKUP_PATH__", ExistingBackupPath.Replace("'", "''"));

        // Mismo margen que en la aplicación: restaurar todas las tarjetas también
        // puede tardar más de un minuto.
        var result = ShellRunner.PowerShell(script, 180000);
        if (!result.ok)
            return new(false, result.msg);

        var summary = result.stdout.Trim();
        return new(summary.StartsWith("VO_RESULT|RESTORED|", StringComparison.Ordinal),
            summary.StartsWith("VO_RESULT|RESTORED|", StringComparison.Ordinal)
                ? summary.Replace("VO_RESULT|RESTORED|", "Propiedades originales restauradas: ", StringComparison.Ordinal)
                : "No se confirmó la restauración.");
    }
}
