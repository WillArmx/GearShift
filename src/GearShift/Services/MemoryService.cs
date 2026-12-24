using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using GearShift.Models;

namespace GearShift.Services;

public sealed class MemoryService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int infoClass, IntPtr info, int length);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? systemName, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    // Umbral agresivo: se vacía el working set de cualquier proceso recortable que ocupe al
    // menos este importe. Por debajo no compensa (recargar las páginas cuesta más que los MB
    // ganados); los procesos del sistema, el juego y las apps protegidas nunca se tocan.
    private const long TrimMinimumWorkingSetMb = 32;

    private const int SystemMemoryListInformation = 0x50;
    private const int MemoryPurgeStandbyList = 4;
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x0002;

    private static readonly object PrivilegeLock = new();
    private static bool _cleanPrivilegesEnabled;

    /// <summary>RAM física total en MB. Devuelve 0 si Windows no responde.</summary>
    public static long TotalPhysicalMb
    {
        get
        {
            try
            {
                var memory = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                return GlobalMemoryStatusEx(ref memory) ? (long)(memory.ullTotalPhys / (1024 * 1024)) : 0;
            }
            catch { return 0; }
        }
    }

    public MemoryStatus GetStatus()
    {
        var memory = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref memory)) return MemoryStatus.Empty;

        var total = (long)(memory.ullTotalPhys / (1024 * 1024));
        var available = (long)(memory.ullAvailPhys / (1024 * 1024));
        var used = Math.Max(0, total - available);
        var percent = total > 0 ? used * 100.0 / total : 0;
        return new MemoryStatus(total, available, used, Math.Round(percent, 1));
    }

    public (MemoryStatus status, long recoveredMb, int trimmedProcesses, int protectedProcesses,
        bool gameDetected, bool standbyPurged, bool detectionFailed) Clean(
        bool purgeStandby = true, IReadOnlySet<string>? customGameExecutables = null)
    {
        var before = GetStatus();
        var processes = Process.GetProcesses();
        var protection = ProcessProtection.Detect(processes, customGameExecutables);
        var trimmed = 0;

        EnableCleanPrivileges();

        var cleanerThread = Thread.CurrentThread;
        var previousThreadPriority = cleanerThread.Priority;
        try { cleanerThread.Priority = ThreadPriority.BelowNormal; } catch { }

        var foregroundId = GetForegroundProcessId();
        var selfId = Environment.ProcessId;

        try
        {
            // Si hay un juego, no tocamos nada: recargar páginas cuesta más que los MB que se ganan.
            if (!protection.SkipWorkingSetTrim)
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (process.Id == selfId || process.Id == foregroundId) continue;
                        if (!ProcessProtection.CanTrimProcess(
                            process.Id, process.ProcessName, protection.ProtectedProcessIds)) continue;

                        // Los servicios de sesión 0 son del sistema. Recortarlos puede dar pausas globales.
                        try { if (process.SessionId == 0) continue; } catch { continue; }

                        if (process.WorkingSet64 < TrimMinimumWorkingSetMb * 1024 * 1024) continue;

                        // Con un juego abierto las ventanas en segundo plano no están en uso:
                        // recortarlas libera la mayor RAM posible para el juego. Sin juego se
                        // dejan quietas para no provocar tirones al volver a ellas.
                        if (process.MainWindowHandle != IntPtr.Zero && !protection.GameDetected) continue;

                        if (EmptyWorkingSet(process.Handle))
                            trimmed++;
                    }
                    catch { }
                }
            }
        }
        finally
        {
            try { cleanerThread.Priority = previousThreadPriority; } catch { }
            foreach (var process in processes)
                process.Dispose();
        }

        var standbyPurged = false;
        if (purgeStandby && !protection.SkipStandbyPurge)
            standbyPurged = PurgeStandbyList();

        var after = GetStatus();
        var recovered = Math.Max(0, after.AvailableMb - before.AvailableMb);
        return (after, recovered, trimmed, protection.ProtectedProcessIds.Count,
            protection.GameDetected, standbyPurged, protection.DetectionFailed);
    }

    /// <summary>
    /// Purga la lista Standby (incluye las páginas de caché de archivos en espera) sin tocar
    /// los working sets de las apps. Se salta si hay un juego abierto o si la detección falla.
    /// </summary>
    public (MemoryStatus status, long recoveredMb, bool standbyPurged, bool gameDetected, bool detectionFailed) PurgeStandby(
        IReadOnlySet<string>? customGameExecutables = null)
    {
        var before = GetStatus();
        var processes = Process.GetProcesses();
        ProcessProtectionSnapshot protection;
        try
        {
            protection = ProcessProtection.Detect(processes, customGameExecutables);
        }
        catch
        {
            protection = new ProcessProtectionSnapshot(new System.Collections.Generic.HashSet<int>(), false, true);
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }

        if (protection.SkipStandbyPurge)
            return (before, 0, false, protection.GameDetected, protection.DetectionFailed);

        EnableCleanPrivileges();

        var purged = PurgeStandbyList();
        var after = GetStatus();
        return (after, Math.Max(0, after.AvailableMb - before.AvailableMb), purged, false, false);
    }

    private static int GetForegroundProcessId()
    {
        try
        {
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero) return -1;
            GetWindowThreadProcessId(window, out var pid);
            return (int)pid;
        }
        catch { return -1; }
    }

    private static bool PurgeStandbyList()
    {
        var pointer = IntPtr.Zero;
        try
        {
            pointer = Marshal.AllocHGlobal(sizeof(int));
            Marshal.WriteInt32(pointer, MemoryPurgeStandbyList);
            return NtSetSystemInformation(SystemMemoryListInformation, pointer, sizeof(int)) >= 0;
        }
        catch { return false; }
        finally
        {
            if (pointer != IntPtr.Zero) Marshal.FreeHGlobal(pointer);
        }
    }

    public static void EnsureProfilePrivilege()
    {
        lock (PrivilegeLock)
        {
            if (_cleanPrivilegesEnabled) return;
            EnablePrivilege("SeDebugPrivilege");
            EnablePrivilege("SeIncreaseQuotaPrivilege");
            EnablePrivilege("SeProfileSingleProcessPrivilege");
            _cleanPrivilegesEnabled = true;
        }
    }

    private static void EnableCleanPrivileges() => EnsureProfilePrivilege();

    private static void EnablePrivilege(string name)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out token)) return;
            if (!LookupPrivilegeValue(null, name, out var luid)) return;
            var privileges = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled
            };
            AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }
}
