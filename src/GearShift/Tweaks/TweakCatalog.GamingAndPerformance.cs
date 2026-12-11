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
    private static Tweak HagsTweak() => new()
    {
        Id = "gaming.hags",
        Name = "Programación de GPU acelerada por hardware (HAGS)",
        Description = "Activa HAGS si el hardware/controlador lo soporta. Puede mejorar latencia en algunos sistemas; en otros no aporta cambios. Requiere reinicio.",
        Category = TweakCategory.Gaming,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        RequiresRestart = true,
        Apply = ctx =>
        {
            const string sub = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
            if (!ctx.Backup.BackupRegistryValue("gaming.hags", RegistryHive.LocalMachine, "64", sub, "HwSchMode"))
                return new(false, "No se pudo guardar el respaldo de HAGS.");
            var written = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "HwSchMode", 2, RegistryValueKind.DWord);
            if (!written)
            {
                ctx.Backup.RestoreRegistryForTweak("gaming.hags");
                return new(false, "No se pudo activar HAGS.");
            }
            return new(true, "HAGS habilitado. Requiere reinicio.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("gaming.hags");
            return new(restored, restored ? "Se recuperó la configuración anterior." : "No se pudo recuperar la configuración anterior.");
        },
        Detect = ctx =>
        {
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64",
                @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", out var v))
                return null;
            return v is not null && Convert.ToInt32(v) == 2;
        }
    };

    /// <summary>
    /// Perfil "Personalizar" de Opciones de rendimiento: desactiva animaciones, sombras,
    /// Peek y miniaturas, y conserva los cuatro efectos que no cuestan legibilidad.
    /// </summary>
    private static Tweak VisualEffectsTweak() => new()
    {
        Id = VisualEffectsService.TweakId,
        Name = "Efectos visuales: rendimiento conservando 4 efectos",
        Description = "Desactiva animaciones, sombras, Peek y miniaturas, y mantiene solo cuadros combinados, contenido al arrastrar, selección translúcida y suavizado de fuentes. Guarda el perfil como Personalizar para que Windows no lo revierta al iniciar sesión.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        RequiredRestoreEntries = VisualEffectsService.BackedUpValueCount,
        Notes = "Equivale a Opciones de rendimiento > Efectos visuales > Personalizar con esas cuatro casillas marcadas. Comprobable en SystemPropertiesPerformance.exe.",
        Apply = ctx =>
        {
            var (ok, message) = VisualEffectsService.Apply(ctx.Backup);
            return new(ok, message);
        },
        Revert = ctx =>
        {
            if (!ctx.Backup.RestoreRegistryForTweak(VisualEffectsService.TweakId))
                return new(false, "No se pudo recuperar la configuración anterior de efectos visuales.");
            VisualEffectsService.ApplyToCurrentSession();
            return new(true, "Se recuperó la configuración anterior de efectos visuales.");
        },
        Detect = _ => VisualEffectsService.Detect()
    };


    private static Tweak PowerPlanTweak() => new()
    {
        Id = "perf.power_plan_high",
        Name = "Activar plan de energía Alto rendimiento",
        Description = "Activa el plan de Alto rendimiento. Recomendado en equipos de escritorio; en portátiles puede reducir batería.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Notes = "No recomendado para portátiles con batería.",
        Apply = ctx =>
        {
            if (!ctx.Backup.BackupActivePowerPlan("perf.power_plan_high"))
                return new(false, "No se pudo guardar el plan de energía actual.");

            var result = ShellRunner.Run("powercfg", "/setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
            if (!result.ok) result = ShellRunner.Run("powercfg", "/setactive SCHEME_MAX");
            if (result.ok) return new(true, "Plan de alto rendimiento activado.");

            ctx.Backup.RestorePowerPlan("perf.power_plan_high");
            return new(false, "No se pudo cambiar el plan de energía: " + result.msg);
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestorePowerPlan("perf.power_plan_high");
            return new(restored, restored ? "Se recuperó el plan de energía anterior." : "No se pudo recuperar el plan de energía anterior.");
        },
        Detect = ctx =>
        {
            var r = ShellRunner.Run("powercfg", "/getactivescheme");
            if (!r.ok) return null;
            var o = r.stdout;
            return o.Contains("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase)
                || o.Contains("Alto rendimiento", StringComparison.OrdinalIgnoreCase)
                || o.Contains("High performance", StringComparison.OrdinalIgnoreCase);
        }
    };


    private static Tweak WindowedGameOptimizationsTweak() => new()
    {
        Id = "gaming.windowed_optimizations",
        Name = "Activar optimizaciones para juegos en ventana (Win11)",
        Description = "Activa el modelo de presentación flip para juegos DirectX 10/11 en ventana o ventana sin bordes, lo que reduce latencia y habilita VRR/Auto HDR en pantallas compatibles.",
        Category = TweakCategory.Gaming,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        Target = WindowsTarget.Windows11Only,
        MinBuild = 22000,
        Notes = "Requiere reiniciar el juego. Auto HDR fuerza esta opción. Algunos juegos antiguos pueden comportarse peor; revierte el ajuste en ese caso.",
        Apply = ctx =>
        {
            const string id = "gaming.windowed_optimizations";
            const string sub = @"Software\Microsoft\DirectX\UserGpuPreferences";
            const string valueName = "DirectXUserGlobalSettings";
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.CurrentUser, "64", sub, valueName))
                return new(false, "No se pudo guardar el respaldo de la configuración de DirectX.");

            var current = RegistryHelper.GetValue(RegistryHive.CurrentUser, "64", sub, valueName) as string;
            var updated = SetDirectXGlobalOption(current, "SwapEffectUpgradeEnable", "1");
            if (!RegistryHelper.SetValue(RegistryHive.CurrentUser, "64", sub, valueName, updated, RegistryValueKind.String))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo escribir la configuración de DirectX.");
            }
            return new(true, "Optimizaciones para juegos en ventana activadas. Reinicia el juego.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("gaming.windowed_optimizations");
            return new(restored, restored
                ? "Se recuperó la configuración anterior de DirectX."
                : "No se pudo recuperar la configuración anterior de DirectX.");
        },
        Detect = _ =>
        {
            const string sub = @"Software\Microsoft\DirectX\UserGpuPreferences";
            if (!RegistryHelper.TryGetValue(RegistryHive.CurrentUser, "64", sub, "DirectXUserGlobalSettings", out var value))
                return null;
            if (value is not string text || string.IsNullOrWhiteSpace(text))
                return false;

            var option = text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault(part => part.StartsWith("SwapEffectUpgradeEnable=", StringComparison.OrdinalIgnoreCase));
            return option is not null && option.EndsWith("=1", StringComparison.Ordinal);
        }
    };

    private static string SetDirectXGlobalOption(string? current, string key, string value)
    {
        var parts = (current ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => !part.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        parts.Add(key + "=" + value);
        return string.Join(";", parts) + ";";
    }

    private static Tweak MemoryIntegrityTweak() => new()
    {
        Id = "perf.memory_integrity_off",
        Name = "Desactivar integridad de memoria (HVCI)",
        Description = "Desactiva la integridad de memoria (HVCI/Core Isolation). Puede recuperar rendimiento en juegos y aplicaciones que usan virtualización, pero reduce la protección frente a controladores maliciosos.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Avanzado,
        Recommended = false,
        RequiresRestart = true,
        Reversible = true,
        Notes = "Solo para equipos de pruebas o gaming donde la ganancia compense el riesgo. Requiere reinicio. Puede afectar a Hyper-V, WSL2, máquinas virtuales y controladores. Si la directiva está bloqueada por UEFI o administración, el cambio no se aplicará.",
        Apply = ctx =>
        {
            const string id = "perf.memory_integrity_off";
            const string sub = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", sub, "Enabled"))
                return new(false, "No se pudo guardar el respaldo de integridad de memoria.");

            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "Enabled", 0, RegistryValueKind.DWord))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo desactivar integridad de memoria. Puede estar bloqueada por directiva o UEFI.");
            }
            return new(true, "Integridad de memoria desactivada. Reinicia Windows para aplicarlo.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("perf.memory_integrity_off");
            return new(restored, restored
                ? "Se restauró el estado anterior. Reinicia Windows."
                : "No se pudo restaurar el estado anterior.");
        },
        Detect = _ =>
        {
            const string sub = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "Enabled", out var value))
                return null;
            return value is not null && Convert.ToInt32(value) == 0;
        }
    };


    private static Tweak SearchIndexingTweak() => new()
    {
        Id = "perf.search_indexing_pause",
        Name = "Pausar la indexación de Windows Search",
        Description = "Detiene el servicio de indexación y lo deja en Manual para reducir actividad de CPU y disco. La búsqueda del menú Inicio puede tardar más o no encontrar archivos hasta que lo reactives.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Avanzado,
        Recommended = false,
        Reversible = true,
        Notes = "No desinstala ni borra el índice. Al revertir se restaura el tipo de inicio y se vuelve a iniciar el servicio si era automático. Útil en equipos con discos lentos o mucha actividad de E/S.",
        Apply = ctx =>
        {
            const string id = "perf.search_indexing_pause";
            var subKey = ServiceRegistryRoot + "WSearch";
            if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", subKey))
                return new(false, "El servicio Windows Search no está instalado en este equipo.");
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", subKey, "Start"))
                return new(false, "No se pudo guardar el respaldo de Windows Search.");

            var configured = ShellRunner.PowerShell(BuildServicesApplyScript(new[] { ("WSearch", 3) }), 60000);
            if (!configured.ok)
            {
                var restored = ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, restored
                    ? "No se pudo pausar la indexación. Se recuperó la configuración anterior: " + configured.msg
                    : "No se pudo pausar la indexación ni restaurar el estado anterior: " + configured.msg);
            }

            var stopped = ShellRunner.PowerShell("""
                $svc = Get-Service -Name WSearch -ErrorAction Stop
                if ($svc.Status -eq 'Running') { Stop-Service -Name WSearch -Force -ErrorAction Stop }
                $svc = Get-Service -Name WSearch -ErrorAction Stop
                if ($svc.Status -eq 'Running') { throw 'Windows Search sigue en ejecución.' }
                'Indexación detenida.'
                """, 60000);
            if (!stopped.ok)
            {
                var restored = ctx.Backup.RestoreRegistryForTweak(id);
                var synchronized = restored && ShellRunner.PowerShell(BuildServicesSyncScript(new[] { "WSearch" }), 60000).ok;
                return new(false, restored
                    ? synchronized
                        ? "No se pudo detener la indexación. Se recuperó la configuración anterior: " + stopped.msg
                        : "No se pudo detener la indexación. Se restauró el registro; reinicia para completar la restauración: " + stopped.msg
                    : "No se pudo detener la indexación ni restaurar el estado anterior: " + stopped.msg);
            }

            return new(true, "Indexación detenida y servicio en Manual.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("perf.search_indexing_pause");
            if (!restored) return new(false, "No se encontró un respaldo válido de Windows Search.");

            var synchronized = ShellRunner.PowerShell(BuildServicesSyncScript(new[] { "WSearch" }), 60000);
            return new(true, synchronized.ok
                ? "Servicio de indexación restaurado."
                : "Se restauró el registro; reinicia para completar la restauración: " + synchronized.msg);
        },
        Detect = _ =>
        {
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", ServiceRegistryRoot + "WSearch", "Start", out var value))
                return null;
            if (value is null || Convert.ToInt32(value) != 3) return false;

            var status = ShellRunner.PowerShell("""
                $svc = Get-Service -Name WSearch -ErrorAction SilentlyContinue
                if ($null -eq $svc) { 'missing' }
                elseif ($svc.Status -eq 'Running') { 'running' }
                else { 'stopped' }
                """);
            if (!status.ok || string.IsNullOrWhiteSpace(status.stdout)) return null;
            return status.stdout.Trim() switch
            {
                "stopped" => true,
                "running" => false,
                _ => null
            };
        }
    };


}
