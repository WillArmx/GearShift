using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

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

    private static readonly string BackupPath = Path.Combine(
        AppDataPaths.SharedDirectory,
        "scheduled-task-backup.json");

    /// <summary>
    /// Respaldo existente: el de la carpeta compartida vigente o, si ahí no está, el de la
    /// anterior. Solo se lee; las escrituras van siempre a la carpeta vigente.
    /// </summary>
    private static string ExistingBackupPath => AppDataPaths.ResolveSharedFile("scheduled-task-backup.json");

    /// <summary>Solo hay restauración si el respaldo contiene tareas válidas.</summary>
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
                    if (!entry.TryGetProperty("Path", out var path)
                        || string.IsNullOrWhiteSpace(path.GetString())
                        || !entry.TryGetProperty("Name", out var name)
                        || string.IsNullOrWhiteSpace(name.GetString()))
                        return false;
                }
                return true;
            }
            catch { return false; }
        }
    }

    public static ScheduledTaskResult Apply()
    {
        var result = ShellRunner.PowerShell(BuildApplyScript(), 120000);
        if (!result.ok)
        {
            // Si el script alcanzó a guardar el respaldo, intenta dejar las tareas como estaban.
            if (HasRestoreData)
            {
                var rollback = Restore();
                return new(false, rollback.Success
                    ? "No se pudieron deshabilitar todas las tareas. Se restauró el estado anterior: " + result.msg
                    : "No se pudieron deshabilitar todas las tareas y la restauración quedó incompleta: " + result.msg);
            }
            return new(false, result.msg);
        }

        var parts = result.stdout.Trim().Split('|');
        return parts.Length == 4 && parts[0] == "VO_RESULT" && parts[1] == "APPLIED"
            ? new(true, $"Tareas de telemetría deshabilitadas: {parts[3]} de {parts[2]} presentes.")
            : new(false, "No se confirmó el estado de las tareas de telemetría.");
    }

    public static ScheduledTaskResult Restore()
    {
        var result = ShellRunner.PowerShell(BuildRestoreScript(), 120000);
        if (!result.ok) return new(false, result.msg);

        var parts = result.stdout.Trim().Split('|');
        return parts.Length == 3 && parts[0] == "VO_RESULT" && parts[1] == "RESTORED"
            ? new(true, $"Tareas de telemetría restauradas: {parts[2]}.")
            : new(false, "No se confirmó la restauración de las tareas de telemetría.");
    }

    public static bool? DetectApplied()
    {
        var result = ShellRunner.PowerShell(BuildDetectScript(), 120000);
        if (!result.ok || string.IsNullOrWhiteSpace(result.stdout)) return null;
        return bool.TryParse(result.stdout.Trim(), out var value) ? value : null;
    }

    private static string BuildTargets()
    {
        var script = new StringBuilder();
        script.AppendLine("$targets = @(");
        foreach (var (path, name) in TelemetryTasks)
        {
            // Get-ScheduledTask/Disable-ScheduledTask esperan la ruta con barra final.
            var taskPath = path.EndsWith("\\", StringComparison.Ordinal) ? path : path + "\\";
            script.AppendLine("    [pscustomobject]@{ Path = '" + Escape(taskPath) + "'; Name = '" + Escape(name) + "' }");
        }
        script.AppendLine(")");
        return script.ToString();
    }

    private static string Escape(string value) => value.Replace("'", "''");

    private static string BuildApplyScript()
    {
        var script = new StringBuilder();
        script.AppendLine("$backupPath = '" + Escape(BackupPath) + "'");
        script.Append(BuildTargets());
        script.AppendLine("$found = [System.Collections.Generic.List[object]]::new()");
        script.AppendLine("foreach ($target in $targets) {");
        script.AppendLine("    $task = Get-ScheduledTask -TaskPath $target.Path -TaskName $target.Name -ErrorAction SilentlyContinue");
        script.AppendLine("    if ($null -eq $task) { continue }");
        script.AppendLine("    $found.Add([pscustomobject]@{ Path = $target.Path; Name = $target.Name; WasEnabled = ($task.State -ne 'Disabled') })");
        script.AppendLine("}");
        script.AppendLine("if ($found.Count -eq 0) { throw 'No se encontraron tareas de telemetría en este equipo.' }");
        script.AppendLine("$directory = Split-Path -Parent $backupPath");
        script.AppendLine("New-Item -ItemType Directory -Path $directory -Force | Out-Null");
        script.AppendLine("ConvertTo-Json -InputObject @($found.ToArray()) -Depth 4 | Set-Content -LiteralPath $backupPath -Encoding UTF8");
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

    private static string BuildRestoreScript()
    {
        var script = new StringBuilder();
        script.AppendLine("$backupPath = '" + Escape(ExistingBackupPath) + "'");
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

    private static string BuildDetectScript()
    {
        var script = new StringBuilder();
        script.Append(BuildTargets());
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
