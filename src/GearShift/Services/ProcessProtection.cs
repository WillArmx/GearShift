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
    /// <summary>
    /// Con un juego abierto sí se recortan los procesos secundarios ocultos: el juego y
    /// todos sus descendientes quedan protegidos. Solo se omite todo si la detección falla,
    /// porque entonces no se puede garantizar qué proceso pertenece al juego.
    /// </summary>
    public bool SkipWorkingSetTrim => DetectionFailed;

    /// <summary>
    /// Con un juego abierto no se purga la lista Standby: son páginas de caché útiles y
    /// vaciarlas obliga a leer de disco, lo que provoca tirones durante la partida.
    /// </summary>
    public bool SkipStandbyPurge => GameDetected || DetectionFailed;
}

public static class ProcessProtection
{
    // Tocar el working set o la prioridad de estos procesos termina en tirones, parpadeos
    // o audio cortado. Mejor dejarlos en paz.
    private static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "memory compression"
    };

    private static readonly HashSet<string> MemoryTrimProtectedNames = new(CriticalNames, StringComparer.OrdinalIgnoreCase)
    {
        "dwm", "explorer", "sihost", "fontdrvhost", "ctfmon", "taskhostw", "runtimebroker",
        "shellexperiencehost", "startmenuexperiencehost", "searchhost", "searchapp", "textinputhost",
        "applicationframehost", "lockapp", "logonui", "wudfhost", "audiodg", "spoolsv",
        "securityhealthservice", "msmpeng", "nissrv", "sgrmbroker", "lsaiso", "smartscreen",
        "nvcontainer", "nvdisplay.container", "amdow", "amdfendrsr"
    };

    // dwm y audiodg no se suspenden ni se matan nunca. Explorer se deja fuera a propósito:
    // para eso ya hay un botón de reiniciar el shell.
    private static readonly HashSet<string> ManagementProtectedNames = new(CriticalNames, StringComparer.OrdinalIgnoreCase)
    {
        "dwm", "audiodg", "fontdrvhost", "logonui", "securityhealthservice", "msmpeng", "nissrv",
        "sgrmbroker", "lsaiso", "smartscreen"
    };

    // El RevLimiter no toca el compositor ni el audio: bajarlos de prioridad rompe el
    // frame pacing y suena mal.
    private static readonly HashSet<string> ThrottleProtectedNames = new(MemoryTrimProtectedNames, StringComparer.OrdinalIgnoreCase)
    {
        "dwm", "audiodg", "explorer", "searchhost", "searchapp", "textinputhost",
        "shellexperiencehost", "startmenuexperiencehost", "applicationframehost", "lockapp",
        "runtimebroker", "sihost", "ctfmon", "fontdrvhost", "taskhostw"
    };

    private static readonly HashSet<string> NonGameProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "epicgameslauncher", "epicwebhelper", "galaxyclient",
        "ubisoftconnect", "eadesktop", "origin", "battle.net", "riotclientservices",
        "riotclient", "riotclientux", "leagueclient", "leagueclientux", "goggalaxy",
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

    // Los lanzadores comparten carpeta raíz con los juegos y dejan ayudantes siempre abiertos
    // (Agent, Launcher, SocialClubHelper…): nada de lo que hay aquí es un juego.
    private static readonly string[] LauncherPathMarkers =
    {
        @"\battle.net\agent\",
        @"\program files (x86)\battle.net\",
        @"\program files\battle.net\",
        @"\rockstar games\launcher\",
        @"\rockstar games\social club\",
        @"\riot games\riot client\",
        @"\epic games\launcher\",
        @"\epic games\epic online services\"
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
        return CriticalNames.Contains(NormalizeName(processName));
    }

    /// <summary>No se le puede vaciar el working set sin arriesgar tirones o inestabilidad.</summary>
    public static bool IsProtectedFromMemoryTrim(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return true;
        return MemoryTrimProtectedNames.Contains(NormalizeName(processName));
    }

    /// <summary>No se debe cambiar su prioridad, suspender ni finalizar desde la app.</summary>
    public static bool IsProtectedFromManagement(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return true;
        return ManagementProtectedNames.Contains(NormalizeName(processName));
    }

    /// <summary>El RevLimiter no debe bajar la prioridad de estos procesos.</summary>
    public static bool IsProtectedFromThrottling(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return true;
        return ThrottleProtectedNames.Contains(NormalizeName(processName));
    }

    private static string NormalizeName(string processName)
        => processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

    public static bool IsKnownGamePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var normalized = path.Replace('/', '\\').ToLowerInvariant();
        return !LauncherPathMarkers.Any(normalized.Contains) && GamePathMarkers.Any(normalized.Contains);
    }

    public static bool IsGameProcess(string processName, string? path, IReadOnlySet<string>? customExecutables = null)
    {
        if (NonGameProcessNames.Contains(processName)) return false;
        if (customExecutables is not null && customExecutables.Count > 0)
        {
            var normalized = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? processName[..^4]
                : processName;
            if (customExecutables.Contains(normalized)
                || customExecutables.Contains(normalized + ".exe"))
                return true;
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
            && !IsProtectedFromMemoryTrim(processName);
    }

    /// <summary>Mira si hay un juego abierto para no lanzar limpiezas o diagnósticos pesados.</summary>
    public static bool IsGameSession(out bool detectionFailed, IReadOnlySet<string>? customGameExecutables = null)
    {
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { detectionFailed = true; return false; }

        try
        {
            var snapshot = Detect(processes, customGameExecutables);
            detectionFailed = snapshot.DetectionFailed;
            return snapshot.GameDetected;
        }
        catch
        {
            detectionFailed = true;
            return false;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    /// <summary>
    /// Busca juegos y sus procesos hijos. customGameExecutables sirve para los que están
    /// fuera de las carpetas típicas.
    /// </summary>
    public static ProcessProtectionSnapshot Detect(
        Process[] processes,
        IReadOnlySet<string>? customGameExecutables = null)
    {
        var protectedIds = new HashSet<int>();
        var gameDetected = false;
        var detectionFailed = false;

        foreach (var process in processes)
        {
            try
            {
                string? path = null;
                try { path = process.MainModule?.FileName; } catch { }
                if (!IsGameProcess(process.ProcessName, path, customGameExecutables))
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

    /// <summary>
    /// Devuelve los PIDs raíz más todos sus descendientes (procesos hijo, nieto, …).
    /// Sirve para aplicar el Modo Turbo y la guarda de memoria a los procesos hijos de un
    /// juego, no solo al ejecutable principal. Si no se puede leer el árbol se devuelve solo
    /// las raíces, de modo que nunca se pierde el objetivo principal.
    /// </summary>
    public static HashSet<int> GetDescendantPids(IReadOnlySet<int> rootPids)
    {
        var result = new HashSet<int>(rootPids);
        var parents = ReadParentProcessIds();
        if (parents is not null) AddDescendants(result, parents);
        return result;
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
