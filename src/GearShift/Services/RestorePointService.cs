using System;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public static class RestorePointService
{
    public static (bool ok, string message) Create(string description = "GearShift - Punto de restauración")
    {
        var safeDescription = description.Replace("'", "''");
        var script = """
            try {
                Enable-ComputerRestore -Drive "$env:SystemDrive\" -ErrorAction Stop
                Checkpoint-Computer -Description '__DESC__' -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop
                Write-Output 'OK'
            }
            catch {
                [Console]::Error.WriteLine($_.Exception.Message)
                exit 1
            }
            """.Replace("__DESC__", safeDescription);

        var result = ShellRunner.PowerShell(script, 120000);
        if (result.ok && result.stdout.Contains("OK", StringComparison.OrdinalIgnoreCase))
            return (true, L.Tr("Punto de restauración creado."));

        var error = string.IsNullOrWhiteSpace(result.msg) ? result.stdout.Trim() : result.msg;
        return (false, L.Tr("No se pudo crear el punto de restauración: {0}", error));
    }
}
