using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed record NetworkAdapterTuningResult(bool Success, string Message);

public static class NetworkAdapterTuningService
{
    private static readonly string BackupPath = Path.Combine(
        AppDataPaths.SharedDirectory,
        "nic-advanced-backup.json");

    public static bool HasRestoreData
    {
        get
        {
            PruneRetiredRssEntries();
            try
            {
                if (!File.Exists(BackupPath)) return false;
                using var document = JsonDocument.Parse(File.ReadAllText(BackupPath));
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
        PruneRetiredRssEntries();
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
            """.Replace("__EXISTING_BACKUP_PATH__", BackupPath.Replace("'", "''"));

        var result = ShellRunner.PowerShell(script);
        if (!result.ok || !bool.TryParse(result.stdout.Trim(), out var applied))
            return null;
        return applied;
    }

    public static NetworkAdapterTuningResult ApplyLowLatency()
    {
        PruneRetiredRssEntries();
        var script = """
            $ErrorActionPreference = 'Stop'
            $backupPath = '__BACKUP_PATH__'
            if (Test-Path -LiteralPath $backupPath) { throw 'Ya existe un respaldo de propiedades de red. Revierte el ajuste antes de volver a aplicarlo.' }

            $targets = @(
                @{ Keyword = '*InterruptModeration'; Value = '0' },
                @{ Keyword = '*EEE'; Value = '0' },
                @{ Keyword = '*FlowControl'; Value = '0' },
                @{ Keyword = '*PowerSaveMode'; Value = '0' },
                @{ Keyword = '*ULPMode'; Value = '0' },
                @{ Keyword = '*GigaLite'; Value = '0' },
                @{ Keyword = '*GreenEthernet'; Value = '0' }
                // RSS queda fuera: la página Latencia y Red lo controla por adaptador, con
                // colas y afinidad propias, y un segundo respaldo pisaría esa configuración.
            )
            $entries = [System.Collections.Generic.List[object]]::new()
            $adapterTags = [System.Collections.Generic.List[string]]::new()
            $skipped = 0

            foreach ($adapter in @(Get-NetAdapter -Physical -ErrorAction Stop | Where-Object Status -eq 'Up')) {
                $isWifi = ($adapter.PhysicalMediaType -match '802\.11|Wireless') -or ($adapter.InterfaceDescription -match 'Wi-Fi|Wireless|WLAN')
                $adapterTags.Add(($adapter.Name + $(if ($isWifi) { ' (Wi-Fi)' } else { ' (Ethernet)' })))
                # El Wi-Fi no se toca: desactivar Interrupt Moderation o EEE en una tarjeta
                # inalámbrica puede bajar el caudal y causar cortes y tirones.
                if ($isWifi) { $skipped += $targets.Count; continue }

                $properties = @(Get-NetAdapterAdvancedProperty -Name $adapter.Name -AllProperties -ErrorAction Stop)
                foreach ($target in $targets) {
                    $keyword = $target.Keyword
                    $targetValue = $target.Value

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

            if ($entries.Count -eq 0) { throw 'No hay adaptadores Ethernet activos con propiedades compatibles que acepten el valor desactivado.' }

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
            """.Replace("__BACKUP_PATH__", BackupPath.Replace("'", "''"));

        // Recorre todas las tarjetas y verifica cada propiedad: con varias NIC y WPF
        // lento el ajuste puede pasar del minuto, y un corte a medias dejaría parte
        // de la configuración aplicada sin confirmar.
        var result = ShellRunner.PowerShell(script, 180000);
        if (!result.ok)
            return new(false, result.msg);

        var summary = result.stdout.Trim();
        var parts = summary.Split('|');
        var confirmed = parts.Length >= 4 && parts[0] == "VO_RESULT" && parts[1] == "APPLIED";
        var adaptersNote = parts.Length >= 5 && !string.IsNullOrWhiteSpace(parts[4])
            ? L.Tr(" Adaptadores: {0}.", parts[4]) : "";
        return new(confirmed, confirmed
            ? L.Tr("{0} propiedades ajustadas; {1} omitidas.{2} Respaldo guardado.", parts[2], parts[3], adaptersNote)
            : L.Tr("No se confirmó la aplicación de los cambios."));
    }

    /// <summary>
    /// Migración: este ajuste ya no controla RSS (lo hace la página Latencia y Red con su propio
    /// respaldo). Se quitan del respaldo antiguo esas entradas para que una reversión no pise
    /// la alineación de colas. Si solo contenía RSS, el respaldo se borra.
    /// </summary>
    private static void PruneRetiredRssEntries()
    {
        try
        {
            var path = BackupPath;
            if (!File.Exists(path)) return;
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonArray entries) return;

            var removed = false;
            for (var i = entries.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(entries[i]?["RegistryKeyword"]?.GetValue<string>(), "*RSS",
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                entries.RemoveAt(i);
                removed = true;
            }

            if (!removed) return;
            if (entries.Count == 0)
            {
                File.Delete(path);
                return;
            }
            File.WriteAllText(path, entries.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public static NetworkAdapterTuningResult Restore()
    {
        PruneRetiredRssEntries();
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
            """.Replace("__EXISTING_BACKUP_PATH__", BackupPath.Replace("'", "''"));

        // Mismo margen que en la aplicación: restaurar todas las tarjetas también
        // puede tardar más de un minuto.
        var result = ShellRunner.PowerShell(script, 180000);
        if (!result.ok)
            return new(false, result.msg);

        var summary = result.stdout.Trim();
        var restored = summary.StartsWith("VO_RESULT|RESTORED|", StringComparison.Ordinal);
        return new(restored,
            restored
                ? L.Tr("Propiedades originales restauradas: {0}",
                    summary.Replace("VO_RESULT|RESTORED|", "", StringComparison.Ordinal))
                : L.Tr("No se confirmó la restauración."));
    }
}
