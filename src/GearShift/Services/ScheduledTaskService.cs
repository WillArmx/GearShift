using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed record ScheduledTaskResult(bool Success, string Message);

/// <summary>
/// Deshabilita tareas programadas de telemetría y guarda su estado original para poder restaurarlas.
/// </summary>
public static class ScheduledTaskService
{
    public static readonly (string Path, string Name)[] TelemetryTasks =
    {
        (@"\Microsoft\Windows\Application Experience", "Microsoft Compatibility Appraiser"),
        (@"\Microsoft\Windows\Application Experience", "ProgramDataUpdater"),
        (@"\Microsoft\Windows\Autochk", "Proxy"),
        (@"\Microsoft\Windows\Customer Experience Improvement Program", "Consolidator"),
        (@"\Microsoft\Windows\Customer Experience Improvement Program", "UsbCeip"),
        (@"\Microsoft\Windows\DiskDiagnostic", "Microsoft-Windows-DiskDiagnosticDataCollector"),
        (@"\Microsoft\Windows\Feedback\Siuf", "DmClient"),
        (@"\Microsoft\Windows\Feedback\Siuf", "DmClientOnScenarioDownload"),
        (@"\Microsoft\Windows\Windows Error Reporting", "QueueReporting")
    };

    public static readonly (string Path, string Name)[] MaintenanceTasks =
    {
        (@"\Microsoft\Windows\Application Experience", "StartupAppTask"),
        (@"\Microsoft\Windows\Application Experience", "PcaPatchDbTask"),
        (@"\Microsoft\Windows\Maintenance", "WinSAT"),
        (@"\Microsoft\Windows\Maps", "MapsToastTask"),
        (@"\Microsoft\Windows\Maps", "MapsUpdateTask")
    };

    private static readonly string BackupPath = Path.Combine(
        AppDataPaths.SharedDirectory,
        "scheduled-task-backup.json");

    private static readonly string MaintenanceBackupPath = Path.Combine(
        AppDataPaths.SharedDirectory,
        "maintenance-task-backup.json");

    public static bool HasMaintenanceRestoreData => HasValidBackup(MaintenanceBackupPath);

    /// <summary>Solo hay restauración si el respaldo contiene tareas válidas.</summary>
    public static bool HasRestoreData => HasValidBackup(BackupPath);

    private static bool HasValidBackup(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Array
                || document.RootElement.GetArrayLength() == 0)
                return false;

            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (!entry.TryGetProperty("Path", out var p)
                    || string.IsNullOrWhiteSpace(p.GetString())
                    || !entry.TryGetProperty("Name", out var n)
                    || string.IsNullOrWhiteSpace(n.GetString()))
                    return false;
            }
            return true;
        }
        catch { return false; }
    }

    public static ScheduledTaskResult Apply() => ApplySet(TelemetryTasks, BackupPath, "telemetría");

    public static ScheduledTaskResult Restore() => RestoreSet(BackupPath, "telemetría");

    public static bool? DetectApplied() => DetectSet(TelemetryTasks);

    public static ScheduledTaskResult ApplyMaintenance() => ApplySet(MaintenanceTasks, MaintenanceBackupPath, "mantenimiento");

    public static ScheduledTaskResult RestoreMaintenance() => RestoreSet(MaintenanceBackupPath, "mantenimiento");

    public static bool? DetectMaintenanceApplied() => DetectSet(MaintenanceTasks);

    private static ScheduledTaskResult ApplySet((string Path, string Name)[] tasks, string backupPath, string label)
    {
        var result = ShellRunner.PowerShell(BuildApplyScript(tasks, backupPath), 120000);
        if (!result.ok)
        {
            if (HasValidBackup(backupPath))
            {
                var rollback = RestoreSet(backupPath, label);
                return new(false, rollback.Success
                    ? L.Tr("No se pudieron deshabilitar todas las tareas de {0}. Se restauró el estado anterior: {1}", L.Tr(label), result.msg)
                    : L.Tr("No se pudieron deshabilitar todas las tareas de {0} y la restauración quedó incompleta: {1}", L.Tr(label), result.msg));
            }
            return new(false, result.msg);
        }

        var parts = result.stdout.Trim().Split('|');
        return parts.Length == 4 && parts[0] == "VO_RESULT" && parts[1] == "APPLIED"
            ? new(true, L.Tr("Tareas de {0} deshabilitadas: {1} de {2} presentes.", L.Tr(label), parts[3], parts[2]))
            : new(false, L.Tr("No se confirmó el estado de las tareas de {0}.", L.Tr(label)));
    }

    private static ScheduledTaskResult RestoreSet(string backupPath, string label)
    {
        var result = ShellRunner.PowerShell(BuildRestoreScript(backupPath), 120000);
        if (!result.ok) return new(false, result.msg);

        var parts = result.stdout.Trim().Split('|');
        return parts.Length == 3 && parts[0] == "VO_RESULT" && parts[1] == "RESTORED"
            ? new(true, L.Tr("Tareas de {0} restauradas: {1}.", L.Tr(label), parts[2]))
            : new(false, L.Tr("No se confirmó la restauración de las tareas de {0}.", L.Tr(label)));
    }

    private static bool? DetectSet((string Path, string Name)[] tasks)
    {
        var result = ShellRunner.PowerShell(BuildDetectScript(tasks), 120000);
        if (!result.ok || string.IsNullOrWhiteSpace(result.stdout)) return null;
        return bool.TryParse(result.stdout.Trim(), out var value) ? value : null;
    }

    private static string BuildTargets((string Path, string Name)[] tasks)
    {
        var script = new StringBuilder();
        script.AppendLine("$targets = @(");
        foreach (var (path, name) in tasks)
        {
            // Get-ScheduledTask/Disable-ScheduledTask esperan la ruta con barra final.
            var taskPath = path.EndsWith("\\", StringComparison.Ordinal) ? path : path + "\\";
            script.AppendLine("    [pscustomobject]@{ Path = '" + Escape(taskPath) + "'; Name = '" + Escape(name) + "' }");
        }
        script.AppendLine(")");
        return script.ToString();
    }

    private static string Escape(string value) => value.Replace("'", "''");

    private static string BuildApplyScript((string Path, string Name)[] tasks, string backupPath)
    {
        var script = new StringBuilder();
        script.AppendLine("$backupPath = '" + Escape(backupPath) + "'");
        script.Append(BuildTargets(tasks));
        script.AppendLine("$found = [System.Collections.Generic.List[object]]::new()");
        script.AppendLine("$entries = [System.Collections.Generic.List[object]]::new()");
        script.AppendLine("if (Test-Path -LiteralPath $backupPath) {");
        script.AppendLine("    try {");
        script.AppendLine("        foreach ($old in @(Get-Content -LiteralPath $backupPath -Raw | ConvertFrom-Json)) {");
        script.AppendLine("            if ($null -ne $old.Path -and $null -ne $old.Name) { $entries.Add($old) }");
        script.AppendLine("        }");
        script.AppendLine("    } catch { throw 'El respaldo de tareas existente no es válido. Revierte o elimínalo antes de volver a aplicar.' }");
        script.AppendLine("}");
        script.AppendLine("foreach ($target in $targets) {");
        script.AppendLine("    $task = Get-ScheduledTask -TaskPath $target.Path -TaskName $target.Name -ErrorAction SilentlyContinue");
        script.AppendLine("    if ($null -eq $task) { continue }");
        script.AppendLine("    $found.Add([pscustomobject]@{ Path = $target.Path; Name = $target.Name; WasEnabled = ($task.State -ne 'Disabled') })");
        script.AppendLine("    $known = @($entries | Where-Object { $_.Path -eq $target.Path -and $_.Name -eq $target.Name })");
        script.AppendLine("    if ($known.Count -eq 0) {");
        script.AppendLine("        $entries.Add([pscustomobject]@{ Path = $target.Path; Name = $target.Name; WasEnabled = ($task.State -ne 'Disabled') })");
        script.AppendLine("    }");
        script.AppendLine("}");
        script.AppendLine("if ($found.Count -eq 0) { throw 'No se encontraron tareas de telemetría en este equipo.' }");
        script.AppendLine("$directory = Split-Path -Parent $backupPath");
        script.AppendLine("New-Item -ItemType Directory -Path $directory -Force | Out-Null");
        script.AppendLine("ConvertTo-Json -InputObject @($entries.ToArray()) -Depth 4 | Set-Content -LiteralPath $backupPath -Encoding UTF8");
        script.AppendLine("$errors = @()");
        script.AppendLine("$changed = 0");
        script.AppendLine("foreach ($entry in $found) {");
        script.AppendLine("    if (-not $entry.WasEnabled) { continue }");
        script.AppendLine("    try {");
        script.AppendLine("        Disable-ScheduledTask -TaskPath $entry.Path -TaskName $entry.Name -ErrorAction Stop | Out-Null");
        script.AppendLine("        $changed++");
        script.AppendLine("    } catch { $errors += ($entry.Path + $entry.Name + ': ' + $_.Exception.Message) }");
        script.AppendLine("}");
        script.AppendLine("if ($errors.Count -gt 0) { throw ($errors -join ' | ') }");
        script.AppendLine("Write-Output ('VO_RESULT|APPLIED|' + $found.Count + '|' + $changed)");
        return script.ToString();
    }

    private static string BuildRestoreScript(string existingBackupPath)
    {
        var script = new StringBuilder();
        script.AppendLine("$backupPath = '" + Escape(existingBackupPath) + "'");
        script.AppendLine("if (!(Test-Path -LiteralPath $backupPath)) { throw 'No existe un respaldo de tareas programadas.' }");
        script.AppendLine("$entries = @(Get-Content -LiteralPath $backupPath -Raw | ConvertFrom-Json)");
        script.AppendLine("if ($entries.Count -eq 0) { throw 'El respaldo de tareas está vacío.' }");
        script.AppendLine("$errors = @()");
        script.AppendLine("$restored = 0");
        script.AppendLine("foreach ($entry in $entries) {");
        script.AppendLine("    if (-not $entry.WasEnabled) { continue }");
        script.AppendLine("    $task = Get-ScheduledTask -TaskPath $entry.Path -TaskName $entry.Name -ErrorAction SilentlyContinue");
        script.AppendLine("    if ($null -eq $task) { continue }");
        script.AppendLine("    try {");
        script.AppendLine("        if ($task.State -eq 'Disabled') { Enable-ScheduledTask -TaskPath $entry.Path -TaskName $entry.Name -ErrorAction Stop | Out-Null }");
        script.AppendLine("        $restored++");
        script.AppendLine("    } catch { $errors += ($entry.Path + $entry.Name + ': ' + $_.Exception.Message) }");
        script.AppendLine("}");
        script.AppendLine("if ($errors.Count -gt 0) { throw ($errors -join ' | ') }");
        script.AppendLine("Remove-Item -LiteralPath $backupPath -Force -ErrorAction Stop");
        script.AppendLine("Write-Output ('VO_RESULT|RESTORED|' + $restored)");
        return script.ToString();
    }

    private static string BuildDetectScript((string Path, string Name)[] tasks)
    {
        var script = new StringBuilder();
        script.Append(BuildTargets(tasks));
        script.AppendLine("$present = 0");
        script.AppendLine("$enabled = 0");
        script.AppendLine("foreach ($target in $targets) {");
        script.AppendLine("    $task = Get-ScheduledTask -TaskPath $target.Path -TaskName $target.Name -ErrorAction SilentlyContinue");
        script.AppendLine("    if ($null -eq $task) { continue }");
        script.AppendLine("    $present++");
        script.AppendLine("    if ($task.State -ne 'Disabled') { $enabled++ }");
        script.AppendLine("}");
        script.AppendLine("if ($present -eq 0) { return }");
        script.AppendLine("[bool]($enabled -eq 0) | ConvertTo-Json -Compress");
        return script.ToString();
    }
}
