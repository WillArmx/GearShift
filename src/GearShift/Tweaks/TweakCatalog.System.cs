using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using GearShift.Models;
using GearShift.Services;

namespace GearShift.Tweaks;

public static partial class TweakCatalog
{
    private static Tweak DeliveryOptimizationTweak() => new()
    {
        Id = "privacy.delivery_optimization",
        Name = "Limitar Delivery Optimization (no subir actualizaciones a otros PCs)",
        Description = "Evita compartir actualizaciones descargadas con otros equipos por Internet (modo solo HTTP/0).",
        Category = TweakCategory.Privacidad,
        Risk = RiskLevel.Seguro,
        Recommended = true,
        Apply = ctx =>
        {
            const string sub = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization";
            if (!ctx.Backup.BackupRegistryValue("privacy.delivery_optimization", RegistryHive.LocalMachine, "64", sub, "DODownloadMode"))
                return new(false, "No se pudo guardar el respaldo de Delivery Optimization.");
            var written = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "DODownloadMode", 0, RegistryValueKind.DWord);
            if (!written)
            {
                ctx.Backup.RestoreRegistryForTweak("privacy.delivery_optimization");
                return new(false, "No se pudo cambiar Delivery Optimization.");
            }
            return new(true, "Delivery Optimization limitado (modo 0).");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("privacy.delivery_optimization");
            return new(restored, restored ? "Se recuperó la configuración anterior." : "No se pudo recuperar la configuración anterior.");
        },
        Detect = ctx =>
        {
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64",
                @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", out var v))
                return null;
            return v is not null && Convert.ToInt32(v) == 0;
        }
    };


    private static Tweak CleanupTempTweak() => new()
    {
        Id = "system.cleanup_temp",
        Name = "Limpiar temporales (+24 h) y caché DirectX",
        Description = "Elimina recursivamente archivos temporales con más de 24 h en TEMP y Windows\\Temp, además de caché antigua de shaders DirectX (D3DSCache). Acción puntual.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        Reversible = false,
        IsAction = true,
        Apply = ctx =>
        {
            int deleted = 0;
            long freedBytes = 0;
            var cutoff24h = DateTime.UtcNow.AddHours(-24);
            var cutoff48h = DateTime.UtcNow.AddHours(-48);

            var tempPaths = new[] { Environment.GetEnvironmentVariable("TEMP"), @"C:\Windows\Temp" }
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p!)
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var root in tempPaths)
            {
                CleanDirectoryOlderThan(root, cutoff24h, ref deleted, ref freedBytes, deleteRoot: false);
            }

            var d3dCache = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "D3DSCache");
            if (Directory.Exists(d3dCache))
                CleanDirectoryOlderThan(d3dCache, cutoff48h, ref deleted, ref freedBytes, deleteRoot: false);

            var freedMb = freedBytes / (1024.0 * 1024.0);
            return new(true, $"Limpieza completada: {deleted} elementos eliminados ({freedMb:0.#} MB liberados).");
        },
        Detect = _ => null
    };

    private static void CleanDirectoryOlderThan(string path, DateTime cutoffUtc, ref int deleted, ref long freedBytes, bool deleteRoot)
    {
        if (!Directory.Exists(path)) return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(path))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.LastWriteTimeUtc >= cutoffUtc) continue;
                    var len = info.Length;
                    info.Delete();
                    deleted++;
                    freedBytes += len;
                }
                catch { }
            }

            foreach (var dir in Directory.EnumerateDirectories(path))
            {
                CleanDirectoryOlderThan(dir, cutoffUtc, ref deleted, ref freedBytes, deleteRoot: true);
            }

            if (deleteRoot && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                try { Directory.Delete(path, false); deleted++; } catch { }
            }
        }
        catch { }
    }

    private static Tweak RestorePointTweak() => new()
    {
        Id = "system.restore_point",
        Name = "Crear punto de restauración",
        Description = "Crea un punto de restauración del sistema antes de aplicar otros cambios. Muy recomendado. Acción puntual.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Seguro,
        Recommended = true,
        Reversible = false,
        IsAction = true,
        Apply = ctx =>
        {
            var (ok, msg) = RestorePointService.Create();
            return new(ok, msg);
        },
        Detect = _ => null
    };

    // Servicios que un equipo doméstico no necesita. 3 = Manual, 4 = Deshabilitado.
    // Los ausentes se omiten, así que la misma lista vale en Windows 10 y 11.
    private static readonly (string Name, int Start)[] NonEssentialServices =
    {
        ("DiagTrack", 4),          // Experiencias de usuario conectadas y telemetría
        ("dmwappushservice", 4),   // Enrutamiento de mensajes WAP
        ("WMPNetworkSvc", 4),      // Compartir biblioteca de Windows Media Player
        ("Fax", 4),                // Fax
        ("RetailDemo", 4),         // Modo demo de tienda
        ("wisvc", 4),              // Windows Insider
        ("MapsBroker", 4),         // Mapas descargados
        ("RemoteRegistry", 4),     // Registro remoto
        ("AJRouter", 4),           // AllJoyn (IoT)
        ("PNRPsvc", 4),            // Protocolo de nombres punto a punto
        ("p2psvc", 4),             // Agrupación punto a punto
        ("p2pimsvc", 4),           // Identidad punto a punto
        ("PNRPAutoReg", 4),        // Publicación automática PNRP
        ("PeerDistSvc", 4),        // BranchCache
        ("WinRM", 4),              // Administración remota de Windows
        ("diagsvc", 4),            // Servicio de ejecución de diagnóstico
        ("WerSvc", 4),             // Servicio de informes de errores de Windows
        ("WalletService", 4),      // Servicio de cartera heredado
        ("SEMgrSvc", 4),           // Administrador de pagos y NFC/SE
        ("SysMain", 3),            // Superfetch
        ("TrkWks", 3)              // Seguimiento de vínculos distribuidos
    };

    private const string ServiceRegistryRoot = @"SYSTEM\CurrentControlSet\Services\";

    private static Tweak ServicesTrimTweak() => new()
    {
        Id = "system.services_trim",
        Name = "Poner servicios no esenciales en Manual o Deshabilitado",
        Description = "Deshabilita telemetría, diagnóstico secundario, informes de errores, fax, demo de tienda, mapas descargados, registro remoto, AllJoyn, red punto a punto, BranchCache y WinRM; deja SysMain y el seguimiento de vínculos en Manual. No toca audio, red, seguridad, actualizaciones, RPC, Plug and Play ni el Programador de tareas.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = true,
        Notes = "Solo procesa servicios presentes y guarda el tipo de inicio original de cada uno. Puede afectar Windows Insider, fax, mapas sin conexión, administración remota y diagnóstico de Microsoft. Los servicios deshabilitados se detienen; reinicia si algún cambio no surte efecto.",
        Apply = ctx =>
        {
            const string id = "system.services_trim";
            var present = NonEssentialServices
                .Where(service => RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", ServiceRegistryRoot + service.Name))
                .ToList();
            if (present.Count == 0)
                return new(false, "No se encontraron los servicios objetivo en este equipo.");

            foreach (var service in present)
            {
                if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64",
                    ServiceRegistryRoot + service.Name, "Start"))
                    return new(false, "No se pudo guardar el respaldo del servicio " + service.Name + ". No se hicieron cambios.");
            }

            var configured = ShellRunner.PowerShell(BuildServicesApplyScript(present), 120000);
            if (!configured.ok)
            {
                var restored = ctx.Backup.RestoreRegistryForTweak(id);
                var synchronized = restored && ShellRunner.PowerShell(BuildServicesSyncScript(NonEssentialServices.Select(service => service.Name)), 120000).ok;
                return new(false, restored
                    ? synchronized
                        ? "No se pudieron ajustar los servicios. Se recuperó la configuración anterior: " + configured.msg
                        : "No se pudieron ajustar los servicios. Se recuperaron los valores de registro; reinicia para completar la restauración. " + configured.msg
                    : "No se pudieron ajustar los servicios ni completar la restauración: " + configured.msg);
            }

            var disabled = present.Count(service => service.Start == 4);
            return new(true, $"Servicios ajustados: {present.Count} ({disabled} deshabilitados, {present.Count - disabled} en manual). Reinicia si algún cambio no surte efecto.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("system.services_trim");
            if (!restored) return new(false, "No se encontró un respaldo válido de los servicios.");

            var synchronized = ShellRunner.PowerShell(BuildServicesSyncScript(NonEssentialServices.Select(service => service.Name)), 120000);
            return new(true, synchronized.ok
                ? "Se restauraron los tipos de inicio originales de los servicios."
                : "Se restauraron los valores de registro. Reinicia Windows para completar la restauración: " + synchronized.msg);
        },
        Detect = _ =>
        {
            var present = 0;
            var disabled = new List<string>();
            foreach (var service in NonEssentialServices)
            {
                var subKey = ServiceRegistryRoot + service.Name;
                if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", subKey))
                    continue;

                present++;
                if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", subKey, "Start", out var value))
                    return null;
                if (value is null || Convert.ToInt32(value) != service.Start)
                    return false;
                if (service.Start == 4) disabled.Add(service.Name);
            }

            if (present == 0) return null;
            if (disabled.Count == 0) return true;

            var status = ShellRunner.PowerShell(BuildServicesStatusScript(disabled));
            if (!status.ok || string.IsNullOrWhiteSpace(status.stdout)) return null;
            return bool.TryParse(status.stdout.Trim(), out var stopped) ? stopped : null;
        }
    };

    private static string BuildServicesApplyScript(IEnumerable<(string Name, int Start)> services)
    {
        var script = new StringBuilder();
        script.AppendLine("$specs = @(");
        foreach (var service in services)
        {
            var startup = service.Start == 4 ? "Disabled" : "Manual";
            script.AppendLine("    [pscustomobject]@{ Name = '" + service.Name + "'; StartupType = '" + startup + "' }");
        }
        script.AppendLine(")");
        script.AppendLine("foreach ($spec in $specs) { Set-Service -Name $spec.Name -StartupType $spec.StartupType -ErrorAction Stop }");
        script.AppendLine("foreach ($spec in $specs) {");
        script.AppendLine("    if ($spec.StartupType -eq 'Disabled') {");
        script.AppendLine("        $svc = Get-Service -Name $spec.Name -ErrorAction Stop");
        script.AppendLine("        if ($svc.Status -eq 'Running') { Stop-Service -Name $spec.Name -Force -ErrorAction Stop }");
        script.AppendLine("    }");
        script.AppendLine("}");
        script.AppendLine("$running = @()");
        script.AppendLine("foreach ($spec in $specs) {");
        script.AppendLine("    if ($spec.StartupType -eq 'Disabled') {");
        script.AppendLine("        $svc = Get-Service -Name $spec.Name -ErrorAction Stop");
        script.AppendLine("        if ($svc.Status -eq 'Running') { $running += $spec.Name }");
        script.AppendLine("    }");
        script.AppendLine("}");
        script.AppendLine("if ($running.Count -gt 0) { throw ('No se pudieron detener: ' + ($running -join ', ')) }");
        script.AppendLine("'Tipos de inicio aplicados.'");
        return script.ToString();
    }

    /// <summary>Comprueba que los servicios deshabilitados no sigan ejecutándose.</summary>
    private static string BuildServicesStatusScript(IEnumerable<string> names)
    {
        var script = """
            $names = @(__NAMES__)
            $running = @()
            foreach ($name in $names) {
                $svc = Get-Service -Name $name -ErrorAction Stop
                if ($svc.Status -eq 'Running') { $running += $name }
            }
            [bool]($running.Count -eq 0) | ConvertTo-Json -Compress
            """;
        return script.Replace("__NAMES__", string.Join(", ", names.Select(name => "'" + name + "'")));
    }

    /// <summary>Devuelve al Administrador de servicios el tipo de inicio que figura en el Registro.</summary>
    private static string BuildServicesSyncScript(IEnumerable<string> names)
    {
        const string template = """
            $names = @(__NAMES__)
            $errors = @()
            foreach ($name in $names) {
                $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$name"
                if (-not (Test-Path -LiteralPath $key)) { continue }
                $start = [int](Get-ItemProperty -LiteralPath $key -Name Start -ErrorAction Stop).Start
                $type = switch ($start) {
                    0 { 'Boot' }
                    1 { 'System' }
                    2 { 'Automatic' }
                    3 { 'Manual' }
                    4 { 'Disabled' }
                    default { $null }
                }
                if ($null -eq $type) { continue }
                try {
                    Set-Service -Name $name -StartupType $type -ErrorAction Stop
                    if ($type -eq 'Automatic') { Start-Service -Name $name -ErrorAction SilentlyContinue }
                } catch {
                    $errors += "${name}: $($_.Exception.Message)"
                }
            }
            if ($errors.Count -gt 0) { throw ($errors -join ' | ') }
            'Tipos de inicio sincronizados.'
            """;
        return template.Replace("__NAMES__",
            string.Join(", ", names.Select(name => "'" + name + "'")));
    }


    private static Tweak FastStartupTweak() => new()
    {
        Id = "system.fast_startup_off",
        Name = "Desactivar inicio rápido (Fast Startup)",
        Description = "Fuerza un apagado completo en lugar del inicio híbrido. Puede evitar problemas de controladores, doble arranque y estados inconsistentes; el arranque puede tardar algo más.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        RequiresRestart = true,
        Reversible = true,
        Notes = "No borra archivos ni desactiva la hibernación. Windows puede tardar unos segundos más en arrancar, pero el apagado es completo.",
        Apply = ctx =>
        {
            const string id = "system.fast_startup_off";
            const string sub = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", sub, "HiberbootEnabled"))
                return new(false, "No se pudo guardar el respaldo de inicio rápido.");
            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "HiberbootEnabled", 0, RegistryValueKind.DWord))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo desactivar el inicio rápido.");
            }
            return new(true, "Inicio rápido desactivado. Se aplicará en el próximo apagado.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("system.fast_startup_off");
            return new(restored, restored
                ? "Se restauró el inicio rápido anterior."
                : "No se pudo restaurar el inicio rápido anterior.");
        },
        Detect = _ =>
        {
            const string sub = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "HiberbootEnabled", out var value))
                return null;
            return value is not null && Convert.ToInt32(value) == 0;
        }
    };

    private static Tweak TelemetryTasksTweak() => new()
    {
        Id = "system.telemetry_tasks",
        Name = "Deshabilitar tareas de telemetría y compatibilidad",
        Description = "Desactiva tareas programadas de telemetría, compatibilidad, feedback y errores que consumen CPU y disco en segundo plano. No toca Windows Update ni el mantenimiento esencial.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        Reversible = true,
        Notes = "Guarda el estado original de cada tarea y las vuelve a habilitar al revertir. Microsoft puede recrear algunas tareas tras una actualización de Windows.",
        HasCustomRestoreData = () => ScheduledTaskService.HasRestoreData,
        Apply = _ =>
        {
            var result = ScheduledTaskService.Apply();
            return new(result.Success, result.Message);
        },
        Revert = _ =>
        {
            var result = ScheduledTaskService.Restore();
            return new(result.Success, result.Message);
        },
        Detect = _ => ScheduledTaskService.DetectApplied()
    };



    private static Tweak MaintenanceTasksTweak() => new()
    {
        Id = "system.maintenance_tasks",
        Name = "Deshabilitar tareas de mantenimiento secundarias",
        Description = "Desactiva tareas en segundo plano como StartupAppTask, PcaPatchDbTask, WinSAT y actualizaciones de Mapas sin tocar Defender, Windows Update ni TRIM.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = true,
        Notes = "Guarda el estado original de cada tarea para restaurarlo cuando quieras.",
        HasCustomRestoreData = () => ScheduledTaskService.HasMaintenanceRestoreData,
        Apply = _ =>
        {
            var result = ScheduledTaskService.ApplyMaintenance();
            return new(result.Success, result.Message);
        },
        Revert = _ =>
        {
            var result = ScheduledTaskService.RestoreMaintenance();
            return new(result.Success, result.Message);
        },
        Detect = _ => ScheduledTaskService.DetectMaintenanceApplied()
    };

    private static readonly string[] NetworkDiscoveryServices = { "fdPHost", "FDResPub", "SSDPSRV" };

    private static Tweak NetworkDiscoveryManualTweak() => new()
    {
        Id = "system.network_discovery_manual",
        Name = "Poner descubrimiento de red e impresoras en Manual",
        Description = "Pasa fdPHost, FDResPub y SSDPSRV a inicio Manual para reducir tráfico UPnP/SSDP en PCs gaming que no comparten impresoras ni carpetas en red local.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = true,
        Notes = "No deshabilita los servicios; solo evita que arranquen solos. Si usas impresora en red o Chromecast/DLNA desde Windows, déjalo sin aplicar.",
        Apply = ctx =>
        {
            const string id = "system.network_discovery_manual";
            var present = NetworkDiscoveryServices
                .Where(s => RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", ServiceRegistryRoot + s))
                .Select(s => (s, 3))
                .ToList();
            if (present.Count == 0)
                return new(false, "No se encontraron los servicios de descubrimiento en este equipo.");

            foreach (var (name, _) in present)
            {
                if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", ServiceRegistryRoot + name, "Start"))
                    return new(false, $"No se pudo respaldar el servicio {name}.");
            }

            var configured = ShellRunner.PowerShell(BuildServicesApplyScript(present), 60000);
            if (!configured.ok)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudieron poner en Manual: " + configured.msg);
            }
            return new(true, $"Servicios de descubrimiento en Manual ({present.Count}).");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("system.network_discovery_manual");
            if (!restored) return new(false, "No se encontró respaldo previo.");
            ShellRunner.PowerShell(BuildServicesSyncScript(NetworkDiscoveryServices), 60000);
            return new(true, "Se restauraron los tipos de inicio originales.");
        },
        Detect = _ =>
        {
            var present = 0;
            foreach (var name in NetworkDiscoveryServices)
            {
                var subKey = ServiceRegistryRoot + name;
                if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", subKey)) continue;
                present++;
                if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", subKey, "Start", out var val) || val is null)
                    return null;
                if (Convert.ToInt32(val) != 3) return false;
            }
            return present > 0 ? true : null;
        }
    };
}
