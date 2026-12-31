using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace GearShift.Services;

// Modo Turbo: prioriza el juego activo y sus procesos hijo (CPU en High, hilo principal en
// Highest, E/S en High y sin EcoQoS) y restaura todo al desactivar o parar el motor. Si no hay
// juego detectado, sube solo la ventana en primer plano a AboveNormal para no ahogar el audio.
public sealed class TurboService : IDisposable
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessSetInformation = 0x0200;
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint PrivilegeEnabled = 0x0002;

    private const int ProcessIoPriority = 33; // PROCESSINFOCLASS (Windows SDK 10.0.26100)
    private const uint IoPriorityNormal = 2;
    private const uint IoPriorityHigh = 3;

    // La clase de E/S no es estable entre versiones de Windows, así que se comprueba en
    // ejecución: solo se acepta la que devuelve un valor de 0 a 4, acepta la escritura y
    // lo relee. La comprobación escribe el valor leído, nunca otro.
    private static readonly int[] IoPriorityCandidates = { 33, 32, 34, 35, 36, 37, 38, 39, 40 };
    private static int _ioPriorityClass = -1;
    private static bool _ioPriorityResolved;
    private static bool _ioPrivilegeChecked;
    private static bool _ioPrivilegeEnabled;

    private const int ProcessPowerThrottling = 4; // SetProcessInformation
    private const uint PowerThrottlingExecutionSpeed = 0x1;
    private const uint PowerThrottlingCurrentVersion = 1;

    /// <summary>Estado que la interfaz muestra y que el motor escribe al cambiar de objetivo.</summary>
    public static readonly string StatusPath = Path.Combine(
        AppDataPaths.SharedDirectory, "turbo-state.txt");

    private sealed class BoostedProcess
    {
        public int ProcessId;
        public DateTime StartTimeUtc;
        public bool IsGame;
        public ProcessPriorityClass PriorityClass;
        public bool PriorityChanged;
        public uint IoPriority;
        public bool IoChanged;
        public int ThreadId;
        public ThreadPriorityLevel ThreadPriority;
        public bool ThreadChanged;
    }

    private readonly Dictionary<int, BoostedProcess> _boosted = new();
    private readonly HashSet<int> _reported = new();
    // Leer MainModule de todos los procesos cada 5 s es caro y genera E/S. La ruta de un
    // proceso no cambia durante su vida, así que se consulta una vez y se reutiliza.
    private readonly Dictionary<int, (string Name, string? Path)> _pathCache = new();
    private readonly object _sync = new();
    private string _lastSummary = "";
    private bool _disposed;
    private DateTime _customExeWriteUtc;
    private HashSet<string> _customExecutables = new(StringComparer.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr handle, int informationClass, ref PowerThrottlingState information, uint informationSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? systemName, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle, bool disableAllPrivileges, ref TokenPrivileges newState,
        uint bufferLength, IntPtr previousState, IntPtr returnLength, out bool status);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LuidAndAttributes
    {
        public Luid Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public LuidAndAttributes Privilege;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSetInformationProcess(
        IntPtr handle, int informationClass, IntPtr information, uint informationLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr handle, int informationClass, IntPtr information, uint informationLength, out uint returnLength);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    /// <summary>
    /// Aplica el Turbo. <paramref name="enabled"/> false restaura todo lo que se haya tocado.
    /// </summary>
    public void Apply(bool enabled)
    {
        lock (_sync)
        {
            if (_disposed) return;

            if (!enabled)
            {
                RestoreAllLocked();
                return;
            }

            RefreshCustomExecutables();
            var targets = FindTargets(out var gameDetected);
            foreach (var id in _boosted.Keys.ToList())
            {
                // Una app en primer plano que pasa a ser juego (o al revés) parte de su valor original.
                if (!targets.Contains(id) || _boosted[id].IsGame != gameDetected) RestoreLocked(id);
            }
            foreach (var id in targets) BoostLocked(id, gameDetected);

            WriteStatus(targets, gameDetected);
        }
    }

    /// <summary>Devuelve el sistema al estado original: prioridades, E/S y EcoQoS.</summary>
    public void RestoreAll()
    {
        lock (_sync)
        {
            RestoreAllLocked();
        }
    }

    private void RestoreAllLocked()
    {
        foreach (var id in _boosted.Keys.ToList()) RestoreLocked(id);
        if (_lastSummary.Length > 0)
        {
            _lastSummary = "";
            EngineLog.Write("Turbo: se restauraron las prioridades originales.");
        }
        try
        {
            if (File.Exists(StatusPath)) File.Delete(StatusPath);
        }
        catch { }
    }

    /// <summary>
    /// Localiza los objetivos del Turbo: el juego en ejecución y, si no hay ninguno, el
    /// proceso que tiene la ventana en primer plano.
    /// </summary>
    private List<int> FindTargets(out bool gameDetected)
    {
        var targets = new List<int>();
        gameDetected = false;
        var seen = new HashSet<int>();

        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    seen.Add(process.Id);
                    if (!IsGame(process)) continue;
                    gameDetected = true;
                    targets.Add(process.Id);
                }
                catch { }
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
            foreach (var dead in _pathCache.Keys.Where(id => !seen.Contains(id)).ToList())
                _pathCache.Remove(dead);
        }

        if (gameDetected)
        {
            AddGameDescendants(targets);
            return targets;
        }

        var foreground = GetForegroundProcessId();
        if (foreground <= 4 || foreground == Environment.ProcessId) return targets;

        try
        {
            using var process = Process.GetProcessById((int)foreground);
            var name = process.ProcessName;
            if (IsOwnProcess(name)) return targets;
            if (ProcessProtection.IsCriticalProcessName(name)) return targets;
            // Los lanzadores y las capas superpuestas no deben adelantarse al juego.
            if (ProcessProtection.IsKnownNonGameProcess(name)) return targets;
            // El shell y las ventanas del sistema no se adelantan a nada.
            if (IsShellProcess(name)) return targets;
            targets.Add(process.Id);
        }
        catch { }

        return targets;
    }

    /// <summary>
    /// Añade los procesos hijos del juego (no solo el ejecutable principal) a los objetivos del
    /// Turbo. Se excluyen el sistema, el shell, los lanzadores y GearShift, igual que en el
    /// resto de la app, para no adelantar procesos que no pertenecen al juego.
    /// </summary>
    private void AddGameDescendants(List<int> targets)
    {
        var gamePids = new HashSet<int>(targets);
        var descendants = ProcessProtection.GetDescendantPids(gamePids);
        foreach (var pid in descendants)
        {
            if (targets.Contains(pid)) continue;
            if (ShouldBoostDescendant(pid)) targets.Add(pid);
        }
    }

    private static bool ShouldBoostDescendant(int pid)
    {
        if (pid <= 4 || pid == Environment.ProcessId) return false;
        string name;
        try
        {
            using var process = Process.GetProcessById(pid);
            name = process.ProcessName;
        }
        catch { return false; }

        if (IsOwnProcess(name)) return false;
        if (ProcessProtection.IsCriticalProcessName(name)) return false;
        if (ProcessProtection.IsKnownNonGameProcess(name)) return false;
        if (IsShellProcess(name)) return false;
        return true;
    }

    /// <summary>Procesos de la interfaz de Windows que no aportan nada al Primer plano.</summary>
    private static bool IsShellProcess(string name) =>
        name.Equals("explorer", StringComparison.OrdinalIgnoreCase)
        || name.Equals("dwm", StringComparison.OrdinalIgnoreCase)
        || name.Equals("shellexperiencehost", StringComparison.OrdinalIgnoreCase)
        || name.Equals("startmenuexperiencehost", StringComparison.OrdinalIgnoreCase)
        || name.Equals("searchhost", StringComparison.OrdinalIgnoreCase)
        || name.Equals("textinputhost", StringComparison.OrdinalIgnoreCase)
        || name.Equals("lockapp", StringComparison.OrdinalIgnoreCase)
        || name.Equals("applicationframehost", StringComparison.OrdinalIgnoreCase)
        || name.Equals("sihost", StringComparison.OrdinalIgnoreCase)
        || name.Equals("systemsettings", StringComparison.OrdinalIgnoreCase)
        || name.Equals("conhost", StringComparison.OrdinalIgnoreCase)
        || name.Equals("openconsole", StringComparison.OrdinalIgnoreCase)
        || name.Equals("rundll32", StringComparison.OrdinalIgnoreCase);

    private void RefreshCustomExecutables()
    {
        try
        {
            var path = Path.Combine(AppDataPaths.UserDirectory, "settings.json");
            if (!File.Exists(path)) return;
            var writeUtc = File.GetLastWriteTimeUtc(path);
            if (writeUtc == _customExeWriteUtc) return;
            _customExeWriteUtc = writeUtc;

            var settings = new SettingsService().Current;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in settings.CustomTurboExecutables)
            {
                var trimmed = item?.Trim() ?? "";
                if (trimmed.Length == 0) continue;
                if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    trimmed = trimmed[..^4];
                if (trimmed.Length > 0) set.Add(trimmed);
            }
            _customExecutables = set;
        }
        catch { }
    }

    private bool IsGame(Process process)
    {
        if (process.Id <= 4 || process.Id == Environment.ProcessId) return false;

        string name;
        try { name = process.ProcessName; }
        catch { return false; }

        if (IsOwnProcess(name)) return false;
        if (ProcessProtection.IsCriticalProcessName(name)) return false;

        string? path = null;
        var cached = _pathCache.TryGetValue(process.Id, out var entry)
            && string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase);
        if (cached)
        {
            path = entry.Path;
        }
        else
        {
            try { path = process.MainModule?.FileName; }
            catch { }
            _pathCache[process.Id] = (name, path);
        }

        return ProcessProtection.IsGameProcess(name, path, _customExecutables);
    }

    private static bool IsOwnProcess(string name) =>
        name.Contains("GearShift", StringComparison.OrdinalIgnoreCase);

    private void BoostLocked(int processId, bool isGame)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessSetInformation, false, processId);
        if (handle == IntPtr.Zero) return;

        try
        {
            Process? process = null;
            try { process = Process.GetProcessById(processId); }
            catch { }

            ProcessPriorityClass current = ProcessPriorityClass.Normal;
            var canReadPriority = false;
            if (process is not null)
            {
                try { current = process.PriorityClass; canReadPriority = true; }
                catch { }
            }

            if (!_boosted.TryGetValue(processId, out var state))
            {
                state = new BoostedProcess
                {
                    ProcessId = processId,
                    IsGame = isGame,
                    PriorityClass = current,
                    IoPriority = ReadIoPriority(handle)
                };
                try
                {
                    if (process is not null) state.StartTimeUtc = process.StartTime.ToUniversalTime();
                }
                catch { }

                _boosted[processId] = state;
            }

            // La prioridad de CPU solo se toca si el proceso no está ya por encima. El Modo
            // Turbo agresivo sube el juego a High: pasa por delante de casi todo el sistema. Una app
            // normal en primer plano se queda en AboveNormal para no ahogar el audio.
            if (canReadPriority && current < ProcessPriorityClass.High && process is not null)
            {
                try
                {
                    process.PriorityClass = isGame ? ProcessPriorityClass.High : ProcessPriorityClass.AboveNormal;
                    state.PriorityChanged = true;
                }
                catch { ReportOnce(processId, "no se pudo subir la prioridad de CPU"); }
            }

            // La prioridad de E/S se reafirma: otros procesos pueden subir la suya.
            if (WriteIoPriority(handle, IoPriorityHigh))
            {
                state.IoChanged = true;
            }
            else
            {
                ReportOnce(processId, "no se pudo subir la prioridad de E/S");
            }

            // EcoQoS: el juego deja de estar marcado como proceso de bajo consumo.
            var throttling = new PowerThrottlingState
            {
                Version = PowerThrottlingCurrentVersion,
                ControlMask = PowerThrottlingExecutionSpeed,
                StateMask = 0
            };
            if (!SetProcessInformation(handle, ProcessPowerThrottling, ref throttling,
                    (uint)Marshal.SizeOf<PowerThrottlingState>()))
                ReportOnce(processId, "no se pudo quitar la marca de bajo consumo");

            BoostMainThread(state);
        }
        catch { }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>Informa una vez por proceso para no llenar el registro en cada ciclo.</summary>
    private void ReportOnce(int processId, string message)
    {
        if (_reported.Add(processId)) EngineLog.Write("Turbo: " + message + ".");
    }

    /// <summary>
    /// Sube el hilo más importante del proceso (el de render o el principal) por encima del
    /// resto de hilos del juego. Los hilos que ya están por encima no se tocan.
    /// </summary>
    private void BoostMainThread(BoostedProcess state)
    {
        try
        {
            using var process = Process.GetProcessById(state.ProcessId);
            ProcessThread? best = null;
            var bestLevel = ThreadPriorityLevel.Lowest;

            foreach (ProcessThread thread in process.Threads)
            {
                try
                {
                    var level = thread.PriorityLevel;
                    if (best is null || level > bestLevel)
                    {
                        bestLevel = level;
                        best = thread;
                    }
                }
                catch { }
            }

            if (best is null) return;

            if (state.ThreadChanged && state.ThreadId != best.Id)
            {
                // El hilo guardado ya no es el más importante: se empieza de cero.
                state.ThreadChanged = false;
            }

            // Highest (no TimeCritical): el hilo de render pasa por delante del resto sin
            // llegar a una prioridad que puede ahogar el audio y las DPC de todo el sistema.
            if (bestLevel >= ThreadPriorityLevel.Highest)
            {
                // Ya está por encima de forma natural: no hay nada que restaurar.
                if (!state.ThreadChanged) return;
            }

            if (!state.ThreadChanged)
            {
                state.ThreadId = best.Id;
                state.ThreadPriority = bestLevel;
                try
                {
                    best.PriorityLevel = ThreadPriorityLevel.Highest;
                    state.ThreadChanged = true;
                }
                catch { }
            }
            else if (bestLevel < ThreadPriorityLevel.Highest)
            {
                // Se reafirma: el juego puede haber devuelto el hilo a Normal.
                try { best.PriorityLevel = ThreadPriorityLevel.Highest; }
                catch { }
            }
        }
        catch { }
    }

    private void RestoreLocked(int processId)
    {
        if (!_boosted.Remove(processId, out var state)) return;

        var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessSetInformation, false, processId);
        if (handle == IntPtr.Zero) return;

        try
        {
            // El PID puede haberse reutilizado: se comprueba la fecha de inicio.
            Process? process = null;
            try
            {
                process = Process.GetProcessById(processId);
                if (state.StartTimeUtc != default && process.StartTime.ToUniversalTime() != state.StartTimeUtc)
                    return;
            }
            catch { return; }

            if (process is not null && state.PriorityChanged)
            {
                try { process.PriorityClass = state.PriorityClass; }
                catch { }
            }
            if (state.IoChanged) WriteIoPriority(handle, state.IoPriority);
            // El control de energía vuelve al sistema.
            var throttling = new PowerThrottlingState
            {
                Version = PowerThrottlingCurrentVersion,
                ControlMask = 0,
                StateMask = 0
            };
            SetProcessInformation(handle, ProcessPowerThrottling, ref throttling,
                (uint)Marshal.SizeOf<PowerThrottlingState>());

            if (state.ThreadChanged && state.ThreadId > 0 && process is not null)
            {
                try
                {
                    foreach (ProcessThread thread in process.Threads)
                    {
                        try
                        {
                            if (thread.Id != state.ThreadId) continue;
                            thread.PriorityLevel = state.ThreadPriority;
                            break;
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static uint ReadIoPriority(IntPtr handle)
    {
        try
        {
            var infoClass = ResolveIoPriorityClass(handle);
            if (infoClass < 0) return IoPriorityNormal;

            var buffer = Marshal.AllocHGlobal(sizeof(uint));
            try
            {
                var status = NtQueryInformationProcess(handle, infoClass, buffer, sizeof(uint), out _);
                if (status != 0) return IoPriorityNormal;
                var value = Marshal.ReadInt32(buffer);
                return value is >= 0 and <= 4 ? (uint)value : IoPriorityNormal;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch { return IoPriorityNormal; }
    }

    private static bool WriteIoPriority(IntPtr handle, uint priority)
    {
        try
        {
            var infoClass = ResolveIoPriorityClass(handle);
            if (infoClass < 0) return false;

            EnsureIoPriorityPrivilege();

            var value = priority;
            var size = (uint)Marshal.SizeOf<uint>();
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                Marshal.StructureToPtr(value, buffer, false);
                return NtSetInformationProcess(handle, infoClass, buffer, size) == 0;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch { return false; }
    }

    /// <summary>
    /// La prioridad de E/S exige SeIncreaseBasePriorityPrivilege. El motor ya se ejecuta
    /// como administrador, así que basta con habilitar el privilegio en su propio token.
    /// </summary>
    private static bool EnsureIoPriorityPrivilege()
    {
        if (_ioPrivilegeChecked) return _ioPrivilegeEnabled;
        _ioPrivilegeChecked = true;

        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
                return false;

            try
            {
                if (!LookupPrivilegeValue(null, "SeIncreaseBasePriorityPrivilege", out var luid))
                    return false;

                var privileges = new TokenPrivileges
                {
                    PrivilegeCount = 1,
                    Privilege = new LuidAndAttributes { Luid = luid, Attributes = PrivilegeEnabled }
                };

                // previous refleja el estado ANTERIOR del privilegio: si estaba desactivado
                // devuelve 0 aunque la activación haya sido correcta. Lo que decide es que
                // la llamada funcione: a partir de ahí el privilegio queda activo en el token.
                if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero, out var previous))
                    return false;

                _ioPrivilegeEnabled = true;
                return true;
            }
            finally { CloseHandle(token); }
        }
        catch { return false; }
    }

    /// <summary>
    /// Localiza la clase de PROCESSINFOCLASS que controla la prioridad de E/S. Solo se
    /// acepta una clase que devuelve un valor de 0 a 4, acepta una escritura y devuelve
    /// el mismo valor al releerla. La comprobación escribe el valor leído, nunca otro,
    /// así que no toca campos ajenos.
    /// </summary>
    private static int ResolveIoPriorityClass(IntPtr handle)
    {
        if (_ioPriorityResolved) return _ioPriorityClass;
        _ioPriorityResolved = true;

        foreach (var candidate in IoPriorityCandidates)
        {
            try
            {
                var buffer = Marshal.AllocHGlobal(sizeof(uint));
                try
                {
                    var status = NtQueryInformationProcess(handle, candidate, buffer, sizeof(uint), out _);
                    if (status != 0) continue;

                    var original = Marshal.ReadInt32(buffer);
                    if (original is < 0 or > 4) continue;

                    var write = original;
                    Marshal.StructureToPtr(write, buffer, false);
                    if (NtSetInformationProcess(handle, candidate, buffer, sizeof(uint)) != 0) continue;

                    Marshal.WriteInt32(buffer, 0);
                    if (NtQueryInformationProcess(handle, candidate, buffer, sizeof(uint), out _) != 0) continue;
                    if (Marshal.ReadInt32(buffer) != original) continue;

                    _ioPriorityClass = candidate;
                    return candidate;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            catch { }
        }

        return -1;
    }

    private static uint GetForegroundProcessId()
    {
        try
        {
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(window, out var processId);
            return processId;
        }
        catch { return 0; }
    }

    /// <summary>
    /// Escribe el objetivo actual para que la interfaz lo muestre y deja una línea en el
    /// registro del motor cuando el objetivo cambia.
    /// </summary>
    private void WriteStatus(List<int> targets, bool gameDetected)
    {
        var names = new List<string>();
        foreach (var id in targets)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                names.Add(process.ProcessName);
            }
            catch { }
        }

        var priorityText = gameDetected ? "CPU High" : "CPU AboveNormal";
        var summary = targets.Count == 0
            ? "Turbo: sin objetivo."
            : "Turbo: " + (gameDetected ? "juego " : "primer plano ") + string.Join(", ", names)
              + " · " + priorityText + ", E/S alta, sin EcoQoS";

        if (summary == _lastSummary) return;
        _lastSummary = summary;
        EngineLog.Write(summary);

        try
        {
            var directory = Path.GetDirectoryName(StatusPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(StatusPath,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}|{(gameDetected ? "juego" : "primer plano")}|{string.Join(", ", names)}");
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            RestoreAllLocked();
        }
    }
}
