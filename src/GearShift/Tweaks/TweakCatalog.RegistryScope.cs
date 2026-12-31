using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;
using GearShift.Services;

namespace GearShift.Tweaks;

// Valores del Registro que cada ajuste respalda. Los respaldos se restauran como administrador,
// así que una entrada de state.json que no pertenezca a su ajuste se ignora.
public static partial class TweakCatalog
{
    private static readonly Dictionary<string, HashSet<string>> OwnedValues = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<bool> OwnedValuesReady = new(RegisterOwnedValues);

    private static string OwnedKey(RegistryHive hive, string subKey, string name) => $"{hive}|{subKey}|{name}";

    private static void Own(string id, RegistryHive hive, string subKey, params string[] names)
    {
        lock (OwnedValues)
        {
            if (!OwnedValues.TryGetValue(id, out var values))
                OwnedValues[id] = values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in names) values.Add(OwnedKey(hive, subKey, name));
        }
    }

    public static bool OwnsRegistryValue(string tweakId, RegistryHive hive, string subKey, string name)
    {
        _ = OwnedValuesReady.Value;
        lock (OwnedValues)
            if (OwnedValues.TryGetValue(tweakId, out var values) && values.Contains(OwnedKey(hive, subKey, name)))
                return true;

        // Ajuste retirado que escribía en cada interfaz de red: la subclave es un GUID variable.
        const string interfaces = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";
        return tweakId == "net.tcp_ack_nodelay" && hive == RegistryHive.LocalMachine
            && subKey.StartsWith(interfaces, StringComparison.OrdinalIgnoreCase)
            && Guid.TryParse(subKey[interfaces.Length..], out _)
            && name.ToUpperInvariant() is "TCPACKFREQUENCY" or "TCPNODELAY" or "TCPDELACKTICKS";
    }

    private static bool RegisterOwnedValues()
    {
        const RegistryHive machine = RegistryHive.LocalMachine;
        const RegistryHive user = RegistryHive.CurrentUser;
        const string control = @"SYSTEM\CurrentControlSet\Control\";

        CreateAll(); // los ajustes RegToggle registran sus propios valores

        foreach (var target in VisualEffectsService.Targets)
            Own(VisualEffectsService.TweakId, user, target.SubKey, target.Name);
        Own(VisualEffectsService.TweakId, user, @"Control Panel\Desktop", "UserPreferencesMask");

        // Versiones anteriores del perfil también guardaban estos tres valores.
        Own(VisualEffectsService.TweakId, user, @"Software\Microsoft\Windows\DWM", "EnableAeroPeek");
        Own(VisualEffectsService.TweakId, user, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "IconsOnly");
        Own(VisualEffectsService.TweakId, user, @"Control Panel\Desktop\WindowMetrics", "MinAnimate");

        Own("privacy.delivery_optimization", machine, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode");
        Own("system.fast_startup_off", machine, control + @"Session Manager\Power", "HiberbootEnabled");
        Own("gaming.global_timer_resolution", machine, control + @"Session Manager\kernel", "GlobalTimerResolutionRequests");
        Own("gaming.hags", machine, control + "GraphicsDrivers", "HwSchMode");
        Own("gaming.nvidia_per_core_dpc", machine, control + "GraphicsDrivers", "RmGpsPsEnablePerCpuCoreDpc");
        Own("gaming.windowed_optimizations", user, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings");
        Own("perf.memory_integrity_off", machine, control + @"DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled");
        Own("perf.hibernation_off", machine, control + "Power", "HibernateEnabled");
        Own("perf.win32_priority", machine, control + "PriorityControl", "Win32PrioritySeparation");
        Own("perf.svchost_split_threshold", machine, control.TrimEnd('\\'), "SvcHostSplitThresholdInKB");

        foreach (var service in NonEssentialServices) OwnService("system.services_trim", service.Name);
        foreach (var service in NetworkDiscoveryServices) OwnService("system.network_discovery_manual", service);
        foreach (var service in new[] { "XblAuthManager", "XblGameSave", "XboxNetApiSvc", "XboxGipSvc" })
            OwnService("debloat.xbox_live_services", service);
        OwnService("perf.search_indexing_pause", "WSearch");
        OwnService("perf.gpu_energy_drv_off", "GpuEnergyDrv");
        OwnService("gaming.disable_ndu", "ndu");

        OwnService("gaming.nvidia_telemetry", "NvTelemetryContainer");
        Own("gaming.nvidia_telemetry", machine, @"SOFTWARE\NVIDIA Corporation\Global\FTS",
            "EnableRID44231", "EnableRID64640", "EnableRID66610");
        Own("gaming.nvidia_telemetry", machine, @"SOFTWARE\NVIDIA Corporation\NvControlPanel2\Client", "OptInOrOutPreference");

        Own("debloat.widgets", user, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa");
        Own("debloat.widgets", machine, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", "DisableWidgetsBoard");
        Own("debloat.onedrive", machine, @"SOFTWARE\Policies\Microsoft\Windows\OneDrive", "DisableFileSyncNGSC");
        Own("debloat.onedrive", user, @"Software\Microsoft\Windows\CurrentVersion\Run", "OneDrive");
        Own("debloat.onedrive", user, @"Software\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}", "System.IsPinnedToNameSpaceTree");

        // Ajustes retirados que TweakService.RestoreRetiredTweaks todavía sabe devolver.
        const string mmcss = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
        const string location = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location";
        Own("net.network_throttling", machine, mmcss, "NetworkThrottlingIndex");
        Own("net.system_responsiveness", machine, mmcss, "SystemResponsiveness");
        Own("net.games_mmcss", machine, mmcss + @"\Tasks\Games", "Affinity", "Background Only", "Clock Rate",
            "GPU Priority", "Priority", "Scheduling Category", "SFIO Priority");
        Own("perf.large_system_cache_off", machine, control + @"Session Manager\Memory Management", "LargeSystemCache");
        Own("system.ntfs_last_access_off", machine, control + "FileSystem", "NtfsDisableLastAccessUpdate");
        Own("privacy.location", machine, location, "Value");
        Own("privacy.location", user, location, "Value");
        Own("privacy.location", machine, @"SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors",
            "DisableLocation", "DisableLocationScripting", "DisableWindowsLocationProvider");
        return true;
    }

    private static void OwnService(string id, string service)
        => Own(id, RegistryHive.LocalMachine, ServiceRegistryRoot + service, "Start");
}
