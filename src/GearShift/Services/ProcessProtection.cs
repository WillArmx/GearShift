using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace GearShift.Services;

public sealed record ProcessProtectionSnapshot(
    HashSet<int> ProtectedProcessIds,
    bool GameDetected,
    bool DetectionFailed)
{
    public bool SkipStandbyPurge => GameDetected || DetectionFailed;
}

public static class ProcessProtection
{
    // Solo el nucleus del sistema queda fuera: vaciar su working set puede tumbar la sesion.
    // El resto (shell, dwm, explorer, servicios en segundo plano) se ajusta al minimo.
    // shortcut: el nucleus del sistema no se vacia; Windows no lo tolera de forma estable.
    private static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "memory compression"
    };

    private static readonly HashSet<string> NonGameProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "epicgameslauncher", "epicwebhelper", "galaxyclient",
        "ubisoftconnect", "eadesktop", "origin", "battle.net", "riotclientservices",
        "rockstarlauncher", "rockstarservice", "amazongames", "discord", "obs64",
        "overwolf", "gamebar", "gamebarpresencewriter", "nvcontainer", "nvidia share",
        "radeonsoftware", "amdsoftware", "rtss", "msiafterburner", "spotify",
        "voicemeeter", "steelseriesgg", "razercentral", "lghub", "lghub_agent"
    };

    private static readonly string[] GamePathMarkers =
    {
        @"\steamapps\",
        @"\steamapps\common\",
        @"\epic games\",
        @"\xboxgames\",
        @"\gog galaxy\games\",
        @"\gog games\",
        @"\amazon games\",
        @"\ubisoft game launcher\games\",
        @"\ea games\",
        @"\battle.net\",
        @"\riot games\",
        @"\rockstar games\",
        @"\world of warcraft\",
        @"\overwatch\",
        @"\diablo iv\",
        @"\call of duty\",
        @"\games\",
        @"\juegos\"
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32First(IntPtr snapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32Next(IntPtr snapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint SnapshotProcesses = 0x00000002;

    public static bool IsCriticalProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        return CriticalNames.Contains(processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName);
    }

    public static bool IsKnownGamePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var normalized = path.Replace('/', '\\').ToLowerInvariant();
        return GamePathMarkers.Any(normalized.Contains);
    }

    public static bool IsGameProcess(string processName, string? path, IReadOnlySet<string>? customExecutables = null)
    {
        if (NonGameProcessNames.Contains(processName)) return false;
        if (customExecutables is not null && customExecutables.Count > 0)
        {
            var normalized = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? processName[..^4]
                : processName;
            if (customExecutables.Contains(normalized)) return true;
        }
        return IsKnownGamePath(path) || IsLikelyGameExecutable(processName);
    }

    /// <summary>
    /// Lanzadores, clientes de chat y grabadores: nunca deben adelantarse al juego.
    /// </summary>
    public static bool IsKnownNonGameProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        return NonGameProcessNames.Contains(processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName);
    }

    public static bool CanTrimProcess(
        int processId,
        string processName,
        IReadOnlySet<int> protectedProcessIds)
    {
        return processId > 4
            && processId != Environment.ProcessId
            && !protectedProcessIds.Contains(processId)
            && !processName.Equals("GearShift", StringComparison.OrdinalIgnoreCase)
            && !processName.Equals("VervantOptimizer", StringComparison.OrdinalIgnoreCase)
            && !IsCriticalProcessName(processName);
    }

    public static ProcessProtectionSnapshot Detect(Process[] processes)
    {
        var protectedIds = new HashSet<int>();
        var gameDetected = false;
        var detectionFailed = false;

        foreach (var process in processes)
        {
            try
            {
                if (!IsGameProcess(process.ProcessName, process.MainModule?.FileName))
                    continue;

                protectedIds.Add(process.Id);
                gameDetected = true;
            }
            catch { }
        }

        try
        {
            var parents = ReadParentProcessIds();
            if (parents is null) detectionFailed = true;
            else AddDescendants(protectedIds, parents);
        }
        catch { detectionFailed = true; }

        return new ProcessProtectionSnapshot(protectedIds, gameDetected, detectionFailed);
    }

    private static bool IsLikelyGameExecutable(string processName)
    {
        return processName.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase)
            || processName.EndsWith("-WinGDK-Shipping", StringComparison.OrdinalIgnoreCase)
            || processName.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("VALORANT", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("cs2", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("r5apex", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("GTA5", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("Cyberpunk2077", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("eldenring", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("Overwatch", StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<int, int>? ReadParentProcessIds()
    {
        var parents = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return null;

        try
        {
            var entry = new PROCESSENTRY32 { Size = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (!Process32First(snapshot, ref entry)) return null;

            do
            {
                if (entry.ProcessId > 0 && entry.ProcessId <= int.MaxValue
                    && entry.ParentProcessId <= int.MaxValue)
                {
                    parents[(int)entry.ProcessId] = (int)entry.ParentProcessId;
                }

                entry.Size = (uint)Marshal.SizeOf<PROCESSENTRY32>();
            } while (Process32Next(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return parents;
    }

    private static void AddDescendants(HashSet<int> protectedIds, Dictionary<int, int> parents)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var pair in parents)
            {
                if (protectedIds.Contains(pair.Value) && protectedIds.Add(pair.Key))
                    changed = true;
            }
        }
    }
}
