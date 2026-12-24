using System;
using System.IO;
using Microsoft.Win32;

namespace GearShift.Services;

public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GearShiftEngine";
    private const string TaskName = "GearShiftEngine";
    private const string TaskPath = @"\GearShift\";

    public static bool IsEnabled()
    {
        if (HasRunValue(ValueName)) return true;
        return TaskExists(TaskName, TaskPath);
    }

    /// <summary>
    /// Configura el arranque del motor. Prefiere una tarea programada con privilegios
    /// elevados para que Windows no muestre UAC al iniciar sesión; si no puede crearla,
    /// usa la clave Run.
    /// </summary>
    public static bool SetEnabled(bool enabled, string? exePath = null)
    {
        if (!enabled)
        {
            DeleteRunEntry();
            return RemoveScheduledTask();
        }

        var executable = exePath;
        var arguments = "--engine --installed";
        if (string.IsNullOrWhiteSpace(executable))
        {
            if (!EngineLauncher.TryGetEngineCommand(out executable, out arguments)) return false;
        }
        else if (!File.Exists(executable))
        {
            return false;
        }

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

    private static void DeleteRunEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            key?.DeleteValue(ValueName, false);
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
    /// Asegura que la tarea programada no pueda detener el motor por inactividad.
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
