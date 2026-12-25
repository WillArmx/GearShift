using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using GearShift.Models;

namespace GearShift.Services;

public sealed class ProcessManagerService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint Low;
        public uint High;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private readonly Dictionary<int, (TimeSpan Cpu, DateTime At)> _samples = new();
    private readonly HashSet<int> _suspended = new();
    private readonly object _cpuLock = new();
    private long? _lastIdle;
    private long? _lastKernel;
    private long? _lastUser;

    public static readonly string[] PriorityNames =
    {
        "Idle", "BelowNormal", "Normal", "AboveNormal", "High"
    };

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    public List<ProcessRow> Snapshot()
    {
        var now = DateTime.UtcNow;
        var cores = Math.Max(1, Environment.ProcessorCount);
        var rows = new List<ProcessRow>();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var cpu = process.TotalProcessorTime;
                double percent = 0;
                if (_samples.TryGetValue(process.Id, out var previous))
                {
                    var elapsed = (now - previous.At).TotalMilliseconds;
                    if (elapsed > 0)
                        percent = Math.Clamp((cpu - previous.Cpu).TotalMilliseconds / elapsed / cores * 100.0, 0, 100);
                }
                _samples[process.Id] = (cpu, now);

                rows.Add(ReadRow(process, percent));
            }
            catch { }
            finally { process.Dispose(); }
        }

        var alive = rows.Select(row => row.Id).ToHashSet();
        foreach (var dead in _samples.Keys.Where(id => !alive.Contains(id)).ToList())
            _samples.Remove(dead);
        _suspended.RemoveWhere(id => !alive.Contains(id));

        return rows.OrderByDescending(row => row.MemoryMb).ToList();
    }

    /// <summary>Lista ligera para la vista de RAM; no muestrea CPU, afinidad ni prioridad.</summary>
    public List<ProcessRow> TopMemoryConsumers(int count)
    {
        var rows = new List<ProcessRow>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                rows.Add(new ProcessRow
                {
                    Id = process.Id,
                    Name = process.ProcessName,
                    MemoryMb = Math.Round(process.WorkingSet64 / 1048576.0, 1)
                });
            }
            catch { }
            finally { process.Dispose(); }
        }
        return rows.OrderByDescending(row => row.MemoryMb).Take(Math.Max(1, count)).ToList();
    }

    private ProcessRow ReadRow(Process process, double cpuPercent)
    {
        long affinity;
        try { affinity = (long)process.ProcessorAffinity; }
        catch { affinity = 0; }

        return new ProcessRow
        {
            Id = process.Id,
            Name = process.ProcessName,
            MemoryMb = Math.Round(process.WorkingSet64 / 1048576.0, 1),
            CpuPercent = Math.Round(cpuPercent, 1),
            Priority = SafePriorityName(process),
            AffinityMask = affinity,
            IsSuspended = _suspended.Contains(process.Id),
            IsSystem = IsSystemProcess(process) || ProcessProtection.IsCriticalProcessName(process.ProcessName)
        };
    }

    public double? SampleSystemCpuUsage()
    {
        if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
            return null;

        var idle = ToLong(idleTime);
        var kernel = ToLong(kernelTime);
        var user = ToLong(userTime);

        lock (_cpuLock)
        {
            if (_lastIdle is null || _lastKernel is null || _lastUser is null)
            {
                _lastIdle = idle;
                _lastKernel = kernel;
                _lastUser = user;
                return null;
            }

            var idleDelta = idle - _lastIdle.Value;
            var totalDelta = (kernel - _lastKernel.Value) + (user - _lastUser.Value);
            _lastIdle = idle;
            _lastKernel = kernel;
            _lastUser = user;

            if (totalDelta <= 0) return null;
            return Math.Round(Math.Clamp((1.0 - idleDelta / (double)totalDelta) * 100.0, 0, 100), 1);
        }
    }

    private static long ToLong(FILETIME value)
        => ((long)value.High << 32) | value.Low;

    private static bool IsSystemProcess(Process process)
    {
        if (process.Id <= 4) return true;
        try { return process.SessionId == 0; }
        catch { return true; }
    }

    private static string SafePriorityName(Process process)
    {
        try { return process.PriorityClass.ToString(); }
        catch { return "Normal"; }
    }

    private static bool CanManage(Process process)
    {
        if (process.Id <= 4 || process.Id == Environment.ProcessId) return false;
        if (ProcessProtection.IsProtectedFromManagement(process.ProcessName)) return false;
        try
        {
            using var current = Process.GetCurrentProcess();
            return process.SessionId != 0 && process.SessionId == current.SessionId;
        }
        catch { return false; }
    }

    public bool SetPriority(int pid, string priorityName)
    {
        try
        {
            if (!Enum.TryParse<ProcessPriorityClass>(priorityName, true, out var priority)) return false;
            if (priority == ProcessPriorityClass.RealTime) priority = ProcessPriorityClass.High;

            using var process = Process.GetProcessById(pid);
            if (!CanManage(process)) return false;
            process.PriorityClass = priority;
            return true;
        }
        catch { return false; }
    }

    public bool SetAffinity(int pid, long mask)
    {
        if (mask <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!CanManage(process)) return false;
            process.ProcessorAffinity = (IntPtr)mask;
            return true;
        }
        catch { return false; }
    }

    public bool KillProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!CanManage(process)) return false;
            process.Kill(true);
            _suspended.Remove(pid);
            return true;
        }
        catch { return false; }
    }

    public bool SuspendProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!CanManage(process)) return false;
            if (NtSuspendProcess(process.Handle) != 0) return false;
            _suspended.Add(pid);
            return true;
        }
        catch { return false; }
    }

    public bool ResumeProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!CanManage(process)) return false;
            if (NtResumeProcess(process.Handle) != 0) return false;
            _suspended.Remove(pid);
            return true;
        }
        catch { return false; }
    }

    public bool IsSuspended(int pid) => _suspended.Contains(pid);

    public bool TrimWorkingSet(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!CanManage(process)) return false;
            if (ProcessProtection.IsProtectedFromMemoryTrim(process.ProcessName)) return false;
            return EmptyWorkingSet(process.Handle);
        }
        catch { return false; }
    }

    public bool OpenFileLocation(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var path = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true
            });
            return true;
        }
        catch { return false; }
    }

    public string GetProcessDetails(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var path = "—";
            try { path = process.MainModule?.FileName ?? "—"; } catch { }
            var started = "—";
            try { started = process.StartTime.ToString("g"); } catch { }
            var threads = "—";
            try { threads = process.Threads.Count.ToString(); } catch { }
            var handles = "—";
            try { handles = process.HandleCount.ToString(); } catch { }
            return LocalizationService.Tr("Ruta: {0}\nInicio: {1}  ·  Subprocesos: {2}  ·  Identificadores: {3}",
                path, started, threads, handles);
        }
        catch { return LocalizationService.Tr("No se pudo leer la información del proceso."); }
    }

    public void RestoreBoosted()
    {
        // El Modo Turbo vive ahora en TurboService (prioridad de CPU, hilo, E/S y EcoQoS).
    }

    /// <summary>
    /// Reinicia el Explorador para que aplique los cambios de apariencia. Windows suele
    /// relanzar el shell automáticamente; si no lo hace en 4 s, se inicia uno nuevo.
    /// </summary>
    public bool RestartShell()
    {
        var killed = false;
        foreach (var process in Process.GetProcessesByName("explorer"))
        {
            try
            {
                process.Kill();
                killed = true;
            }
            catch { }
            finally { process.Dispose(); }
        }

        if (!killed) return false;

        for (var attempt = 0; attempt < 40; attempt++)
        {
            System.Threading.Thread.Sleep(100);
            if (Process.GetProcessesByName("explorer").Length > 0) return true;
        }

        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo { FileName = explorer, UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    private static uint GetForegroundProcessId()
    {
        try
        {
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(window, out var pid);
            return pid;
        }
        catch { return 0; }
    }
}
