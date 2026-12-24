using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using GearShift.Models;

namespace GearShift.Services;

/// <summary>Resultado de un ciclo de la guarda de memoria por sesión de juego.</summary>
public sealed record GameGuardResult(
    bool GameDetected,
    int SuspendedNow,
    int ResumedNow);

/// <summary>
/// Guarda de memoria por sesión de juego (opcional, desactivada por defecto). Cuando hay un
/// juego abierto suspende y recorta las apps de fondo pesadas no esenciales (navegadores y
/// sincronización en la nube) para liberar la mayor RAM posible; las reanuda al terminar la
/// sesión. Nunca toca el juego, el sistema, el audio, el shell, los lanzadores, las super-
/// posiciones ni GearShift.
///
/// Los procesos suspendidos se registran en un archivo de estado con su hora de creación, así
/// que pueden reanudarse incluso tras un fallo de GearShift y sin confundir un PID reutilizado.
/// Cuando no hay juego (o la guarda está desactivada) se reanuda todo.
/// </summary>
public sealed class GameMemoryGuard : IDisposable
{
    public static readonly string StatePath = Path.Combine(
        AppDataPaths.SharedDirectory, "game-memory-guard.json");

    // Lista blanca conservadora de apps que se pueden pausar durante un juego sin perder
    // trabajo ni interrumpir al usuario. Se excluyen a propósito:
    //  - Comunicación (Discord, Slack, Teams, Zoom, WhatsApp): el usuario puede estar en llamada.
    //  - Multimedia (Spotify, iTunes, VLC): el usuario puede estar escuchando música.
    //  - Lanzadores de juegos (Steam, Epic, …): algunos juegos los necesitan activos (DRM).
    //  - Superposiciones/grabación (OBS, RTSS, Afterburner): el usuario puede estar retransmitiendo.
    //  - Oficina (Word, Excel): riesgo de trabajo sin guardar si algo sale mal.
    // El sistema, el audio, el shell, el juego y GearShift nunca se tocan (doble protección).
    private static readonly HashSet<string> SuspendableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Navegadores (mayor consumidor de RAM; las pestañas las conserva el propio navegador).
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi",
        // Sincronización en la nube (pausar la sincronización es reversible y sin pérdida).
        "onedrive", "dropbox", "googledrivesync"
    };

    // PROCESS_SUSPEND_RESUME = 0x0800 (0x0100 es PROCESS_SET_QUOTA y provoca ACCESS_DENIED
    // al suspender). QUERY_INFORMATION + VM_READ permiten leer la hora de creación y vaciar el
    // working set.
    private const uint ProcessSuspendResume = 0x0800;
    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessVmRead = 0x0010;

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(
        IntPtr hProcess, out long lpCreationTime, out long lpExitTime, out long lpKernelTime, out long lpUserTime);

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private sealed class GuardState
    {
        public List<GuardEntry> Suspended { get; set; } = new();
    }

    private sealed class GuardEntry
    {
        public int Pid { get; set; }
        public string Name { get; set; } = "";
        public long CreationTime { get; set; }
    }

    private readonly object _sync = new();
    private bool _disposed;

    /// <summary>Ejecuta un ciclo de la guarda. Llamado por el motor o por el bucle de la UI.</summary>
    public GameGuardResult Tick(AppSettings settings, IReadOnlySet<string>? customGames)
    {
        lock (_sync)
        {
            if (_disposed) return new GameGuardResult(false, 0, 0);

            Process[] processes;
            try { processes = Process.GetProcesses(); }
            catch { return new GameGuardResult(false, 0, 0); }

            try
            {
                var snap = ProcessProtection.Detect(processes, customGames);

                // Desactivada, detección no fiable o sin juego: reanudar todo lo suspendido.
                if (!settings.GameMemoryGuardEnabled || snap.DetectionFailed || !snap.GameDetected)
                    return ResumeAllLocked();

                // Hay juego: suspender y recortar las candidatas aún no registradas, usando
                // el mismo barrido de procesos (una sola pasada por ciclo).
                var state = LoadState();
                var tracked = state.Suspended.ToDictionary(e => e.Pid);
                var suspendedNow = 0;

                foreach (var proc in processes)
                {
                    try
                    {
                        if (!IsSuspendCandidate(proc, snap.ProtectedProcessIds)) continue;
                        if (tracked.ContainsKey(proc.Id)) continue; // ya suspendido por nosotros

                        if (SuspendAndTrim(proc.Id, out var creation))
                        {
                            tracked[proc.Id] = new GuardEntry
                            {
                                Pid = proc.Id,
                                Name = SafeName(proc),
                                CreationTime = creation
                            };
                            suspendedNow++;
                        }
                    }
                    catch { }
                }

                // Descartar entradas de procesos que ya cerraron.
                state.Suspended = tracked.Values
                    .Where(e => ProcessStillExists(e.Pid, e.CreationTime))
                    .ToList();
                SaveState(state);

                return new GameGuardResult(true, suspendedNow, 0);
            }
            finally
            {
                foreach (var proc in processes) proc.Dispose();
            }
        }
    }

    /// <summary>Reanuda todo lo suspendido por la guarda (botón «Restaurar» de la UI y Dispose).</summary>
    public int RestoreAll()
    {
        lock (_sync)
        {
            if (_disposed) return 0;
            return ResumeAllLocked().ResumedNow;
        }
    }

    /// <summary>Cantidad de procesos suspendidos ahora mismo (para el estado de la UI).</summary>
    public int SuspendedCount
    {
        get { lock (_sync) return _disposed ? 0 : LoadState().Suspended.Count; }
    }

    /// <summary>Nombres de los procesos suspendidos (para el estado de la UI).</summary>
    public IReadOnlyList<string> SuspendedNames
    {
        get
        {
            lock (_sync)
            {
                if (_disposed) return Array.Empty<string>();
                return LoadState().Suspended
                    .Select(e => e.Name)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }
    }

    private GameGuardResult ResumeAllLocked()
    {
        var state = LoadState();
        var resumed = ResumeEntries(state.Suspended);
        SaveState(new GuardState());
        return new GameGuardResult(false, 0, resumed);
    }

    private static bool IsSuspendCandidate(Process proc, HashSet<int> gameProtected)
    {
        if (proc.Id <= 4 || proc.Id == Environment.ProcessId) return false;

        string name;
        try { name = proc.ProcessName; }
        catch { return false; }

        if (name.Contains("GearShift", StringComparison.OrdinalIgnoreCase)) return false;
        if (gameProtected.Contains(proc.Id)) return false;             // juego o hijo del juego
        if (ProcessProtection.IsCriticalProcessName(name)) return false;
        if (ProcessProtection.IsKnownNonGameProcess(name)) return false; // lanzadores/shell/overlays

        var normalized = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return SuspendableNames.Contains(normalized);
    }

    private static string SafeName(Process proc)
    {
        try { return proc.ProcessName; }
        catch { return "?"; }
    }

    private static bool SuspendAndTrim(int pid, out long creationTime)
    {
        creationTime = 0;
        var handle = OpenProcess(ProcessSuspendResume | ProcessQueryInformation | ProcessVmRead, false, pid);
        if (handle == IntPtr.Zero) return false;

        try
        {
            if (!GetProcessTimes(handle, out creationTime, out _, out _, out _))
                return false;

            // Vaciar el working set mientras el proceso aún corre: es la ruta probada de
            // MemoryService (con SeProfileSingleProcessPrivilege) y libera la RAM hacia
            // Standby. Luego se suspende para que no se recupere durante la partida.
            MemoryService.EnsureProfilePrivilege();
            EmptyWorkingSet(handle);

            // NtSuspendProcess devuelve 0 al éxito. Congelar el proceso evita que vuelva a
            // tocar las páginas que acabamos de liberar.
            if (NtSuspendProcess(handle) != 0)
                return false;

            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static int ResumeEntries(List<GuardEntry> entries)
    {
        if (entries.Count == 0) return 0;
        var resumed = 0;
        foreach (var entry in entries)
        {
            try
            {
                if (!ProcessStillExists(entry.Pid, entry.CreationTime)) continue;
                var handle = OpenProcess(ProcessSuspendResume, false, entry.Pid);
                if (handle == IntPtr.Zero) continue;
                try
                {
                    if (NtResumeProcess(handle) == 0) resumed++;
                }
                finally { CloseHandle(handle); }
            }
            catch { }
        }
        return resumed;
    }

    private static bool ProcessStillExists(int pid, long creationTime)
    {
        if (creationTime == 0) return true; // sin hora de creación: no se puede verificar, asumir vivo
        var handle = OpenProcess(ProcessQueryInformation, false, pid);
        if (handle == IntPtr.Zero) return false;
        try
        {
            return GetProcessTimes(handle, out var creation, out _, out _, out _) && creation == creationTime;
        }
        finally { CloseHandle(handle); }
    }

    private static GuardState LoadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return new GuardState();
            var state = JsonSerializer.Deserialize<GuardState>(File.ReadAllText(StatePath));
            state ??= new GuardState();
            state.Suspended ??= new List<GuardEntry>();
            return state;
        }
        catch
        {
            return new GuardState();
        }
    }

    private static void SaveState(GuardState state)
    {
        try
        {
            // Sin entradas: borrar el archivo. Así la guarda desactivada deja de escanear
            // procesos (el ciclo la salta al no existir estado que limpiar).
            if (state.Suspended.Count == 0)
            {
                if (File.Exists(StatePath)) File.Delete(StatePath);
                return;
            }

            var dir = Path.GetDirectoryName(StatePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
            var tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, json);
            if (File.Exists(StatePath)) File.Replace(tmp, StatePath, null, ignoreMetadataErrors: true);
            else File.Move(tmp, StatePath);
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        // No se reanuda aquí a propósito: el motor puede estar cerrando la sesión de juego.
        // La reanudación la hace el ciclo siguiente (sin juego) o el botón «Restaurar» de la UI.
    }
}
