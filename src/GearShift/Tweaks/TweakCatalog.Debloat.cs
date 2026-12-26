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
    private static Tweak WidgetsRemovalTweak() => new()
    {
        Id = "debloat.widgets",
        Name = "Eliminar Widgets y Panel de noticias (Win11)",
        Description = "Desinstala Windows Web Experience Pack y Widgets Platform Runtime, elimina sus copias provisionadas y bloquea el panel con directivas. No es una simple ocultación del botón.",
        Category = TweakCategory.Debloat,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = false,
        Target = WindowsTarget.Windows11Only,
        MinBuild = 22000,
        Notes = "Los paquetes se eliminan para todos los usuarios y no se restauran automáticamente. Windows Update o Microsoft Store podrían reinstalar componentes; las directivas mantienen el panel bloqueado. Puede afectar al panel de Widgets y a superficies web del shell que compartan el paquete.",
        Apply = ctx =>
        {
            const string id = "debloat.widgets";
            const string dsh = @"SOFTWARE\Policies\Microsoft\Dsh";
            const string advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.CurrentUser, "64", advanced, "TaskbarDa")
                || !ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", dsh, "AllowNewsAndInterests")
                || !ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", dsh, "DisableWidgetsBoard"))
                return new(false, "No se pudo guardar el respaldo de las directivas de Widgets. No se hicieron cambios.");

            const string removeScript = """
                $ErrorActionPreference = 'Stop'
                Get-Process -Name 'WidgetService', 'Widgets', 'WindowsWidgets' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                $names = @('MicrosoftWindows.Client.WebExperience', 'Microsoft.WidgetsPlatformRuntime')
                $current = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name })
                $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName })

                foreach ($package in $current) {
                    Remove-AppxPackage -Package $package.PackageFullName -AllUsers -ErrorAction Stop
                }
                foreach ($package in $provisioned) {
                    Remove-AppxProvisionedPackage -Online -PackageName $package.PackageName -ErrorAction Stop | Out-Null
                }

                $remaining = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name })
                $remainingProvisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName })
                if ($remaining.Count -gt 0 -or $remainingProvisioned.Count -gt 0) {
                    throw 'Los paquetes de Widgets siguen presentes después de la eliminación.'
                }

                Get-Process -Name 'WidgetService', 'Widgets', 'WindowsWidgets' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                'Paquetes de Widgets retirados para todos los usuarios.'
                """;
            var taskbarSet = RegistryHelper.SetValue(RegistryHive.CurrentUser, "64", advanced,
                "TaskbarDa", 0, RegistryValueKind.DWord);
            var allowSet = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", dsh,
                "AllowNewsAndInterests", 0, RegistryValueKind.DWord);
            var boardSet = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", dsh,
                "DisableWidgetsBoard", 1, RegistryValueKind.DWord);
            if (!taskbarSet || !allowSet || !boardSet)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudieron escribir las directivas de Widgets (¿se ejecuta como administrador?). No se hicieron cambios.");
            }

            var removed = ShellRunner.PowerShell(removeScript, 120000);
            if (!removed.ok)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, L.Tr("No se pudieron retirar los paquetes de Widgets. Se restauraron las directivas: {0}", removed.msg));
            }

            var verified = DetectWidgetsRemoval();
            if (verified != true)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, verified.HasValue
                    ? "Windows no confirmó la eliminación completa de Widgets. Se restauraron las directivas; revisa el estado y vuelve a intentarlo."
                    : "Se retiraron los paquetes, pero no se pudo verificar el estado completo. Ejecuta como administrador y vuelve a comprobar.");
            }

            return new(true, "Widgets eliminado: paquetes Web Experience y Widgets Platform Runtime retirados para todos los usuarios; panel y botón bloqueados por directiva. Reinicia Explorer o Windows.");
        },
        Detect = _ => DetectWidgetsRemoval()
    };

    /// <summary>Estado conjunto: paquetes instalados/provisionados ausentes y las tres directivas aplicadas.</summary>
    private static bool? DetectWidgetsRemoval()
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            $names = @('MicrosoftWindows.Client.WebExperience', 'Microsoft.WidgetsPlatformRuntime')
            $current = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name })
            $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName })

            $dsh = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh' -ErrorAction SilentlyContinue
            $policyOk = $null -ne $dsh `
                -and $null -ne $dsh.PSObject.Properties['AllowNewsAndInterests'] `
                -and [int]$dsh.AllowNewsAndInterests -eq 0 `
                -and $null -ne $dsh.PSObject.Properties['DisableWidgetsBoard'] `
                -and [int]$dsh.DisableWidgetsBoard -eq 1

            $taskbar = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name TaskbarDa -ErrorAction SilentlyContinue
            $taskbarOk = $null -ne $taskbar `
                -and $null -ne $taskbar.PSObject.Properties['TaskbarDa'] `
                -and [int]$taskbar.TaskbarDa -eq 0

            [bool]($current.Count -eq 0 -and $provisioned.Count -eq 0 -and $policyOk -and $taskbarOk) | ConvertTo-Json -Compress
            """;
        return ReadPowerShellBoolean(script);
    }

    private static Tweak XboxAppsTweak() => new()
    {
        Id = "debloat.xbox_ecosystem",
        Name = "Desinstalar aplicaciones Xbox y Gaming Services",
        Description = "Retira Xbox App, Game Bar, Identity Provider, componentes Xbox AppX y Gaming Services; elimina las entradas de servicio GamingServices y GamingServicesNet.",
        Category = TweakCategory.Debloat,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = false,
        Notes = "Afecta Xbox app, Game Pass, instalaciones de juegos de Microsoft Store, Game Bar y funciones Xbox Live. Windows o Microsoft Store podrían reinstalar componentes. No elimina controladores comunes de Windows.",
        Apply = _ =>
        {
            const string script = """
                $names = @(
                    'Microsoft.GamingApp',
                    'Microsoft.GamingServices',
                    'Microsoft.XboxIdentityProvider',
                    'Microsoft.Xbox.TCUI',
                    'Microsoft.XboxSpeechToTextOverlay',
                    'Microsoft.XboxGamingOverlay',
                    'Microsoft.XboxApp',
                    'Microsoft.XboxGameOverlay'
                )
                foreach ($service in @('GamingServices', 'GamingServicesNet')) {
                    Stop-Service -Name $service -Force -ErrorAction SilentlyContinue
                }
                $current = @(Get-AppxPackage -AllUsers -ErrorAction Stop)
                $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop)
                foreach ($name in $names) {
                    foreach ($package in @($current | Where-Object { $_.Name -eq $name })) {
                        Remove-AppxPackage -Package $package.PackageFullName -AllUsers -ErrorAction Stop
                    }
                    foreach ($package in @($provisioned | Where-Object { $_.DisplayName -eq $name })) {
                        Remove-AppxProvisionedPackage -Online -PackageName $package.PackageName -ErrorAction Stop | Out-Null
                    }
                }
                foreach ($service in @('GamingServices', 'GamingServicesNet')) {
                    $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$service"
                    if (Test-Path -LiteralPath $key) {
                        Remove-Item -LiteralPath $key -Recurse -Force -ErrorAction Stop
                    }
                }
                $remaining = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name })
                $remainingProvisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName })
                $serviceKeys = @('GamingServices', 'GamingServicesNet') | Where-Object {
                    Test-Path -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$_"
                }
                if ($remaining.Count -gt 0 -or $remainingProvisioned.Count -gt 0 -or $serviceKeys.Count -gt 0) {
                    throw 'Quedaron paquetes Xbox o servicios Gaming Services instalados.'
                }
                'Aplicaciones Xbox y Gaming Services retirados. Reinicia Windows para completar la limpieza.'
                """;
            var result = ShellRunner.PowerShell(script, 120000);
            return new(result.ok, result.ok ? result.stdout.Trim() : result.msg);
        },
        Detect = _ =>
        {
            const string script = """
                $names = @(
                    'Microsoft.GamingApp', 'Microsoft.GamingServices', 'Microsoft.XboxIdentityProvider',
                    'Microsoft.Xbox.TCUI', 'Microsoft.XboxSpeechToTextOverlay', 'Microsoft.XboxGamingOverlay',
                    'Microsoft.XboxApp', 'Microsoft.XboxGameOverlay'
                )
                $current = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name })
                $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName })
                $services = @('GamingServices', 'GamingServicesNet') | Where-Object {
                    Test-Path -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$_"
                }
                [bool]($current.Count -eq 0 -and $provisioned.Count -eq 0 -and $services.Count -eq 0) | ConvertTo-Json -Compress
                """;
            return ReadPowerShellBoolean(script);
        }
    };

    private static Tweak XboxServicesTweak() => new()
    {
        Id = "debloat.xbox_live_services",
        Name = "Desactivar servicios Xbox Live y accesorios",
        Description = "Detiene y deshabilita autenticación Xbox Live, guardado en la nube, red Xbox y administración de accesorios.",
        Category = TweakCategory.Debloat,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = true,
        Notes = "Desactiva XblAuthManager, XblGameSave, XboxNetApiSvc y XboxGipSvc. Puede afectar partidas sincronizadas, funciones online y accesorios Xbox. Se conservan sus entradas de servicio para permitir restaurarlas.",
        Apply = ctx =>
        {
            const string id = "debloat.xbox_live_services";
            var services = new[] { "XblAuthManager", "XblGameSave", "XboxNetApiSvc", "XboxGipSvc" };
            var existing = services.Where(service =>
                RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64",
                    @"SYSTEM\CurrentControlSet\Services\" + service)).ToList();
            if (existing.Count == 0)
                return new(false, "No se encontraron servicios Xbox instalados en este equipo.");

            foreach (var service in existing)
            {
                if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64",
                    @"SYSTEM\CurrentControlSet\Services\" + service, "Start"))
                    return new(false, L.Tr("No se pudo guardar el respaldo del servicio {0}.", service));
            }

            foreach (var service in existing)
            {
                if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64",
                    @"SYSTEM\CurrentControlSet\Services\" + service, "Start", 4, RegistryValueKind.DWord))
                {
                    ctx.Backup.RestoreRegistryForTweak(id);
                    return new(false, L.Tr("No se pudo deshabilitar {0}; se intentó restaurar la configuración anterior.", service));
                }
            }

            const string stopScript = """
                $names = @('XblAuthManager', 'XblGameSave', 'XboxNetApiSvc', 'XboxGipSvc')
                foreach ($name in $names) {
                    $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
                    if ($null -ne $svc -and $svc.Status -eq 'Running') {
                        Stop-Service -Name $name -Force -ErrorAction Stop
                    }
                }
                $running = @()
                foreach ($name in $names) {
                    $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
                    if ($null -ne $svc -and $svc.Status -eq 'Running') { $running += $name }
                }
                if ($running.Count -gt 0) { throw ('No se pudieron detener: ' + ($running -join ', ')) }
                'Servicios Xbox detenidos cuando estaban activos.'
                """;
            var stopped = ShellRunner.PowerShell(stopScript);
            if (!stopped.ok)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, L.Tr("No se pudieron detener todos los servicios Xbox: {0}", stopped.msg));
            }

            return new(true, L.Tr("Servicios Xbox deshabilitados: {0}.", string.Join(", ", existing)));
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("debloat.xbox_live_services");
            return new(restored, restored
                ? "Se restauraron los tipos de inicio originales. Reinicia Windows o inicia manualmente los servicios que necesites."
                : "No se encontró un respaldo válido de los servicios Xbox.");
        },
        Detect = _ =>
        {
            const string script = """
                $services = @('XblAuthManager', 'XblGameSave', 'XboxNetApiSvc', 'XboxGipSvc')
                $present = @($services | Where-Object {
                    Test-Path -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$_"
                })
                if ($present.Count -eq 0) { return }
                $enabled = @()
                $running = @()
                foreach ($service in $present) {
                    $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$service"
                    $start = (Get-ItemProperty -LiteralPath $key -Name Start -ErrorAction Stop).Start
                    if ([int]$start -ne 4) { $enabled += $service; continue }
                    $svc = Get-Service -Name $service -ErrorAction Stop
                    if ($svc.Status -eq 'Running') { $running += $service }
                }
                [bool]($enabled.Count -eq 0 -and $running.Count -eq 0) | ConvertTo-Json -Compress
                """;
            return ReadPowerShellBoolean(script);
        }
    };

    private static Tweak OneDriveRemovalTweak() => new()
    {
        Id = "debloat.onedrive",
        Name = "Desinstalar OneDrive y quitar inicio automático",
        Description = "Desinstala el cliente, detiene sus procesos, retira su tarea de actualización, quita su inicio automático y acceso del Explorador, y bloquea la sincronización automática.",
        Category = TweakCategory.Debloat,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = false,
        Notes = "No borra la carpeta personal OneDrive ni archivos sincronizados. Los datos siguen disponibles en OneDrive.com. El controlador Cloud Files de Windows se conserva porque lo utilizan otras aplicaciones.",
        Apply = ctx =>
        {
            const string id = "debloat.onedrive";
            const string policyPath = @"SOFTWARE\Policies\Microsoft\Windows\OneDrive";
            const string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string shellPath = @"Software\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}";
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", policyPath, "DisableFileSyncNGSC")
                || !ctx.Backup.BackupRegistryValue(id, RegistryHive.CurrentUser, "64", runPath, "OneDrive")
                || !ctx.Backup.BackupRegistryValue(id, RegistryHive.CurrentUser, "64", shellPath, "System.IsPinnedToNameSpaceTree"))
                return new(false, "No se pudo guardar el respaldo de la configuración de OneDrive. No se hicieron cambios.");

            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", policyPath,
                "DisableFileSyncNGSC", 1, RegistryValueKind.DWord))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo establecer la directiva para bloquear la sincronización de OneDrive.");
            }
            if (!RegistryHelper.SetValue(RegistryHive.CurrentUser, "64", shellPath,
                "System.IsPinnedToNameSpaceTree", 0, RegistryValueKind.DWord)
                || (RegistryHelper.Exists(RegistryHive.CurrentUser, "64", runPath, "OneDrive")
                    && !RegistryHelper.DeleteValue(RegistryHive.CurrentUser, "64", runPath, "OneDrive")))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo quitar el inicio automático o la integración de OneDrive en el Explorador.");
            }

            const string script = """
                $ErrorActionPreference = 'Stop'
                Get-Process -Name OneDrive -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

                $candidates = @(
                    "$env:windir\SysWOW64\OneDriveSetup.exe",
                    "$env:windir\System32\OneDriveSetup.exe",
                    "$env:LOCALAPPDATA\Microsoft\OneDrive\Update\OneDriveSetup.exe",
                    "$env:ProgramFiles\Microsoft OneDrive\OneDriveSetup.exe",
                    "${env:ProgramFiles(x86)}\Microsoft OneDrive\OneDriveSetup.exe"
                )
                $appRoot = Join-Path $env:LOCALAPPDATA 'Microsoft\OneDrive'
                if (Test-Path -LiteralPath $appRoot) {
                    $candidates += @(Get-ChildItem -LiteralPath $appRoot -Filter 'OneDriveSetup.exe' -File -Recurse -ErrorAction SilentlyContinue |
                        Select-Object -ExpandProperty FullName)
                }
                $installer = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -Unique | Select-Object -First 1
                if ($installer) {
                    $process = Start-Process -FilePath $installer -ArgumentList '/uninstall' -Wait -PassThru -WindowStyle Hidden
                    # OneDriveSetup.exe puede devolver un código distinto de cero aunque la desinstalación se complete.
                    # No se trata como fatal: la verificación final confirmará si OneDrive sigue presente.
                    if ($process.ExitCode -ne 0) {
                        Write-Warning "El desinstalador de OneDrive terminó con código $($process.ExitCode)."
                    }
                } else {
                    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
                    if ($winget) {
                        & $winget.Source uninstall --id Microsoft.OneDrive --exact --silent --accept-source-agreements --disable-interactivity
                        if ($LASTEXITCODE -ne 0) { throw "winget no pudo desinstalar OneDrive (código $LASTEXITCODE)." }
                    }
                }

                Get-Process -Name OneDrive -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                Get-ScheduledTask -ErrorAction SilentlyContinue |
                    Where-Object { $_.TaskName -like 'OneDrive Standalone Update Task*' } |
                    Unregister-ScheduledTask -Confirm:$false -ErrorAction SilentlyContinue | Out-Null

                $appRoots = @(
                    "$env:ProgramFiles\Microsoft OneDrive",
                    "${env:ProgramFiles(x86)}\Microsoft OneDrive",
                    "$env:LOCALAPPDATA\Microsoft\OneDrive",
                    "$env:ProgramData\Microsoft OneDrive"
                )
                foreach ($root in $appRoots) {
                    if (Test-Path -LiteralPath $root) {
                        Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
                    }
                }
                @(
                    "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\OneDrive.lnk",
                    "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\OneDrive.lnk"
                ) | ForEach-Object {
                    if (Test-Path -LiteralPath $_) { Remove-Item -LiteralPath $_ -Force -ErrorAction SilentlyContinue }
                }

                $uninstallPaths = @(
                    'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
                    'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
                    'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
                )
                $remaining = @()
                foreach ($path in $uninstallPaths) {
                    $remaining += @(Get-ItemProperty -Path $path -ErrorAction SilentlyContinue |
                        Where-Object { $_.DisplayName -match '^Microsoft OneDrive' })
                }
                $running = @(Get-Process -Name OneDrive -ErrorAction SilentlyContinue)
                $exePaths = @(
                    "$env:ProgramFiles\Microsoft OneDrive\OneDrive.exe",
                    "${env:ProgramFiles(x86)}\Microsoft OneDrive\OneDrive.exe",
                    "$env:LOCALAPPDATA\Microsoft\OneDrive\OneDrive.exe"
                )
                $leftoverExe = @($exePaths | Where-Object { Test-Path -LiteralPath $_ })
                if ($remaining.Count -gt 0 -or $running.Count -gt 0 -or $leftoverExe.Count -gt 0) {
                    throw 'OneDrive sigue registrado, instalado o ejecutándose. La directiva de bloqueo quedó aplicada.'
                }
                'Cliente OneDrive desinstalado; tarea de actualización retirada y sincronización bloqueada.'
                """;

            var result = ShellRunner.PowerShell(script, 120000);
            if (!result.ok)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, result.msg);
            }
            return new(true, result.stdout.Trim());
        },
        Detect = _ =>
        {
            const string script = """
                $ErrorActionPreference = 'Stop'
                $uninstallPaths = @(
                    'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
                    'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
                    'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
                )
                $installed = @()
                foreach ($path in $uninstallPaths) {
                    $installed += @(Get-ItemProperty -Path $path -ErrorAction SilentlyContinue |
                        Where-Object { $_.DisplayName -match '^Microsoft OneDrive' })
                }
                $running = @(Get-Process -Name OneDrive -ErrorAction SilentlyContinue)
                $exePaths = @(
                    "$env:ProgramFiles\Microsoft OneDrive\OneDrive.exe",
                    "${env:ProgramFiles(x86)}\Microsoft OneDrive\OneDrive.exe",
                    "$env:LOCALAPPDATA\Microsoft\OneDrive\OneDrive.exe"
                )
                $leftoverExe = @($exePaths | Where-Object { Test-Path -LiteralPath $_ })

                $policy = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\OneDrive' -Name DisableFileSyncNGSC -ErrorAction SilentlyContinue
                $policyOk = $null -ne $policy -and [int]$policy.DisableFileSyncNGSC -eq 1

                $run = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name OneDrive -ErrorAction SilentlyContinue
                $runOk = $null -eq $run -or $null -eq $run.OneDrive

                $shell = Get-ItemProperty -Path 'HKCU:\Software\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}' -Name 'System.IsPinnedToNameSpaceTree' -ErrorAction SilentlyContinue
                $shellValue = if ($null -eq $shell) { $null } else { $shell.'System.IsPinnedToNameSpaceTree' }
                $shellOk = $null -eq $shellValue -or [int]$shellValue -eq 0

                $updateTasks = @(Get-ScheduledTask -ErrorAction Stop | Where-Object { $_.TaskName -like 'OneDrive Standalone Update Task*' })
                $taskOk = $updateTasks.Count -eq 0

                [bool]($installed.Count -eq 0 -and $running.Count -eq 0 -and $leftoverExe.Count -eq 0 -and $policyOk -and $runOk -and $shellOk -and $taskOk) | ConvertTo-Json -Compress
                """;
            return ReadPowerShellBoolean(script);
        }
    };

    private static bool? ReadPowerShellBoolean(string script)
    {
        var result = ShellRunner.PowerShell(script);
        if (!result.ok || string.IsNullOrWhiteSpace(result.stdout)) return null;
        return bool.TryParse(result.stdout.Trim(), out var value) ? value : null;
    }

    private static Tweak RemoveAppxTweak(string id, string name, string desc, string packageName,
        RiskLevel risk = RiskLevel.Seguro, int minBuild = 0)
    {
        return new Tweak
        {
            Id = id,
            Name = name,
            Description = desc,
            Category = TweakCategory.Debloat,
            Risk = risk,
            Recommended = false,
            Reversible = false,
            MinBuild = minBuild,
            Notes = "No se restaura automáticamente. Reinstala la app desde Microsoft Store si la necesitas.",
            Apply = ctx =>
            {
                var script = $@"
                    $name = '{packageName}'
                    $installed = @(Get-AppxPackage -Name $name -AllUsers -ErrorAction SilentlyContinue)
                    $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object {{ $_.DisplayName -eq $name }})

                    if ($installed.Count -eq 0 -and $provisioned.Count -eq 0) {{
                        Write-Output 'El paquete ya estaba ausente.'
                        return
                    }}

                    foreach ($packageName in @($installed | Select-Object -ExpandProperty PackageFullName -Unique)) {{
                        Remove-AppxPackage -Package $packageName -AllUsers -ErrorAction Stop
                    }}
                    foreach ($package in $provisioned) {{
                        Remove-AppxProvisionedPackage -Online -PackageName $package.PackageName -ErrorAction Stop | Out-Null
                    }}

                    $remaining = @(Get-AppxPackage -Name $name -AllUsers -ErrorAction Stop)
                    $remainingProvisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object {{ $_.DisplayName -eq $name }})
                    if ($remaining.Count -gt 0 -or $remainingProvisioned.Count -gt 0) {{
                        throw 'El paquete sigue presente después de la eliminación.'
                    }}
                    Write-Output 'Paquete eliminado para los usuarios actuales y los nuevos perfiles.'";
                var result = ShellRunner.PowerShell(script);
                return new(result.ok, result.ok ? result.stdout.Trim() : result.msg);
            },
            Detect = ctx =>
            {
                var present = ctx.Appx?.IsPresent(packageName);
                return present.HasValue ? !present.Value : null;
            }
        };
    }

    private static Tweak EdgePoliciesTweak() => RegToggle(
        "debloat.edge_policies",
        "Limpiar barra lateral y compras de Microsoft Edge",
        "Desactiva por directiva la barra lateral (Hubs), el asistente de compras/cupones y el contenido patrocinado de la nueva pestaña en Edge.",
        TweakCategory.Debloat,
        RiskLevel.Moderado,
        false,
        (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Edge", "HubsSidebarEnabled", 0, RegistryValueKind.DWord, null),
        (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Edge", "EdgeShoppingAssistantEnabled", 0, RegistryValueKind.DWord, null),
        (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Edge", "NewTabPageContentEnabled", 0, RegistryValueKind.DWord, null));

}
