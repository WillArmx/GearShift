using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using GearShift.Models;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed record GameSessionPolicy(
    bool CpuAffinityEnabled,
    string CpuPreset,
    bool TimerEnabled,
    double TimerMs,
    bool PowerPlanEnabled,
    string PowerPlanMode,
    bool NvDrsEnabled,
    int NvLowLatencyMode,
    int NvPowerMode,
    int NvFrameLimitFps,
    int ShaderCachePreset)
{
    public string NvSignature => $"{NvLowLatencyMode}|{NvPowerMode}|{NvFrameLimitFps}|{ShaderCachePreset}";
}

/// <summary>
/// Motor de sesiones de juego (opcional). Al detectar un juego aplica la afinidad CPU, el
/// temporizador de alta resolución, el plan de energía y un perfil NVIDIA DRS por juego, y
/// restaura todo al cerrarlo. Sin juegos activos no cambia nada del sistema.
/// </summary>
public sealed class GameSessionService : IDisposable
{
    public static readonly string StatusPath = Path.Combine(
        AppDataPaths.SharedDirectory, "game-session-status.txt");

    // Plan original (línea 1) y plan puesto por la sesión (línea 2): permite devolverlo aunque
    // el motor termine a la fuerza en mitad de una partida.
    private static readonly string PowerPlanStatePath = Path.Combine(
        AppDataPaths.SharedDirectory, "game-power-plan.txt");

    public const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    public const string UltimatePerformanceGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    public const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";

    private static readonly Regex GuidRegex = new(
        @"[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}",
        RegexOptions.Compiled);

    private sealed class ActiveSession
    {
        public int ProcessId;
        public DateTime StartUtc;
        public string ProcessName = "";
        public string ExecutablePath = "";
        public long OriginalAffinity;
        public long AppliedAffinityMask;
        public bool AffinityApplied;
        public bool NvDrsAttempted;
        public bool NvDrsApplied;
        public string NvDrsSignature = "";
        public GameSessionPolicy Policy = ResolvePolicy(new AppSettings(), null)!;
    }

    private sealed record ProcessSnapshot(int Pid, string Name, string? Path, DateTime StartUtc);

    private readonly object _sync = new();
    private readonly Dictionary<int, ActiveSession> _sessions = new();
    private readonly Dictionary<int, ProcessSnapshot> _processCache = new();
    private CpuTopologyInfo? _topology;
    private bool _timerHeld;
    private uint _timerHeldUnits;
    private bool _planChanged;
    private string? _previousPlanGuid;
    private IReadOnlyList<string>? _availableSchemes;
    private string _lastStatus = "";
    private bool _recoveredStaleDrs;
    private bool _recoveredStalePlan;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSetTimerResolution(uint desiredResolution, bool setResolution, out uint currentResolution);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public static GameProfile? FindMatchingProfile(AppSettings settings, string processName)
    {
        var executable = GameProfileValues.NormalizeExecutable(processName);
        return settings.GameProfiles.FirstOrDefault(profile =>
            string.Equals(profile.Executable, executable, StringComparison.OrdinalIgnoreCase));
    }

    public static GameSessionPolicy ResolvePolicy(AppSettings settings, GameProfile? profile)
    {
        if (profile is null || profile.UseAuto)
        {
            return new GameSessionPolicy(
                settings.GameEngineCpuAffinity,
                GameProfileValues.NormalizeCpuPreset(settings.GameEngineCpuPreset),
                settings.GameEngineTimer,
                GameProfileValues.NormalizeTimerMs(settings.GameEngineTimerMs),
                settings.GameEnginePowerPlan,
                GameProfileValues.NormalizePowerPlanMode(settings.GameEnginePowerPlanMode),
                settings.GameEngineNvDrs,
                1,
                1,
                0,
                GameProfileValues.NormalizeShaderCache(settings.GameEngineShaderCache));
        }

        return new GameSessionPolicy(
            profile.CpuAffinityEnabled,
            GameProfileValues.NormalizeCpuPreset(profile.CpuAffinityPreset),
            profile.TimerEnabled,
            GameProfileValues.NormalizeTimerMs(profile.TimerResolutionMs),
            profile.PowerPlanEnabled,
            GameProfileValues.NormalizePowerPlanMode(profile.PowerPlanMode),
            profile.NvDrsEnabled,
            Math.Clamp(profile.NvLowLatencyMode, 0, 2),
            Math.Clamp(profile.NvPowerMode, 0, 1),
            GameProfileValues.NormalizeFpsLimit(profile.NvFrameLimitFps),
            GameProfileValues.NormalizeShaderCache(profile.ShaderCachePreset));
    }

    public static long ResolveCpuMask(string preset, CpuTopologyInfo topo)
    {
        var normalized = GameProfileValues.NormalizeCpuPreset(preset);
        var autoMask = AutoCpuMask(topo);
        long mask = normalized switch
        {
            "PCores" => topo.IsHybrid && topo.PCoresMask != 0 ? topo.PCoresMask : autoMask,
            "Ccd0" => topo.IsDualCcd && topo.Ccd0Mask != 0 ? topo.Ccd0Mask : autoMask,
            "NoSmt" => topo.NoSmtMask != 0 ? topo.NoSmtMask : topo.AllMask,
            "All" => topo.AllMask,
            _ => autoMask
        };
        mask &= topo.AllMask;
        return mask != 0 ? mask : topo.AllMask;
    }

    private static long AutoCpuMask(CpuTopologyInfo topo)
    {
        if (topo.IsHybrid && topo.PCoresMask != 0) return topo.PCoresMask;
        if (topo.IsDualCcd && topo.Ccd0Mask != 0) return topo.Ccd0Mask;
        return topo.AllMask;
    }

    /// <summary>Elige el plan de energía disponible para el modo pedido.</summary>
    public static string? ChoosePowerScheme(string mode, IEnumerable<string> availableSchemes)
    {
        var available = new HashSet<string>(
            (availableSchemes ?? Array.Empty<string>()).Where(g => !string.IsNullOrWhiteSpace(g)),
            StringComparer.OrdinalIgnoreCase);
        var normalized = GameProfileValues.NormalizePowerPlanMode(mode);

        bool Has(string guid) => available.Count == 0 || available.Contains(guid);

        return normalized switch
        {
            "Balanced" => Has(BalancedGuid) ? BalancedGuid : null,
            "Ultimate" => Has(UltimatePerformanceGuid) ? UltimatePerformanceGuid
                : Has(HighPerformanceGuid) ? HighPerformanceGuid
                : Has(BalancedGuid) ? BalancedGuid : null,
            "High" => Has(HighPerformanceGuid) ? HighPerformanceGuid
                : Has(UltimatePerformanceGuid) ? UltimatePerformanceGuid
                : Has(BalancedGuid) ? BalancedGuid : null,
            _ => Has(HighPerformanceGuid) ? HighPerformanceGuid
                : Has(UltimatePerformanceGuid) ? UltimatePerformanceGuid
                : Has(BalancedGuid) ? BalancedGuid : null
        };
    }

    public void Apply(AppSettings settings)
    {
        lock (_sync)
        {
            if (_disposed) return;

            if (!_recoveredStalePlan)
            {
                _recoveredStalePlan = true;
                RecoverStalePowerPlan();
            }

            if (!settings.GameEngineEnabled)
            {
                EndAllLocked();
                return;
            }

            if (!_recoveredStaleDrs)
            {
                _recoveredStaleDrs = true;
                NvApiDrsService.RecoverStaleGameProfiles();
            }

            var topo = _topology ??= CpuTopologyService.Detect();
            var customSet = BuildCustomSet(settings);
            var snapshots = ScanProcesses();
            var targetIds = new HashSet<int>();

            foreach (var snap in snapshots)
            {
                if (snap.Pid <= 4 || snap.Pid == Environment.ProcessId) continue;
                if (snap.Name.Contains("GearShift", StringComparison.OrdinalIgnoreCase)) continue;
                if (ProcessProtection.IsCriticalProcessName(snap.Name)) continue;

                var profile = FindMatchingProfile(settings, snap.Name);
                if (profile is { Enabled: false }) continue;

                var isTarget = profile is { Enabled: true }
                    || (settings.GameEngineAutoDetect && ProcessProtection.IsGameProcess(snap.Name, snap.Path, customSet));
                if (!isTarget) continue;

                targetIds.Add(snap.Pid);
                var policy = ResolvePolicy(settings, profile);

                if (!_sessions.TryGetValue(snap.Pid, out var session)
                    || session.StartUtc != snap.StartUtc
                    || !string.Equals(session.ProcessName, snap.Name, StringComparison.OrdinalIgnoreCase))
                {
                    if (session is not null) EndSessionLocked(session, "reemplazado");
                    session = new ActiveSession
                    {
                        ProcessId = snap.Pid,
                        StartUtc = snap.StartUtc,
                        ProcessName = snap.Name,
                        ExecutablePath = snap.Path ?? ""
                    };
                    _sessions[snap.Pid] = session;
                    EngineLog.Write($"[JUEGO] Sesión iniciada para {snap.Name} (PID {snap.Pid}).");
                }

                session.Policy = policy;
                ApplySessionPolicyLocked(session, policy, topo);
            }

            foreach (var session in _sessions.Values.Where(s => !targetIds.Contains(s.ProcessId)).ToList())
                EndSessionLocked(session, "cerrado");

            var activePolicies = _sessions.Values.Select(s => s.Policy).ToList();
            var onAc = !settings.GameEngineOnlyOnAc || IsOnAcPower();
            ApplyTimerLocked(activePolicies, onAc);
            ApplyPowerPlanLocked(activePolicies, onAc);
            PublishStatus(activePolicies.Count == 0
                ? L.Tr("Motor de juego activo: esperando un juego.")
                : BuildStatusText(topo, onAc), force: false);
        }
    }

    public void EndAll()
    {
        lock (_sync)
        {
            if (_disposed) return;
            EndAllLocked();
        }
    }

    private void EndAllLocked()
    {
        foreach (var session in _sessions.Values.ToList())
            EndSessionLocked(session, "fin");
        ReleaseTimerLocked();
        ReleasePowerPlanLocked();
        if (_lastStatus.Length > 0 || File.Exists(StatusPath)) PublishStatus("", force: true);
    }

    private void EndSessionLocked(ActiveSession session, string reason)
    {
        if (session.AffinityApplied)
            RestoreAffinity(session);

        if (session.NvDrsApplied && !string.IsNullOrWhiteSpace(session.ExecutablePath))
        {
            var ok = NvApiDrsService.RemoveGameProfile(session.ExecutablePath, out var message);
            if (!ok) EngineLog.Write($"[JUEGO] NVIDIA DRS: {message}");
        }

        _sessions.Remove(session.ProcessId);
        if (reason != "fin")
            EngineLog.Write($"[JUEGO] Sesión terminada para {session.ProcessName} (PID {session.ProcessId}, {reason}).");
    }

    private void ApplySessionPolicyLocked(ActiveSession session, GameSessionPolicy policy, CpuTopologyInfo topo)
    {
        if (policy.CpuAffinityEnabled)
        {
            var mask = ResolveCpuMask(policy.CpuPreset, topo);
            if (mask > 0 && (!session.AffinityApplied || session.AppliedAffinityMask != mask))
            {
                if (session.AffinityApplied) RestoreAffinity(session);
                if (TryApplyAffinity(session.ProcessId, session.StartUtc, mask, out var original))
                {
                    session.OriginalAffinity = original;
                    session.AppliedAffinityMask = mask;
                    session.AffinityApplied = true;
                }
            }
        }
        else if (session.AffinityApplied)
        {
            RestoreAffinity(session);
        }

        if (policy.NvDrsEnabled && !string.IsNullOrWhiteSpace(session.ExecutablePath))
        {
            if (!session.NvDrsAttempted || session.NvDrsSignature != policy.NvSignature)
            {
                var drsSettings = new NvApiDrsService.NvDrsGameProfileSettings
                {
                    LowLatencyMode = policy.NvLowLatencyMode,
                    PowerMode = policy.NvPowerMode,
                    FrameRateLimitFps = policy.NvFrameLimitFps,
                    ShaderCachePreset = policy.ShaderCachePreset
                };
                var ok = NvApiDrsService.ApplyGameProfile(
                    session.ExecutablePath, session.ProcessName, drsSettings, out var message);
                session.NvDrsAttempted = true;
                session.NvDrsApplied = ok;
                session.NvDrsSignature = policy.NvSignature;
                if (!ok) EngineLog.Write($"[JUEGO] NVIDIA DRS ({session.ProcessName}): {message}");
            }
        }
        else if (session.NvDrsApplied)
        {
            if (!string.IsNullOrWhiteSpace(session.ExecutablePath))
                NvApiDrsService.RemoveGameProfile(session.ExecutablePath, out _);
            session.NvDrsApplied = false;
            session.NvDrsAttempted = false;
            session.NvDrsSignature = "";
        }
    }

    private static bool TryApplyAffinity(int pid, DateTime startUtc, long mask, out long originalMask)
    {
        originalMask = 0;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited) return false;
            if (startUtc != DateTime.MinValue && process.StartTime.ToUniversalTime() != startUtc) return false;
            var current = process.ProcessorAffinity.ToInt64();
            if (current == mask) return false;
            process.ProcessorAffinity = new IntPtr(mask);
            if (process.ProcessorAffinity.ToInt64() != mask) return false;
            originalMask = current;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void RestoreAffinity(ActiveSession session)
    {
        if (!session.AffinityApplied) return;
        try
        {
            using var process = Process.GetProcessById(session.ProcessId);
            if (process.HasExited) { session.AffinityApplied = false; return; }
            if (session.StartUtc != DateTime.MinValue && process.StartTime.ToUniversalTime() != session.StartUtc)
            {
                session.AffinityApplied = false;
                return;
            }
            process.ProcessorAffinity = new IntPtr(session.OriginalAffinity);
            session.AffinityApplied = false;
            session.AppliedAffinityMask = 0;
        }
        catch
        {
            session.AffinityApplied = false;
        }
    }

    private void ApplyTimerLocked(List<GameSessionPolicy> policies, bool onAc)
    {
        if (!onAc || policies.Count == 0)
        {
            ReleaseTimerLocked();
            return;
        }
        var enabled = policies.Where(p => p.TimerEnabled).ToList();
        if (enabled.Count == 0)
        {
            ReleaseTimerLocked();
            return;
        }
        var desiredMs = enabled.Min(p => GameProfileValues.NormalizeTimerMs(p.TimerMs));
        var units = (uint)Math.Round(desiredMs * 10000.0);
        units = Math.Clamp(units, 5000u, 20000u);
        if (_timerHeld && _timerHeldUnits == units) return;

        ReleaseTimerLocked();
        try
        {
            if (NtSetTimerResolution(units, true, out _) == 0)
            {
                _timerHeld = true;
                _timerHeldUnits = units;
            }
        }
        catch { }
    }

    private void ReleaseTimerLocked()
    {
        if (!_timerHeld) return;
        try { NtSetTimerResolution(_timerHeldUnits, false, out _); } catch { }
        _timerHeld = false;
        _timerHeldUnits = 0;
    }

    private void ApplyPowerPlanLocked(List<GameSessionPolicy> policies, bool onAc)
    {
        if (!onAc || policies.Count == 0)
        {
            ReleasePowerPlanLocked();
            return;
        }
        var enabled = policies.Where(p => p.PowerPlanEnabled).ToList();
        if (enabled.Count == 0)
        {
            ReleasePowerPlanLocked();
            return;
        }
        var mode = ChooseCombinedPowerMode(enabled.Select(p => p.PowerPlanMode));
        _availableSchemes ??= GetAvailablePowerSchemes();
        var target = ChoosePowerScheme(mode, _availableSchemes);
        if (target is null)
        {
            ReleasePowerPlanLocked();
            return;
        }

        var active = PowerSettingsService.GetActiveSchemeGuid();
        if (_planChanged && string.Equals(target, _previousPlanGuid, StringComparison.OrdinalIgnoreCase))
        {
            ReleasePowerPlanLocked();
            return;
        }
        if (string.Equals(active, target, StringComparison.OrdinalIgnoreCase))
            return;
        if (active is null) return;
        if (!_planChanged)
        {
            _previousPlanGuid = active;
        }
        // Sin poder guardar el plan original no se cambia: quedaría puesto tras un fallo.
        try
        {
            Directory.CreateDirectory(AppDataPaths.SharedDirectory);
            File.WriteAllLines(PowerPlanStatePath, new[] { _previousPlanGuid ?? active, target });
        }
        catch
        {
            if (!_planChanged) _previousPlanGuid = null;
            return;
        }
        var res = ShellRunner.Run("powercfg", $"/setactive {target}");
        if (res.ok)
        {
            _planChanged = true;
        }
        else if (!_planChanged)
        {
            _previousPlanGuid = null;
            DeletePowerPlanState();
        }
    }

    private void ReleasePowerPlanLocked()
    {
        if (!_planChanged) return;
        var previous = _previousPlanGuid;
        _planChanged = false;
        _previousPlanGuid = null;
        if (string.IsNullOrWhiteSpace(previous) || ShellRunner.Run("powercfg", $"/setactive {previous}").ok)
            DeletePowerPlanState();
    }

    /// <summary>
    /// Devuelve el plan original si una sesión anterior terminó sin restaurarlo. Si el usuario
    /// ya eligió otro plan desde entonces, se respeta.
    /// </summary>
    private static void RecoverStalePowerPlan()
    {
        try
        {
            if (!File.Exists(PowerPlanStatePath)) return;
            var lines = File.ReadAllLines(PowerPlanStatePath);
            if (lines.Length >= 2 && Guid.TryParse(lines[0], out var previous) && Guid.TryParse(lines[1], out var applied)
                && Guid.TryParse(PowerSettingsService.GetActiveSchemeGuid(), out var active) && active == applied)
            {
                if (!ShellRunner.Run("powercfg", $"/setactive {previous}").ok) return;
                EngineLog.Write("[JUEGO] Plan de energía original restaurado tras un cierre inesperado.");
            }
            DeletePowerPlanState();
        }
        catch { }
    }

    private static void DeletePowerPlanState()
    {
        try { File.Delete(PowerPlanStatePath); } catch { }
    }

    private static string ChooseCombinedPowerMode(IEnumerable<string> modes)
    {
        var normalized = modes.Select(GameProfileValues.NormalizePowerPlanMode).ToList();
        if (normalized.Any(m => m == "Ultimate")) return "Ultimate";
        if (normalized.Any(m => m == "High")) return "High";
        if (normalized.Any(m => m == "Balanced")) return "Balanced";
        return "Auto";
    }

    private static List<string> GetAvailablePowerSchemes()
    {
        var result = new List<string>();
        try
        {
            var res = ShellRunner.Run("powercfg", "/list");
            if (!res.ok || string.IsNullOrWhiteSpace(res.stdout)) return result;
            foreach (Match match in GuidRegex.Matches(res.stdout))
                result.Add(match.Value.ToLowerInvariant());
        }
        catch { }
        return result;
    }

    internal static bool IsOnAcPower()
    {
        try
        {
            if (!GetSystemPowerStatus(out var status)) return true;
            // 0 = batería, 1 = corriente alterna, 255 = desconocido (equipos de escritorio).
            return status.AcLineStatus != 0;
        }
        catch
        {
            return true;
        }
    }

    private static HashSet<string> BuildCustomSet(AppSettings settings)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in settings.CustomTurboExecutables)
        {
            var name = GameProfileValues.NormalizeExecutable(item);
            if (name.Length > 0) set.Add(name);
        }
        foreach (var profile in settings.GameProfiles.Where(p => p.Enabled))
        {
            if (profile.Executable.Length > 0) set.Add(profile.Executable);
        }
        return set;
    }

    private List<ProcessSnapshot> ScanProcesses()
    {
        var result = new List<ProcessSnapshot>();
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { return result; }

        var seen = new HashSet<int>();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    var pid = process.Id;
                    seen.Add(pid);
                    var name = process.ProcessName;
                    DateTime currentStartUtc = DateTime.MinValue;
                    try { currentStartUtc = process.StartTime.ToUniversalTime(); } catch { }
                    if (!_processCache.TryGetValue(pid, out var cached)
                        || !string.Equals(cached.Name, name, StringComparison.OrdinalIgnoreCase)
                        || (currentStartUtc != DateTime.MinValue && cached.StartUtc != DateTime.MinValue
                            && cached.StartUtc != currentStartUtc))
                    {
                        string? path = null;
                        try { path = process.MainModule?.FileName; } catch { }
                        cached = new ProcessSnapshot(pid, name, path, currentStartUtc);
                        _processCache[pid] = cached;
                    }
                    result.Add(cached);
                }
                catch { }
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
            foreach (var dead in _processCache.Keys.Where(pid => !seen.Contains(pid)).ToList())
                _processCache.Remove(dead);
        }
        return result;
    }

    private string BuildStatusText(CpuTopologyInfo topo, bool onAc)
    {
        var sessions = _sessions.Values.ToList();
        if (sessions.Count == 0) return L.Tr("Motor de juego activo: esperando un juego.");
        var names = string.Join(", ", sessions.Select(s => s.ProcessName).Distinct());
        var parts = new List<string>();
        if (sessions.Any(s => s.Policy.CpuAffinityEnabled && ResolveCpuMask(s.Policy.CpuPreset, topo) != topo.AllMask))
            parts.Add(L.Tr("afinidad CPU"));
        var timer = sessions.Where(s => s.Policy.TimerEnabled).Select(s => GameProfileValues.NormalizeTimerMs(s.Policy.TimerMs)).DefaultIfEmpty(0).Min();
        if (timer > 0 && onAc) parts.Add(L.Tr("temporizador {0:0.#} ms", timer));
        if (sessions.Any(s => s.Policy.PowerPlanEnabled) && onAc) parts.Add(L.Tr("plan de energía"));
        if (sessions.Any(s => s.NvDrsApplied)) parts.Add(L.Tr("perfil NVIDIA DRS"));
        if (!onAc) parts.Add(L.Tr("batería: temporizador y plan sin cambios"));
        return parts.Count == 0
            ? L.Tr("Sesión de juego: {0}.", names)
            : L.Tr("Sesión de juego: {0} · {1}.", names, string.Join(" · ", parts));
    }

    private void PublishStatus(string text, bool force)
    {
        if (!force && _lastStatus == text) return;
        _lastStatus = text;
        try
        {
            if (string.IsNullOrEmpty(text))
            {
                if (File.Exists(StatusPath)) File.Delete(StatusPath);
                return;
            }
            var dir = Path.GetDirectoryName(StatusPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = StatusPath + ".tmp";
            File.WriteAllText(tmp, text);
            if (File.Exists(StatusPath)) File.Replace(tmp, StatusPath, null, ignoreMetadataErrors: true);
            else File.Move(tmp, StatusPath);
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            EndAllLocked();
            _disposed = true;
        }
    }
}
