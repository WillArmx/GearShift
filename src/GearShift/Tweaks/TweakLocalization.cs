using System;
using System.Collections.Generic;
using GearShift.Models;

namespace GearShift.Tweaks;

// Traduce nombres, descripciones y notas del catálogo de tweaks entre español e inglés en vivo.
public static class TweakLocalization
{
    private sealed record TweakText(string Name, string Description, string? Notes = null);

    private static readonly Dictionary<string, TweakText> SpanishOriginals = new(StringComparer.Ordinal);

    private static readonly Dictionary<string, TweakText> English = new(StringComparer.Ordinal)
    {
        ["privacy.advertising_id"] = new("Disable Advertising ID", "Prevents apps from using an advertising ID for personalized ads."),
        ["privacy.tailored_experiences"] = new("Disable Tailored Experiences", "Disables diagnostic-based tips and personalized experiences."),
        ["privacy.activity_history"] = new("Disable Activity History Publishing", "Stops publishing user activities while keeping clipboard history working."),
        ["privacy.feedback_frequency"] = new("Disable Feedback Prompts", "Reduces Windows Feedback / SIUF notifications."),
        ["privacy.consumer_features"] = new("Disable Consumer Features & Suggested Apps", "Prevents automatic installation or promotion of consumer apps."),
        ["privacy.spotlight_suggestions"] = new("Block Spotlight & Third-Party / WebApp Suggestions", "Blocks Windows Spotlight and third-party sponsored app suggestions via CloudContent policies."),
        ["privacy.bing_search"] = new("Disable Bing Web Search in Start", "Limits web results in the Start menu without affecting local file search."),
        ["privacy.tips_and_suggestions"] = new("Disable Windows Tips & Suggestions", "Reduces tips, suggestions, and recommended system content."),
        ["privacy.start_suggestions"] = new("Disable Start Recommendations (Win11)", "Reduces recommended items in the Windows 11 Start menu. Requires 22H2 or later."),
        ["privacy.search_highlights"] = new("Disable Search Highlights", "Disables dynamic/featured content in the search box."),
        ["privacy.lock_screen_tips"] = new("Disable Lock Screen Fun Facts & Tips", "Prevents tips and suggestions on the lock screen."),
        ["privacy.delivery_optimization"] = new("Limit Delivery Optimization", "Prevents uploading Windows updates to other PCs over the internet (HTTP-only mode 0)."),
        ["privacy.windows_ai"] = new("Disable Copilot & Click to Do (Win11)", "Disables Copilot and Click to Do actions via policy. Requires 23H2 or later."),
        ["privacy.allow_telemetry_1"] = new("Limit Telemetry (AllowTelemetry = 1)", "Reduces diagnostic data sent to Microsoft."),
        ["privacy.recall"] = new("Disable Windows Recall", "Prevents Windows from saving periodic screen snapshots for Recall. Requires 24H2 or later."),
        ["privacy.oobe"] = new("Skip Privacy Screens for New Accounts", "Skips OOBE privacy setup screens when creating local accounts."),

        ["perf.visual_effects"] = new("Visual Effects: Performance Without Changing the Look", "Removes only what you do not notice: smooth list scrolling, in-window control animation, taskbar animations, and thumbnail caching. Keeps shadows, animated menus and tooltips, drag contents, translucent selection, and font smoothing.", "Matches Performance Options > Visual Effects > Custom. Leaves Peek, thumbnails, and minimize animation untouched. Check with SystemPropertiesPerformance.exe."),
        ["perf.menu_delay"] = new("Reduce Menu Show Delay", "Lowers menu show delay for a snappier feel."),
        ["perf.transparency"] = new("Disable Transparency Effects", "Disables acrylic/transparency effects to improve responsiveness on modest hardware."),
        ["perf.background_apps"] = new("Limit Background UWP Apps (User)", "Reduces background execution for UWP apps on the current user."),
        ["perf.startup_delay"] = new("Disable App Startup Delay", "Removes the artificial startup delay after signing in."),
        ["perf.power_plan_high"] = new("Enable High Performance Power Plan", "Activates High Performance power scheme. Recommended on desktops; may reduce battery on laptops.", "Not recommended for laptops running on battery."),
        ["perf.power_throttling"] = new("Disable Power Throttling", "Prevents Windows from throttling background process clocks. Improves consistency; reversible."),
        ["perf.win32_priority"] = new("Foreground Priority (Win32PrioritySeparation)", "Tunes quantum separation to favor the foreground process (0x26 standard, 0x2A competitive/hybrid, 0x16 medium boost). Reversible.", "Pick the preset (0x26, 0x2A, or 0x16) right on this row before applying."),
        ["perf.disable_memory_compression"] = new("Disable Memory Compression", "Cuts compression CPU, but if RAM fills Windows pages more and stutter can appear. Use it only with spare RAM and revert if it gets worse."),
        ["perf.browser_background"] = new("Disable Edge & Chrome Background Mode", "Stops Edge Startup Boost and Edge/Chrome background processes. Saves RAM and background CPU."),
        ["perf.memory_integrity_off"] = new("Disable Memory Integrity (HVCI)", "Disables HVCI/Core Isolation. Can recover gaming/virtualization performance at the cost of reduced driver protection. Requires restart.", "Only for gaming/testing setups where the gain outweighs the security tradeoff. Requires restart."),
        ["perf.search_indexing_pause"] = new("Pause Windows Search Indexing", "Stops WSearch and sets it to Manual to cut CPU and disk I/O. Start menu search may be slower until reverted."),
        ["perf.hibernation_off"] = new("Disable Hibernation (Free hiberfil.sys)", "Runs powercfg /h off to remove hiberfil.sys and free several GB of SSD space. Recommended on desktops only.", "Also disables Fast Startup. On laptops this prevents hibernating on critical battery."),
        ["perf.svchost_split_threshold"] = new("Consolidate Service Processes (SvcHostSplitThresholdInKB)", "Sets SvcHostSplitThresholdInKB to total system RAM in KB to reduce svchost.exe process count, context switching, and memory overhead. Requires restart.", "Does not affect daily service behavior."),
        ["perf.gpu_energy_drv_off"] = new("Disable GPU Energy Telemetry Driver (GpuEnergyDrv)", "Disables GpuEnergyDrv background power telemetry polling without affecting display driver power management. Requires restart."),

        ["gaming.game_mode"] = new("Enable Game Mode", "Enables Windows Game Mode to prioritize gaming resources."),
        ["gaming.disable_game_dvr"] = new("Disable Game DVR / Background Capture", "Reduces overhead and micro-stutter by disabling background capture and AppCapture."),
        ["gaming.hags"] = new("Hardware-Accelerated GPU Scheduling (HAGS)", "Enables HAGS if supported by hardware/driver. It can lower latency, but on some setups it causes micro-stutter. Requires restart.", "If you see stutter or fewer FPS after restarting, revert it and restart again. It is not selected by any one-click profile."),
        ["gaming.windowed_optimizations"] = new("Enable Windowed Game Optimizations (Win11)", "Enables flip presentation model for DX10/11 windowed games, lowering latency and enabling VRR/Auto HDR."),
        ["gaming.disable_ndu"] = new("Disable NDU Service (Network Data Usage)", "Stops and disables the Windows Network Data Usage Monitoring Driver (NDU) to cut background CPU and RAM use. It does not affect Internet connectivity; per-app data usage statistics may stop updating.", "Backs up the original service startup type. Reverting restores it and starts it again when applicable. Kept out of one-click profiles."),
        ["gaming.nvidia_telemetry"] = new("Disable NVIDIA Telemetry", "Disables NvTelemetryContainer and NVIDIA driver telemetry keys without affecting NVIDIA App, ShadowPlay, or daily usage."),
        ["gaming.nvidia_per_core_dpc"] = new("NVIDIA: Per-Core DPC Distribution", "Enables RmGpsPsEnablePerCpuCoreDpc=1 so NVIDIA driver DPCs distribute across CPU cores instead of piling on Core 0. Requires restart."),
        ["gaming.mouse_acceleration"] = new("Disable Mouse Acceleration (Enhance Pointer Precision)", "Improves pointer consistency in games; reversible."),
        ["gaming.fse_off"] = new("Disable Fullscreen Optimizations (FSE)", "Forces true exclusive fullscreen in supported games. May break overlays or capture."),
        ["gaming.global_timer_resolution"] = new("Global Timer Resolution Requests (Win11 22H2+)", "Sets GlobalTimerResolutionRequests=1 so high-precision game timer requests apply system-wide. Requires restart."),
        ["gaming.usb_input_power_off"] = new("Disable USB/HID Peripheral Power Saving", "Disables D3 power saving (EnhancedPowerManagementEnabled=0) on USB mice, keyboards, and controllers to eliminate wake-up input lag and micro-stutter.", "Backs up each device's parameters before modifying. May require reconnecting the peripheral or restarting."),
        ["gaming.gpu_msi_mode"] = new("Enable MSI Mode on PCIe GPUs", "Enables Message Signaled Interrupts (MSISupported=1) on active PCIe GPUs instead of shared IRQ lines. Requires restart.", "Modern GPUs usually enable this by default. Backs up each GPU's original state before writing. If you also tune MSI from Latency & Network, revert this tweak before using the per-device control so the two backups do not mix."),
        ["gaming.usb_selective_suspend"] = new("Disable USB Selective Suspend (AC)", "Prevents Windows from suspending USB ports/receivers on AC power. Reduces micro-stutter on mice, keyboards, and USB DACs.", "Only affects AC power on the active power plan so laptop battery life is untouched."),
        ["gaming.pcie_aspm_off"] = new("Disable PCIe ASPM Power Saving (AC)", "Disables Link State Power Management on AC power to avoid L0s/L1 wake latency on GPU and NVMe SSDs.", "Only modifies AC power index on the active power plan."),

        ["net.mmcss_throttling_off"] = new("Disable MMCSS Network Throttling & Prioritize Games", "Sets NetworkThrottlingIndex=0xFFFFFFFF, SystemResponsiveness=10, and High priority for MMCSS Games profile to cut network jitter and micro-stutter."),
        ["net.tcp_low_latency"] = new("Low-Latency TCP/IP Stack (Disable Nagle / Delayed ACK)", "Sets TcpAckFrequency=1, TCPNoDelay=1, and TcpDelAckTicks=0 on active physical network interfaces to lower online game ping/jitter.", "Backs up original values per active interface. Fully reversible."),
        ["net.nic_low_latency"] = new("Network Adapter: Disable Power Saving (Advanced)", "Disables Energy-Efficient Ethernet (EEE), power saving (PowerSaveMode/ULPMode), GigaLite, and GreenEthernet on active wired adapters. Reduces latency spikes and link-speed drops from power saving without touching Flow Control, Interrupt Moderation, or offloads (does not lower throughput).", "Driver-dependent. Wi-Fi adapters are not touched: there it can lower throughput and cause drops. Backs up original values per adapter and property. May require an adapter or Windows restart."),
        ["net.download_speed"] = new("Maximize Download Speed (TCP & Receive Buffers)", "Sets the TCP receive window to normal auto-tuning and raises receive buffers on active physical adapters to the driver-supported maximum. Reduces packet loss and helps sustained downloads; reversible.", "Does not exceed your Internet plan limit or improve Wi-Fi coverage: results depend on the router, server, and network driver. Backs up original values per adapter and TCP template so it can be reverted exactly. Adapters without configurable buffers are skipped. Use the Upload Speed tweak for uploads."),
        ["net.upload_speed"] = new("Maximize Upload Speed (Transmit Buffers & QoS)", "Raises transmit buffers on active physical adapters to the driver-supported maximum and removes the QoS bandwidth reservation (NonBestEffortLimit=0) so uploads and sends can sustain more throughput. Does not disable Flow Control or offloads; reversible.", "Does not exceed your contracted upload rate or improve Wi-Fi coverage: results depend on the router, server, and network driver. Backs up original values per adapter and the QoS policy so it can be reverted exactly. Adapters without configurable transmit buffers are skipped."),

        ["ui.show_extensions"] = new("Show File Extensions", "Shows known file extensions in File Explorer for clarity and security."),
        ["ui.show_hidden"] = new("Show Hidden Files", "Displays hidden files and folders in File Explorer."),
        ["ui.classic_context_menu"] = new("Classic Context Menu (Windows 11)", "Restores the classic right-click menu in Windows 11."),
        ["ui.end_task_taskbar"] = new("Enable 'End Task' on Taskbar (Win11)", "Adds End Task to taskbar right-click menus. Requires 22H2 or later."),
        ["ui.disable_sticky_keys"] = new("Disable Sticky Keys Shortcut", "Prevents accidental Sticky Keys popups when pressing Shift repeatedly."),

        ["system.services_trim"] = new("Set Non-Essential Services to Manual / Disabled", "Disables telemetry, fax, retail demo, offline maps, remote registry, AllJoyn, P2P, BranchCache, and WinRM; sets SysMain & TrkWks to Manual."),
        ["system.fast_startup_off"] = new("Disable Fast Startup", "Forces a full shutdown instead of hybrid boot to avoid driver/state glitches. Requires restart."),
        ["system.telemetry_tasks"] = new("Disable Telemetry & Compatibility Tasks", "Disables background telemetry, CEIP, compatibility, and error-reporting tasks. Keeps Windows Update & Defender intact."),
        ["system.maintenance_tasks"] = new("Disable Secondary Maintenance Tasks", "Disables StartupAppTask, PcaPatchDbTask, WinSAT, and Maps update tasks without touching Defender, Windows Update, or TRIM."),
        ["system.network_discovery_manual"] = new("Set Network & Printer Discovery to Manual", "Sets fdPHost, FDResPub, and SSDPSRV to Manual to cut UPnP/SSDP traffic on pure gaming PCs.", "Leave unapplied if you use network printers, file sharing, or DLNA/Chromecast."),
        ["system.storage_sense_aggressive"] = new("Enable Storage Sense (Auto Cleanup)", "Turns on Windows automatic cleanup with your current schedule."),
        ["system.driver_updates_manual"] = new("Manual Driver Updates Only (Windows Update)", "Stops Windows Update from overwriting GPU, audio, or network drivers."),

        ["debloat.edge_policies"] = new("Remove Edge Sidebar, Shopping & Sponsored NTP", "Disables Edge sidebar (Hubs), shopping assistant/coupons, and sponsored new-tab content via policy. Reversible."),
        ["debloat.widgets"] = new("Remove Widgets & News Board (Win11)", "Uninstalls Web Experience Pack & Widgets Platform Runtime and blocks the board via policy.", "Packages are removed for all users and are not restored automatically. Windows Update or Microsoft Store may reinstall components; policies keep the board blocked. May affect the Widgets board and shell web surfaces sharing the package."),
        ["debloat.xbox_ecosystem"] = new("Uninstall Xbox Apps & Gaming Services", "Removes Xbox App, Game Bar, Identity Provider, and Gaming Services.", "Affects Xbox app, Game Pass, Microsoft Store game installs, Game Bar, and Xbox Live features. Windows or Microsoft Store may reinstall components. Does not remove common Windows drivers."),
        ["debloat.xbox_live_services"] = new("Disable Xbox Live & Accessory Services", "Stops and disables XblAuthManager, XblGameSave, XboxNetApiSvc, and XboxGipSvc.", "Disables XblAuthManager, XblGameSave, XboxNetApiSvc, and XboxGipSvc. May affect cloud saves, online features, and Xbox accessories. Service entries are kept so they can be restored."),
        ["debloat.onedrive"] = new("Uninstall OneDrive & Remove Autostart", "Uninstalls OneDrive client, stops processes, removes update task, and blocks sync policy.", "Does not delete the personal OneDrive folder or synced files. Data remains available at OneDrive.com. The Windows Cloud Files driver is kept because other apps use it."),
        ["debloat.clipchamp"] = new("Uninstall Clipchamp", "Preinstalled video editor app.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.bing_news"] = new("Uninstall News (Bing)", "Preinstalled news app.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.bing_weather"] = new("Uninstall Weather", "Preinstalled weather app.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.solitaire"] = new("Uninstall Microsoft Solitaire Collection", "Preinstalled game.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.feedback_hub"] = new("Uninstall Feedback Hub", "Feedback Hub; reinstallable if you need to report problems.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.getstarted"] = new("Uninstall Tips / Get Started", "Tips and getting-started guide.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.todos"] = new("Uninstall Microsoft To Do", "Personal task app; reinstallable from the Store.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.powerautomate"] = new("Uninstall Power Automate", "Preinstalled client; most users do not need it.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.devhome"] = new("Uninstall Dev Home (if present)", "Developer tool preinstalled on some PCs. Requires 23H2 or later.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.copilot_consumer"] = new("Uninstall Copilot app (consumer, if present)", "Uninstalls the Copilot app package when present; does not remove core system components. Requires 22H2 or later.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.3dviewer"] = new("Uninstall 3D Viewer", "Preinstalled 3D viewer app.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.3dbuilder"] = new("Uninstall 3D Builder", "Legacy 3D object editor; unnecessary without 3D printing.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.mixed_reality"] = new("Uninstall Mixed Reality Portal", "Mixed Reality portal; unnecessary without an MR headset.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.people"] = new("Uninstall Contacts (People)", "Preinstalled contacts app.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.skype"] = new("Uninstall Skype (AppX, if present)", "Preinstalled AppX version of Skype.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.maps"] = new("Uninstall Maps", "Preinstalled maps app.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.officehub"] = new("Uninstall Microsoft 365 (Office) hub", "Preinstalled shortcut/hub; does not uninstall desktop Office.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.your_phone"] = new("Uninstall Phone Link", "Phone integration; reinstallable if you use it.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.quickassist"] = new("Uninstall Quick Assist", "Remote assistance tool; reinstallable.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.camera"] = new("Uninstall Windows Camera", "Optional app for webcams; can be reinstalled from Microsoft Store.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.sticky_notes"] = new("Uninstall Sticky Notes", "Windows sticky notes; also removes local data associated with the package.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.sound_recorder"] = new("Uninstall Sound Recorder", "Built-in audio recorder; reinstallable from Microsoft Store.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.media_player"] = new("Uninstall Media Player", "Windows music and media player.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.movies_tv"] = new("Uninstall Movies & TV", "Legacy Windows video player.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.get_help"] = new("Uninstall Get Help", "Microsoft support app; remove it only if you do not use it for assistance.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.outlook"] = new("Uninstall Outlook (new)", "Preinstalled Outlook client; does not remove classic Outlook or desktop Microsoft 365.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.whiteboard"] = new("Uninstall Microsoft Whiteboard", "Optional collaborative whiteboard.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.journal"] = new("Uninstall Microsoft Journal", "Optional handwritten notes and journal app.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.alarms"] = new("Uninstall Clock and Alarms", "Windows clock, timers, and alarms app.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.paint"] = new("Uninstall Paint", "Basic image editor; reinstallable from Microsoft Store.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.cortana"] = new("Uninstall Cortana (legacy)", "Assistant retired by Microsoft; the package only remains on old installations.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.mobile_plans"] = new("Uninstall Mobile Plans", "Mobile data plan app; unnecessary on most PCs.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.print3d"] = new("Uninstall 3D Print", "Preinstalled 3D viewer and printing app; reinstallable from Microsoft Store.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.wallet"] = new("Uninstall Wallet", "Legacy wallet and NFC; does not remove browser payments.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.network_speed_test"] = new("Uninstall Network Speed Test", "Network measurement utility preinstalled on some Windows versions.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.mail_calendar"] = new("Uninstall Mail and Calendar", "Legacy client; new Outlook replaces it. Export your accounts before removing it.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.teams_new"] = new("Uninstall Microsoft Teams (new)", "Teams client installed by the user or system. Do not remove it if you use it for work or school.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.teams_consumer"] = new("Uninstall Teams consumer", "Removes the preinstalled Teams client from Start. Does not affect desktop Teams or work Teams.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

        ["debloat.microsoft_family"] = new("Uninstall Microsoft Family", "Preinstalled parental controls app. If you use time limits or family filters, do not remove it.", "No automatic revert. Reinstall the app from Microsoft Store if you need it."),

    };

    public static void ApplyLanguage(string language, IEnumerable<Tweak> tweaks)
    {
        var isEnglish = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase);
        foreach (var tweak in tweaks)
        {
            if (!SpanishOriginals.ContainsKey(tweak.Id))
                SpanishOriginals[tweak.Id] = new TweakText(tweak.Name, tweak.Description, tweak.Notes);

            if (isEnglish)
            {
                if (English.TryGetValue(tweak.Id, out var en))
                {
                    tweak.Name = en.Name;
                    tweak.Description = en.Description;
                    tweak.Notes = en.Notes;
                }
                else if (tweak.Id.StartsWith("debloat.", StringComparison.Ordinal)
                    && tweak.Name.StartsWith("Desinstalar ", StringComparison.Ordinal))
                {
                    tweak.Name = "Uninstall " + tweak.Name["Desinstalar ".Length..];
                    tweak.Description = "Removes preinstalled Microsoft Store package (" + tweak.Id["debloat.".Length..] + "). Reinstallable from Microsoft Store.";
                    tweak.Notes = "No automatic revert. Reinstall from Microsoft Store if needed.";
                }
            }
            else if (SpanishOriginals.TryGetValue(tweak.Id, out var es))
            {
                tweak.Name = es.Name;
                tweak.Description = es.Description;
                tweak.Notes = es.Notes;
            }
        }
    }
}
