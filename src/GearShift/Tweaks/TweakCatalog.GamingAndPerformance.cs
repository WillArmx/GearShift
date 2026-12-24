using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using GearShift.Models;
using GearShift.Services;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Tweaks;

public static partial class TweakCatalog
{
    private static Tweak HagsTweak() => new()
    {
        Id = "gaming.hags",
        Name = "Programación de GPU acelerada por hardware (HAGS)",
        Description = "Activa HAGS si el hardware/controlador lo soporta. Puede mejorar latencia en algunos sistemas; en otros no aporta cambios y en algunos juegos provoca micro-tirones. Requiere reinicio.",
        Category = TweakCategory.Gaming,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Notes = "Si notas tirones o menos FPS tras reiniciar, revierte el ajuste y vuelve a reiniciar. No se incluye en ningún perfil de un clic.",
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
    /// Perfil "Personalizar" de Opciones de rendimiento: quita solo los efectos que no
    /// cambian el aspecto (desplazamiento suave, animación interna, barra de tareas y
    /// caché de miniaturas) y conserva sombras, menús animados, tooltips y suavizado.
    /// </summary>
    private static Tweak VisualEffectsTweak() => new()
    {
        Id = VisualEffectsService.TweakId,
        Name = "Efectos visuales: rendimiento sin cambiar el aspecto",
        Description = "Quita solo lo que no se nota: desplazamiento suave de listas, animación interna de controles, animaciones de la barra de tareas y guardado de miniaturas. Mantiene sombras, menús y tooltips animados, contenido al arrastrar, selección translúcida y suavizado de fuentes.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Seguro,
        Recommended = true,
        RequiredRestoreEntries = VisualEffectsService.BackedUpValueCount,
        Notes = "Equivale a Opciones de rendimiento > Efectos visuales > Personalizar. No toca Peek, las miniaturas ni la animación de minimizar. Comprobable en SystemPropertiesPerformance.exe.",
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


    private const string HighPerformancePlanGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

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

            var result = ShellRunner.Run("powercfg", "/setactive " + HighPerformancePlanGuid);
            if (!result.ok) result = ShellRunner.Run("powercfg", "/setactive SCHEME_MAX");
            if (result.ok) return new(true, "Plan de alto rendimiento activado.");

            ctx.Backup.RestorePowerPlan("perf.power_plan_high");
            return new(false, L.Tr("No se pudo cambiar el plan de energía: {0}", result.msg));
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestorePowerPlan("perf.power_plan_high");
            return new(restored, restored ? "Se recuperó el plan de energía anterior." : "No se pudo recuperar el plan de energía anterior.");
        },
        Detect = ctx =>
        {
            // Se compara el GUID activo: no depende del idioma ni del texto de powercfg.
            var active = PowerSettingsService.GetActiveSchemeGuid();
            return active is null
                ? null
                : string.Equals(active, HighPerformancePlanGuid, StringComparison.OrdinalIgnoreCase);
        }
    };


    private static Tweak WindowedGameOptimizationsTweak() => new()
    {
        Id = "gaming.windowed_optimizations",
        Name = "Activar optimizaciones para juegos en ventana (Win11)",
        Description = "Activa el modelo de presentación flip para juegos DirectX 10/11 en ventana o ventana sin bordes, lo que reduce latencia y habilita VRR/Auto HDR en pantallas compatibles.",
        Category = TweakCategory.Gaming,
        Risk = RiskLevel.Seguro,
        Recommended = true,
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
                    ? L.Tr("No se pudo pausar la indexación. Se recuperó la configuración anterior: {0}", configured.msg)
                    : L.Tr("No se pudo pausar la indexación ni restaurar el estado anterior: {0}", configured.msg));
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
                        ? L.Tr("No se pudo detener la indexación. Se recuperó la configuración anterior: {0}", stopped.msg)
                        : L.Tr("No se pudo detener la indexación. Se restauró el registro; reinicia para completar la restauración: {0}", stopped.msg)
                    : L.Tr("No se pudo detener la indexación ni restaurar el estado anterior: {0}", stopped.msg));
            }

            return new(true, "Indexación detenida y servicio en Manual.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("perf.search_indexing_pause");
            if (!restored) return new(false, "No se encontró un respaldo válido de Windows Search.");

            var synchronized = ShellRunner.PowerShell(BuildServicesSyncScript(new[] { "WSearch" }), 60000);
            return new(true, synchronized.ok
                ? L.Tr("Servicio de indexación restaurado.")
                : L.Tr("Se restauró el registro; reinicia para completar la restauración: {0}", synchronized.msg));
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



    private static Tweak UsbInputPowerOffTweak() => new()
    {
        Id = "gaming.usb_input_power_off",
        Name = "Evitar suspensión de periféricos USB/HID (ratón, teclado, mando)",
        Description = "Desactiva el ahorro de energía D3 (EnhancedPowerManagementEnabled=0) en periféricos de entrada USB/HID para evitar retardo al despertar y microcortes.",
        Category = TweakCategory.Gaming,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        Reversible = true,
        Notes = "Respalda los parámetros de cada dispositivo USB/HID antes de modificarlos. Puede requerir reconectar el periférico o reiniciar.",
        HasCustomRestoreData = () => UsbPowerTuningService.HasRestoreData,
        Apply = _ =>
        {
            var result = UsbPowerTuningService.Apply();
            return new(result.Success, result.Message);
        },
        Revert = _ =>
        {
            var result = UsbPowerTuningService.Restore();
            return new(result.Success, result.Message);
        },
        Detect = _ => UsbPowerTuningService.DetectApplied()
    };

    private static Tweak UsbSelectiveSuspendTweak()
    {
        const string id = "gaming.usb_selective_suspend";
        const string subgroup = "2a737441-1930-4402-8d77-b2bebba308a3";
        const string setting = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";
        return new Tweak
        {
            Id = id,
            Name = "Desactivar suspensión selectiva USB (AC)",
            Description = "Evita que Windows suspenda puertos o receptores USB tras breves pausas en corriente alterna. Reduce microcortes en ratones, teclados y DACs USB.",
            Category = TweakCategory.Gaming,
            Risk = RiskLevel.Moderado,
            Recommended = false,
            Reversible = true,
            Notes = "Solo afecta al perfil de corriente alterna (AC) del plan de energía activo para no castigar la batería en portátiles.",
            HasCustomRestoreData = () => PowerSettingsService.HasRestoreData(id),
            Apply = _ =>
            {
                var (ok, msg) = PowerSettingsService.ApplyAcZero(id, subgroup, setting, "Suspensión selectiva USB");
                return new(ok, msg);
            },
            Revert = _ =>
            {
                var (ok, msg) = PowerSettingsService.RestoreAc(id, subgroup, setting, "Suspensión selectiva USB");
                return new(ok, msg);
            },
            Detect = _ => PowerSettingsService.DetectAcZero(subgroup, setting)
        };
    }

    private static Tweak PcieAspmOffTweak()
    {
        const string id = "gaming.pcie_aspm_off";
        const string subgroup = "501a4d13-42af-4429-9fd1-a8218c268e20";
        const string setting = "ee12f906-d277-404b-b6da-e5fa1a576df5";
        return new Tweak
        {
            Id = id,
            Name = "Desactivar ahorro de energía PCIe ASPM (AC)",
            Description = "Desactiva Link State Power Management en corriente alterna para evitar estados de latencia L0s/L1 en GPU y SSD NVMe bajo cargas variables.",
            Category = TweakCategory.Gaming,
            Risk = RiskLevel.Moderado,
            Recommended = false,
            Reversible = true,
            Notes = "Solo modifica el índice de corriente alterna (AC) del plan activo.",
            HasCustomRestoreData = () => PowerSettingsService.HasRestoreData(id),
            Apply = _ =>
            {
                var (ok, msg) = PowerSettingsService.ApplyAcZero(id, subgroup, setting, "PCIe ASPM");
                return new(ok, msg);
            },
            Revert = _ =>
            {
                var (ok, msg) = PowerSettingsService.RestoreAc(id, subgroup, setting, "PCIe ASPM");
                return new(ok, msg);
            },
            Detect = _ => PowerSettingsService.DetectAcZero(subgroup, setting)
        };
    }

    private static Tweak HibernationOffTweak() => new()
    {
        Id = "perf.hibernation_off",
        Name = "Desactivar hibernación (liberar hiberfil.sys)",
        Description = "Ejecuta powercfg /h off para eliminar hiberfil.sys y liberar varios GB de SSD. Recomendado solo en equipos de escritorio.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = true,
        Notes = "También desactiva el Inicio rápido (Fast Startup). En portátiles puede impedir hibernar al quedarse sin batería.",
        Apply = ctx =>
        {
            const string id = "perf.hibernation_off";
            const string sub = @"SYSTEM\CurrentControlSet\Control\Power";
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", sub, "HibernateEnabled"))
                return new(false, "No se pudo guardar el respaldo del estado de hibernación.");

            var r = ShellRunner.Run("powercfg", "/h off");
            if (!r.ok)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, L.Tr("No se pudo desactivar la hibernación: {0}", r.msg));
            }
            return new(true, "Hibernación desactivada y hiberfil.sys liberado.");
        },
        Revert = ctx =>
        {
            var r = ShellRunner.Run("powercfg", "/h on");
            ctx.Backup.RestoreRegistryForTweak("perf.hibernation_off");
            return new(r.ok, r.ok
                ? L.Tr("Hibernación reactivada.")
                : L.Tr("No se pudo reactivar la hibernación: {0}", r.msg));
        },
        Detect = _ =>
        {
            const string sub = @"SYSTEM\CurrentControlSet\Control\Power";
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "HibernateEnabled", out var val))
                return null;
            var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var hiberFile = Path.Combine(systemRoot, "hiberfil.sys");
            return val is not null && Convert.ToInt32(val) == 0 && !File.Exists(hiberFile);
        }
    };

    private static Tweak GpuMsiModeTweak() => new()
    {
        Id = "gaming.gpu_msi_mode",
        Name = "Activar MSI Mode en GPU PCIe",
        Description = "Habilita Message Signaled Interrupts (MSISupported=1) para las GPUs PCIe activas en lugar de interrupciones compartidas por línea IRQ.",
        Category = TweakCategory.Gaming,
        Risk = RiskLevel.Avanzado,
        Recommended = false,
        RequiresRestart = true,
        Reversible = true,
        Notes = "Las GPUs modernas suelen traerlo activo. Respalda el estado original de cada GPU antes de escribir. Requiere reinicio. Si también ajustas MSI desde Latencia y Red, revierte este ajuste antes de usar el control por dispositivo para no mezclar ambos respaldos.",
        HasCustomRestoreData = () => GpuMsiService.HasRestoreData,
        Apply = _ =>
        {
            var (ok, msg) = GpuMsiService.Apply();
            return new(ok, msg);
        },
        Revert = _ =>
        {
            var (ok, msg) = GpuMsiService.Restore();
            return new(ok, msg);
        },
        Detect = _ => GpuMsiService.DetectApplied()
    };

    private static Tweak Win32PriorityTweak() => new()
    {
        Id = "perf.win32_priority",
        Name = "Prioridad de primer plano (Win32PrioritySeparation)",
        Description = "Ajusta la separación de quantums para favorecer al proceso en primer plano (0x26 estándar, 0x2A competitivo/híbrido, 0x16 refuerzo medio). Reversible.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = true,
        Notes = "Puedes elegir el preset (0x26, 0x2A o 0x16) directamente en esta fila antes de aplicar. El valor predeterminado de Windows suele ser 2.",
        Apply = ctx =>
        {
            const string id = "perf.win32_priority";
            const string sub = @"SYSTEM\CurrentControlSet\Control\PriorityControl";
            var preset = NormalizeWin32Preset(new SettingsService().Current.Win32PriorityPreset);
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", sub, "Win32PrioritySeparation"))
                return new(false, "No se pudo guardar el respaldo de Win32PrioritySeparation.");
            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "Win32PrioritySeparation", preset, RegistryValueKind.DWord))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo escribir Win32PrioritySeparation.");
            }
            return new(true, L.Tr("Win32PrioritySeparation ajustado a 0x{0:X2} ({1}).", preset, preset));
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("perf.win32_priority");
            return new(restored, restored
                ? "Se recuperó el valor anterior de Win32PrioritySeparation."
                : "No se pudo recuperar el valor anterior.");
        },
        Detect = _ =>
        {
            const string sub = @"SYSTEM\CurrentControlSet\Control\PriorityControl";
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "Win32PrioritySeparation", out var val) || val is null)
                return null;
            var actual = Convert.ToInt32(val);
            var selected = NormalizeWin32Preset(new SettingsService().Current.Win32PriorityPreset);
            return actual == selected;
        }
    };

    private static int NormalizeWin32Preset(int value)
        => value is 38 or 42 or 22 ? value : 38;

    private static int GetTargetSvcHostSplitKb()
    {
        // Se usa la RAM física total, no la memoria disponible para el proceso (puede estar
        // limitada por el contenedor de .NET y dejar el valor corto).
        var totalKb = MemoryService.TotalPhysicalMb * 1024L;
        if (totalKb <= 0)
            totalKb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024L;
        return (int)Math.Clamp(totalKb, 3_670_016L, (long)int.MaxValue);
    }

    private static Tweak SvcHostSplitThresholdTweak() => new()
    {
        Id = "perf.svchost_split_threshold",
        Name = "Consolidar procesos de servicio (SvcHostSplitThresholdInKB)",
        Description = "Ajusta SvcHostSplitThresholdInKB a la memoria RAM total del equipo para agrupar servicios en menos procesos svchost.exe, reduciendo cambios de contexto y huella de memoria. Reversible; requiere reinicio.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        RequiresRestart = true,
        Reversible = true,
        Notes = "No afecta la funcionalidad de los servicios ni el uso diario. Requiere reiniciar Windows para aplicarse.",
        Apply = ctx =>
        {
            const string id = "perf.svchost_split_threshold";
            const string sub = @"SYSTEM\CurrentControlSet\Control";
            var targetKb = GetTargetSvcHostSplitKb();
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", sub, "SvcHostSplitThresholdInKB"))
                return new(false, "No se pudo guardar el respaldo de SvcHostSplitThresholdInKB.");
            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "SvcHostSplitThresholdInKB", targetKb, RegistryValueKind.DWord))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo escribir SvcHostSplitThresholdInKB.");
            }
            return new(true, L.Tr("SvcHostSplitThresholdInKB ajustado a {0:N0} KB. Requiere reinicio.", targetKb));
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("perf.svchost_split_threshold");
            return new(restored, restored
                ? "Se recuperó el valor anterior de SvcHostSplitThresholdInKB. Requiere reinicio."
                : "No se pudo recuperar el valor anterior.");
        },
        Detect = _ =>
        {
            const string sub = @"SYSTEM\CurrentControlSet\Control";
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "SvcHostSplitThresholdInKB", out var val))
                return null;
            if (val is null) return false;
            var actual = Convert.ToInt64(val);
            var target = GetTargetSvcHostSplitKb();
            return actual >= 3_670_016L && actual >= (long)target * 95L / 100L;
        }
    };

    private static Tweak GpuEnergyDriverOffTweak() => new()
    {
        Id = "perf.gpu_energy_drv_off",
        Name = "Desactivar telemetría energética de GPU (GpuEnergyDrv)",
        Description = "Deshabilita el controlador de telemetría energética de GPU (GpuEnergyDrv) para evitar sondeos periódicos en segundo plano. No afecta al rendimiento ni a la gestión de energía del controlador de pantalla. Requiere reinicio.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        RequiresRestart = true,
        Reversible = true,
        Apply = ctx =>
        {
            const string id = "perf.gpu_energy_drv_off";
            const string sub = @"SYSTEM\CurrentControlSet\Services\GpuEnergyDrv";
            if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", sub))
                return new(false, "GpuEnergyDrv no está presente en este equipo.");
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", sub, "Start"))
                return new(false, "No se pudo guardar el respaldo de GpuEnergyDrv.");
            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "Start", 4, RegistryValueKind.DWord))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo deshabilitar GpuEnergyDrv.");
            }
            return new(true, "GpuEnergyDrv deshabilitado. Requiere reinicio.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("perf.gpu_energy_drv_off");
            return new(restored, restored
                ? "Se restauró GpuEnergyDrv. Requiere reinicio."
                : "No se pudo restaurar GpuEnergyDrv.");
        },
        Detect = _ =>
        {
            const string sub = @"SYSTEM\CurrentControlSet\Services\GpuEnergyDrv";
            if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", sub))
                return null;
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "Start", out var val))
                return null;
            return val is not null && Convert.ToInt32(val) == 4;
        }
    };

    private static Tweak NduOffTweak()
    {
        const string id = "gaming.disable_ndu";
        const string serviceName = "ndu";
        return new Tweak
        {
            Id = id,
            Name = "Desactivar servicio NDU (medición de uso de datos de red)",
            Description = "Detiene y deshabilita el controlador de medición de uso de datos de red (NDU) de Windows para reducir consumo de CPU y RAM en segundo plano. No afecta a la conexión a Internet; las estadísticas de datos por aplicación pueden dejar de actualizarse.",
            Category = TweakCategory.Gaming,
            Risk = RiskLevel.Moderado,
            Recommended = false,
            Reversible = true,
            Notes = "Respalda el tipo de inicio original del servicio. Al revertir se restaura y se vuelve a iniciar si corresponde. Queda fuera de los perfiles de un clic.",
            Apply = ctx =>
            {
                var subKey = ServiceRegistryRoot + serviceName;
                if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", subKey))
                    return new(false, "No se encontró el servicio NDU en este equipo.");
                if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", subKey, "Start"))
                    return new(false, "No se pudo guardar el respaldo de NDU.");
                var configured = ShellRunner.PowerShell(BuildServicesApplyScript(new[] { (serviceName, 4) }), 120000);
                if (!configured.ok)
                {
                    var restored = ctx.Backup.RestoreRegistryForTweak(id);
                    return new(false, restored
                        ? L.Tr("No se pudo deshabilitar NDU. Se recuperó la configuración anterior: {0}", configured.msg)
                        : L.Tr("No se pudo deshabilitar NDU ni restaurar el estado anterior: {0}", configured.msg));
                }
                return new(true, "NDU deshabilitado y detenido.");
            },
            Revert = ctx =>
            {
                var restored = ctx.Backup.RestoreRegistryForTweak(id);
                if (!restored) return new(false, "No se encontró un respaldo válido de NDU.");
                var synchronized = ShellRunner.PowerShell(BuildServicesSyncScript(new[] { serviceName }), 60000);
                return new(true, synchronized.ok
                    ? "NDU restaurado."
                    : L.Tr("Se restauró el registro de NDU; reinicia para completar la restauración: {0}", synchronized.msg));
            },
            Detect = _ =>
            {
                var subKey = ServiceRegistryRoot + serviceName;
                if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", subKey)) return null;
                if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", subKey, "Start", out var value))
                    return null;
                if (value is null || Convert.ToInt32(value) != 4) return false;
                var status = ShellRunner.PowerShell(BuildServicesStatusScript(new[] { serviceName }));
                if (!status.ok || string.IsNullOrWhiteSpace(status.stdout)) return null;
                return bool.TryParse(status.stdout.Trim(), out var stopped) ? stopped : null;
            }
        };
    }

    private static Tweak NvidiaTelemetryTweak() => new()
    {
        Id = "gaming.nvidia_telemetry",
        Name = "Desactivar telemetría de NVIDIA",
        Description = "Deshabilita el servicio NvTelemetryContainer y las claves de telemetría del controlador NVIDIA. No afecta a la app de NVIDIA, ShadowPlay ni al rendimiento diario. Reversible.",
        Category = TweakCategory.Gaming,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        Reversible = true,
        Apply = ctx =>
        {
            const string id = "gaming.nvidia_telemetry";
            const string svcName = "NvTelemetryContainer";
            const string svcSub = ServiceRegistryRoot + svcName;
            const string ftsSub = @"SOFTWARE\NVIDIA Corporation\Global\FTS";
            const string cplSub = @"SOFTWARE\NVIDIA Corporation\NvControlPanel2\Client";

            var hasService = RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", svcSub);
            var hasNvKeys = RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", @"SOFTWARE\NVIDIA Corporation");
            if (!hasService && !hasNvKeys)
                return new(false, "No se detectó software ni telemetría de NVIDIA en este equipo.");

            if (hasService && !ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", svcSub, "Start"))
                return new(false, "No se pudo respaldar el servicio NvTelemetryContainer.");

            if (hasNvKeys)
            {
                if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", ftsSub, "EnableRID44231")
                    || !ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", ftsSub, "EnableRID64640")
                    || !ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", ftsSub, "EnableRID66610")
                    || !ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", cplSub, "OptInOrOutPreference"))
                {
                    ctx.Backup.RestoreRegistryForTweak(id);
                    return new(false, "No se pudo respaldar la configuración de telemetría NVIDIA.");
                }
            }

            if (hasService)
            {
                var configured = ShellRunner.PowerShell(BuildServicesApplyScript(new[] { (svcName, 4) }), 60000);
                if (!configured.ok)
                {
                    ctx.Backup.RestoreRegistryForTweak(id);
                    return new(false, L.Tr("No se pudo deshabilitar NvTelemetryContainer: {0}", configured.msg));
                }
            }

            if (hasNvKeys)
            {
                if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", ftsSub, "EnableRID44231", 0, RegistryValueKind.DWord)
                    || !RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", ftsSub, "EnableRID64640", 0, RegistryValueKind.DWord)
                    || !RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", ftsSub, "EnableRID66610", 0, RegistryValueKind.DWord)
                    || !RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", cplSub, "OptInOrOutPreference", 0, RegistryValueKind.DWord))
                {
                    ctx.Backup.RestoreRegistryForTweak(id);
                    if (hasService) ShellRunner.PowerShell(BuildServicesSyncScript(new[] { svcName }), 60000);
                    return new(false, "No se pudieron escribir las claves de telemetría NVIDIA.");
                }
            }

            return new(true, "Telemetría de NVIDIA desactivada.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("gaming.nvidia_telemetry");
            if (!restored) return new(false, "No se encontró respaldo previo de telemetría NVIDIA.");
            if (RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", ServiceRegistryRoot + "NvTelemetryContainer"))
                ShellRunner.PowerShell(BuildServicesSyncScript(new[] { "NvTelemetryContainer" }), 60000);
            return new(true, "Telemetría de NVIDIA restaurada.");
        },
        Detect = _ =>
        {
            const string svcSub = ServiceRegistryRoot + "NvTelemetryContainer";
            const string ftsSub = @"SOFTWARE\NVIDIA Corporation\Global\FTS";
            const string cplSub = @"SOFTWARE\NVIDIA Corporation\NvControlPanel2\Client";
            var hasService = RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", svcSub);
            var hasNvKeys = RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", @"SOFTWARE\NVIDIA Corporation");
            if (!hasService && !hasNvKeys) return null;

            if (hasService)
            {
                if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", svcSub, "Start", out var startVal) || startVal is null)
                    return null;
                if (Convert.ToInt32(startVal) != 4) return false;
            }

            if (hasNvKeys)
            {
                foreach (var name in new[] { "EnableRID44231", "EnableRID64640", "EnableRID66610" })
                {
                    if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", ftsSub, name, out var v) || v is null || Convert.ToInt32(v) != 0)
                        return false;
                }
                if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", cplSub, "OptInOrOutPreference", out var opt) || opt is null || Convert.ToInt32(opt) != 0)
                    return false;
            }

            return true;
        }
    };

    private static Tweak NvidiaPerCoreDpcTweak() => new()
    {
        Id = "gaming.nvidia_per_core_dpc",
        Name = "NVIDIA: distribución DPC por núcleo (RmGpsPsEnablePerCpuCoreDpc)",
        Description = "Activa RmGpsPsEnablePerCpuCoreDpc=1 en GraphicsDrivers para repartir las interrupciones DPC del controlador NVIDIA entre núcleos en lugar de concentrarlas en el núcleo 0. Reversible; requiere reinicio.",
        Category = TweakCategory.Gaming,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        RequiresRestart = true,
        Reversible = true,
        Apply = ctx =>
        {
            if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", @"SYSTEM\CurrentControlSet\Services\nvlddmkm"))
                return new(false, "No se detectó un controlador de GPU NVIDIA (nvlddmkm) en este equipo.");

            const string id = "gaming.nvidia_per_core_dpc";
            const string sub = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", sub, "RmGpsPsEnablePerCpuCoreDpc"))
                return new(false, "No se pudo guardar el respaldo de RmGpsPsEnablePerCpuCoreDpc.");
            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "RmGpsPsEnablePerCpuCoreDpc", 1, RegistryValueKind.DWord))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo activar RmGpsPsEnablePerCpuCoreDpc.");
            }
            return new(true, "Distribución DPC por núcleo de NVIDIA activada. Requiere reinicio.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("gaming.nvidia_per_core_dpc");
            return new(restored, restored
                ? "Se restauró la configuración anterior de DPC NVIDIA. Requiere reinicio."
                : "No se pudo restaurar la configuración anterior.");
        },
        Detect = _ =>
        {
            if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", @"SYSTEM\CurrentControlSet\Services\nvlddmkm"))
                return null;
            const string sub = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "RmGpsPsEnablePerCpuCoreDpc", out var val))
                return null;
            return val is not null && Convert.ToInt32(val) == 1;
        }
    };
}
