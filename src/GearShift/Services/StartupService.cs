using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace GearShift.Services;

public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GearShiftEngine";
    private const string TaskName = "GearShiftEngine";
    private const string TaskPath = @"\GearShift\";

    // Nombres de la versión anterior: se detectan y se migran al vigente.
    private const string LegacyValueName = "VervantOptimizerEngine";
    private const string LegacyTaskName = "VervantOptimizerEngine";
    private const string LegacyTaskPath = @"\VervantOptimizer\";

    public static bool IsEnabled()
    {
        if (HasRunValue(ValueName) || HasRunValue(LegacyValueName)) return true;
        return TaskExists(TaskName, TaskPath) || TaskExists(LegacyTaskName, LegacyTaskPath);
    }

    /// <summary>
    /// Configura el arranque del motor. Prefiere una tarea programada con privilegios
    /// elevados para que Windows no muestre UAC al iniciar sesión; si no puede crearla,
    /// conserva el comportamiento anterior con la clave Run.
    /// </summary>
    public static bool SetEnabled(bool enabled, string? exePath = null)
    {
        if (!enabled)
        {
            DeleteRunEntry();
            var removed = RemoveScheduledTask();
            // También se retira la tarea heredada: si no, el motor seguiría arrancando solo.
            var removedLegacy = RemoveScheduledTask(LegacyTaskName, LegacyTaskPath);
            // Si solo existía la heredada, su retirada también es un resultado correcto.
            return removed || removedLegacy;
        }

        var executable = exePath;
        // El arranque pertenece exclusivamente a la instalación. El marcador explícito
        // evita que el motor creado por Windows se interprete como una copia portátil.
        var arguments = "--engine --installed";
        if (string.IsNullOrWhiteSpace(executable))
        {
            if (!EngineLauncher.TryGetEngineCommand(out executable, out arguments)) return false;
        }
        else if (!File.Exists(executable))
        {
            return false;
        }

        // Retira el arranque antiguo antes de crear la tarea para no duplicar instancias.
        DeleteRunEntry();
        if (RegisterScheduledTask(executable, arguments)) return true;

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (key is null) return false;
            key.SetValue(ValueName, $"\"{executable}\" {arguments}");
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Migra a la denominación vigente el arranque heredado: la entrada Run y la tarea
    /// programada que usaban el nombre anterior. Se conservan el ejecutable y los
    /// argumentos, de modo que el motor sigue arrancando igual que antes. Devuelve
    /// true cuando queda algún arranque heredado pendiente de migrar.
    /// </summary>
    public static bool MigrateLegacyStartup()
    {
        var migrated = false;
        try { migrated |= MigrateLegacyRunValue(); } catch { }
        try { migrated |= MigrateLegacyScheduledTask(); } catch { }
        return migrated;
    }

    /// <summary>Copia la entrada Run heredada a la clave vigente y retira la antigua.</summary>
    private static bool MigrateLegacyRunValue()
    {
        string? command = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            command = key?.GetValue(LegacyValueName) as string;
        }
        catch { }

        if (string.IsNullOrWhiteSpace(command)) return false;

        // El ejecutable heredado puede haber desaparecido del disco o conservar todavía la
        // denominación anterior. Copiar tal cual la orden dejaría el arranque automático
        // apuntando a un archivo inexistente o a la versión antigua, así que se registra el
        // motor vigente.
        var executable = ExtractExecutable(command);
        var executableExists = !string.IsNullOrWhiteSpace(executable) && File.Exists(executable);
        if (!executableExists || !UsesCurrentName(executable!))
        {
            if (EngineLauncher.TryGetEngineCommand(out var currentExecutable, out var currentArguments))
            {
                command = $"\"{currentExecutable}\" {currentArguments}";
            }
            else if (!executableExists)
            {
                // Sin motor vigente resoluble y sin ejecutable heredado, la entrada no
                // puede arrancar nada: se retira para que la interfaz no muestre un
                // arranque activo que en realidad no funciona.
                DeleteLegacyRunValue();
                return false;
            }
            // Si el ejecutable heredado existe pero no se puede resolver el vigente, se
            // conserva la orden original: al menos el arranque sigue funcionando.
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (key is null) return false;
            if (key.GetValue(ValueName) is null) key.SetValue(ValueName, command);
            key.DeleteValue(LegacyValueName, false);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// True si el ejecutable ya usa la denominación vigente. Si el arranque heredado
    /// apunta a un binario con el nombre anterior, se cambia al motor actual para que no
    /// siga arrancando la versión antigua.
    /// </summary>
    private static bool UsesCurrentName(string executable)
    {
        try
        {
            var fileName = Path.GetFileName(executable);
            return !string.IsNullOrWhiteSpace(fileName)
                && fileName.Contains("GearShift", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Retira solo la entrada Run heredada.</summary>
    private static void DeleteLegacyRunValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            key?.DeleteValue(LegacyValueName, false);
        }
        catch { }
    }

    /// <summary>Extrae el ejecutable de una orden de arranque ("C:\app.exe" --engine).</summary>
    private static string? ExtractExecutable(string command)
    {
        var trimmed = command.Trim();
        if (trimmed.StartsWith("\"", StringComparison.Ordinal))
        {
            var end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed[1..end] : null;
        }

        var space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    /// <summary>
    /// Sustituye la tarea programada heredada por la vigente conservando su acción
    /// (mismo ejecutable y argumentos). Solo se retira la antigua cuando el arranque
    /// nuevo queda en pie, para no dejar al equipo sin motor.
    /// </summary>
    private static bool MigrateLegacyScheduledTask()
    {
        var legacy = ReadScheduledTask(LegacyTaskName, LegacyTaskPath);
        if (legacy is null) return false;
        if (string.IsNullOrWhiteSpace(legacy.Execute)) return false;
        // Una tarea heredada deshabilitada no arranca nada: se deja intacta.
        if (legacy.Disabled) return false;

        // Si el ejecutable heredado ya no está en disco o conserva la denominación
        // anterior, se registra el motor vigente.
        var executable = legacy.Execute;
        var arguments = legacy.Arguments;
        var executableExists = File.Exists(executable);
        if (!executableExists || !UsesCurrentName(executable))
        {
            if (EngineLauncher.TryGetEngineCommand(out executable, out arguments))
            {
                // El arranque pasa al motor vigente.
            }
            else if (!executableExists)
            {
                // La tarea no puede arrancar nada (su ejecutable no existe) y no hay motor
                // vigente al que apuntar: se retira para no dejar un arranque inservible
                // que la interfaz muestra como activo.
                RemoveScheduledTask(LegacyTaskName, LegacyTaskPath);
                return false;
            }
            // Si el ejecutable heredado existe pero no se puede resolver el vigente, se
            // conserva la acción original: al menos el arranque sigue funcionando.
        }

        if (!TaskExists(TaskName, TaskPath))
        {
            if (!RegisterScheduledTask(executable, arguments)) return false;
        }

        if (!TaskExists(TaskName, TaskPath)) return false;

        RemoveScheduledTask(LegacyTaskName, LegacyTaskPath);
        return true;
    }

    private static bool HasRunValue(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return key?.GetValue(name) is not null;
        }
        catch { return false; }
    }

    private static bool TaskExists(string taskName, string taskPath)
    {
        var result = ShellRunner.PowerShell(
            "$null -ne (Get-ScheduledTask -TaskName '" + taskName + "' -TaskPath '" + taskPath + "' -ErrorAction SilentlyContinue)");
        return result.ok && result.stdout.Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Lee la acción de una tarea programada. Devuelve null si no existe.</summary>
    private static ScheduledTaskInfo? ReadScheduledTask(string taskName, string taskPath)
    {
        var script = """
            $task = Get-ScheduledTask -TaskName '__TASK__' -TaskPath '__PATH__' -ErrorAction SilentlyContinue
            if ($null -eq $task) { 'EXISTS=False'; exit 0 }
            $action = @($task.Actions)[0]
            'EXISTS=True'
            'STATE=' + $task.State
            'EXECUTE=' + $action.Execute
            'ARGUMENTS=' + $action.Arguments
            """.Replace("__TASK__", taskName)
                .Replace("__PATH__", taskPath);
        var result = ShellRunner.PowerShell(script, 30000);
        if (!result.ok) return null;

        var info = new ScheduledTaskInfo();
        foreach (var line in result.stdout.Split('\n'))
        {
            var text = line.Trim('\r', ' ');
            if (text.StartsWith("EXISTS=", StringComparison.OrdinalIgnoreCase))
                info.Exists = text.EndsWith("True", StringComparison.OrdinalIgnoreCase);
            else if (text.StartsWith("STATE=", StringComparison.OrdinalIgnoreCase))
                info.State = text["STATE=".Length..];
            else if (text.StartsWith("EXECUTE=", StringComparison.OrdinalIgnoreCase))
                info.Execute = text["EXECUTE=".Length..];
            else if (text.StartsWith("ARGUMENTS=", StringComparison.OrdinalIgnoreCase))
                info.Arguments = text["ARGUMENTS=".Length..];
        }

        return info.Exists ? info : null;
    }

    private sealed class ScheduledTaskInfo
    {
        public bool Exists { get; set; }
        public string State { get; set; } = "";
        public string Execute { get; set; } = "";
        public string Arguments { get; set; } = "";

        /// <summary>True si la tarea está deshabilitada y por tanto no arranca nada.</summary>
        public bool Disabled => State.Contains("Disabled", StringComparison.OrdinalIgnoreCase);
    }

    private static void DeleteRunEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            key?.DeleteValue(ValueName, false);
            key?.DeleteValue(LegacyValueName, false);
        }
        catch { }
    }

    private static bool RegisterScheduledTask(string executable, string arguments)
    {
        var script = """
            $ErrorActionPreference = 'Stop'
            $exe = __EXE__
            $engineArguments = __ARGS__
            $user = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
            $action = New-ScheduledTaskAction -Execute $exe -Argument $engineArguments
            $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
            $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
            $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -DontStopOnIdleEnd -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
            Register-ScheduledTask -TaskName '__TASK__' -TaskPath '__PATH__' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
            'OK'
            """.Replace("__EXE__", Quote(executable))
                .Replace("__ARGS__", Quote(arguments))
                .Replace("__TASK__", TaskName)
                .Replace("__PATH__", TaskPath);
        var result = ShellRunner.PowerShell(script, 30000);
        return result.ok;
    }

    /// <summary>
    /// Asegura que la tarea programada no pueda detener el motor. Las tareas antiguas se
    /// creaban con «detener al terminar el tiempo de inactividad»: el programador de tareas
    /// mataba el motor a los 10 minutos sin actividad del usuario y el ventilador se quedaba
    /// fijado en manual. Solo se ajustan los ajustes de la tarea; la acción y el inicio se
    /// conservan tal como los dejó el usuario.
    /// </summary>
    public static string EnsureTaskPersists()
    {
        var script = """
            $existing = Get-ScheduledTask -TaskName '__TASK__' -TaskPath '__PATH__' -ErrorAction SilentlyContinue
            if ($null -eq $existing) { 'MISSING'; exit 0 }
            $xml = Export-ScheduledTask -TaskName '__TASK__' -TaskPath '__PATH__'
            if ($xml -notmatch '<StopOnIdleEnd>true</StopOnIdleEnd>') { 'OK'; exit 0 }
            $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -DontStopOnIdleEnd -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
            Set-ScheduledTask -TaskName '__TASK__' -TaskPath '__PATH__' -Settings $settings | Out-Null
            'FIXED'
            """.Replace("__TASK__", TaskName)
                .Replace("__PATH__", TaskPath);
        var result = ShellRunner.PowerShell(script, 30000);
        if (!result.ok) return "ERROR";
        var status = result.stdout.Trim();
        return string.IsNullOrWhiteSpace(status) ? "OK" : status;
    }

    private static bool RemoveScheduledTask(string taskName = TaskName, string taskPath = TaskPath)
    {
        var script = """
            $existing = Get-ScheduledTask -TaskName '__TASK__' -TaskPath '__PATH__' -ErrorAction SilentlyContinue
            if ($null -ne $existing) {
                Unregister-ScheduledTask -TaskName '__TASK__' -TaskPath '__PATH__' -Confirm:$false -ErrorAction Stop
            }
            'OK'
            """.Replace("__TASK__", taskName)
                .Replace("__PATH__", taskPath);
        var result = ShellRunner.PowerShell(script, 30000);
        return result.ok;
    }

    private static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
}
