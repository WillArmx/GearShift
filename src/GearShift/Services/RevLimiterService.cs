using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

// Reduce temporalmente a BelowNormal procesos secundarios que saturen la CPU y restaura
// su prioridad original al bajar la carga o al cerrar GearShift.
public sealed class RevLimiterService : IDisposable
{
    public static readonly string StatusPath = Path.Combine(
        AppDataPaths.SharedDirectory, "revlimiter-state.txt");
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private readonly Dictionary<int, (DateTime StartUtc, ProcessPriorityClass Original)> _throttled = new();
    private readonly Dictionary<int, (TimeSpan CpuTime, DateTime SampleUtc)> _lastSamples = new();
    private readonly object _sync = new();
    private ProcessProtectionSnapshot? _protectionCache;
    private DateTime _protectionCacheUtc;
    private bool _disposed;

    public int ActiveThrottledCount
    {
        get { lock (_sync) return _throttled.Count; }
    }

    private string _lastActionSummary = "RevLimiter en espera.";
    private string? _lastContainedProcess;
    private double _lastContainedCpu;
    public string LastActionSummary => _lastContainedProcess is not null
        ? LocalizationService.Tr("RevLimiter contuvo a {0} ({1:F0}% CPU).", _lastContainedProcess, _lastContainedCpu)
        : LocalizationService.Tr(_lastActionSummary);

    public void Tick(bool enabled, int foregroundPid = 0, IReadOnlySet<int>? protectedPids = null,
        IReadOnlySet<string>? customGameExecutables = null)
    {
        if (_disposed) return;
        if (!enabled)
        {
            RestoreAll();
            _lastActionSummary = "RevLimiter desactivado.";
            return;
        }

        if (foregroundPid <= 0)
            foregroundPid = GetForegroundPid();

        var now = DateTime.UtcNow;
        var cpuCount = Math.Max(1, Environment.ProcessorCount);
        var selfId = Environment.ProcessId;
        var processes = Process.GetProcesses();
        ProcessProtectionSnapshot? gameProtected = null;

        lock (_sync)
        {
            var seen = new HashSet<int>();
            foreach (var proc in processes)
            {
                try
                {
                    var pid = proc.Id;
                    seen.Add(pid);
                    if (pid <= 4 || pid == selfId || pid == foregroundPid)
                        continue;
                    if (protectedPids is not null && protectedPids.Contains(pid))
                        continue;
                    if (ProcessProtection.IsProtectedFromThrottling(proc.ProcessName))
                        continue;
                    try { if (proc.SessionId == 0) continue; } catch { continue; }

                    // No se baja la prioridad de una app que el usuario puede estar viendo
                    // o usando: el cambio se notaría como tirones al cambiar de ventana.
                    try { if (proc.MainWindowHandle != IntPtr.Zero) continue; } catch { continue; }

                    var cpuTime = proc.TotalProcessorTime;
                    if (_lastSamples.TryGetValue(pid, out var prev))
                    {
                        var elapsedMs = (now - prev.SampleUtc).TotalMilliseconds;
                        if (elapsedMs >= 1000)
                        {
                            var cpuPct = (cpuTime - prev.CpuTime).TotalMilliseconds / (elapsedMs * cpuCount) * 100.0;
                            _lastSamples[pid] = (cpuTime, now);

                            if (cpuPct >= 28.0 && !_throttled.ContainsKey(pid))
                            {
                                gameProtected ??= GetProtection(processes, customGameExecutables);
                                // Si no se pudo verificar qué es un juego, no se arriesga a
                                // contener un proceso que forme parte de la partida.
                                if (gameProtected.DetectionFailed
                                    || gameProtected.ProtectedProcessIds.Contains(pid))
                                    continue;
                                if (ProcessProtection.IsProtectedFromThrottling(proc.ProcessName))
                                    continue;
                                var current = proc.PriorityClass;
                                if (current is ProcessPriorityClass.Normal or ProcessPriorityClass.AboveNormal)
                                {
                                    proc.PriorityClass = ProcessPriorityClass.BelowNormal;
                                    _throttled[pid] = (proc.StartTime.ToUniversalTime(), current);
                                    _lastActionSummary = "RevLimiter en espera.";
                                    _lastContainedProcess = proc.ProcessName;
                                    _lastContainedCpu = cpuPct;
                                    EngineLog.Write(LastActionSummary);
                                }
                            }
                            else if (cpuPct < 10.0 && _throttled.TryGetValue(pid, out var saved))
                            {
                                try { proc.PriorityClass = saved.Original; } catch { }
                                _throttled.Remove(pid);
                            }
                        }
                    }
                    else
                    {
                        _lastSamples[pid] = (cpuTime, now);
                    }
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }

            foreach (var dead in _throttled.Keys.Where(id => !seen.Contains(id)).ToList())
                _throttled.Remove(dead);
            foreach (var dead in _lastSamples.Keys.Where(id => !seen.Contains(id)).ToList())
                _lastSamples.Remove(dead);
        }
    }

    /// <summary>
    /// Reutiliza la detección de juegos durante unos segundos. Sin esta caché, un proceso
    /// de fondo que mantenga la CPU alta obligaba a recorrer todos los MainModule cada 2 s.
    /// </summary>
    private ProcessProtectionSnapshot GetProtection(Process[] processes, IReadOnlySet<string>? customGames)
    {
        var now = DateTime.UtcNow;
        if (_protectionCache is not null && (now - _protectionCacheUtc).TotalSeconds < 5)
            return _protectionCache;

        _protectionCache = ProcessProtection.Detect(processes, customGames);
        _protectionCacheUtc = now;
        return _protectionCache;
    }

    public void RestoreAll()
    {
        lock (_sync)
        {
            foreach (var (pid, saved) in _throttled.ToList())
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    if (proc.StartTime.ToUniversalTime() == saved.StartUtc)
                        proc.PriorityClass = saved.Original;
                }
                catch { }
            }
            _throttled.Clear();
        }
    }

    private static int GetForegroundPid()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(hwnd, out var pid);
            return (int)pid;
        }
        catch { return 0; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RestoreAll();
    }
}
