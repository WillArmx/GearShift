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
                # Windows solo admite un punto cada 24 h: si lo omite, avisa pero no da error.
                $before = [int]((Get-ComputerRestorePoint -ErrorAction SilentlyContinue | Measure-Object SequenceNumber -Maximum).Maximum)
                Checkpoint-Computer -Description '__DESC__' -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop -WarningAction SilentlyContinue
                $after = [int]((Get-ComputerRestorePoint -ErrorAction SilentlyContinue | Measure-Object SequenceNumber -Maximum).Maximum)
                if ($after -gt $before) { Write-Output 'OK' } else { Write-Output 'SKIPPED' }
            }
            catch {
                [Console]::Error.WriteLine($_.Exception.Message)
                exit 1
            }
            """.Replace("__DESC__", safeDescription);

        var result = ShellRunner.PowerShell(script, 120000);
        if (result.ok && result.stdout.Contains("OK", StringComparison.OrdinalIgnoreCase))
            return (true, L.Tr("Punto de restauración creado."));
        if (result.ok && result.stdout.Contains("SKIPPED", StringComparison.OrdinalIgnoreCase))
            return (false, L.Tr("Windows no creó un punto nuevo: normalmente solo permite uno cada 24 horas. El último que existe es anterior a este momento."));

        var error = string.IsNullOrWhiteSpace(result.msg) ? result.stdout.Trim() : result.msg;
        return (false, L.Tr("No se pudo crear el punto de restauración: {0}", error));
    }
}
