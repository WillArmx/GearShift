using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GearShift.Models;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

/// <summary>
/// Aplica las reglas permanentes de prioridad y afinidad. Cada proceso se ajusta una sola
/// vez: si el usuario cambia la prioridad a mano, GearShift no la vuelve a pisar hasta que
/// el programa se abra de nuevo.
/// </summary>
public sealed class ProcessRulesService
{
    private readonly HashSet<int> _applied = new();
    private readonly object _gate = new();

    /// <summary>
    /// Ajusta los procesos que coinciden con alguna regla activa. Devuelve cuántos se
    /// ajustaron en esta llamada.
    /// </summary>
    public int Apply(AppSettings settings, ProcessManagerService processes, Action<string>? log = null)
    {
        var rules = settings.ProcessRules
            .Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.ProcessName))
            .ToList();
        if (rules.Count == 0)
        {
            Reset();
            return 0;
        }

        var appliedNow = 0;
        var alive = new HashSet<int>();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                alive.Add(process.Id);
                var name = process.ProcessName;
                var rule = rules.FirstOrDefault(r =>
                    string.Equals(r.ProcessName, name, StringComparison.OrdinalIgnoreCase));
                if (rule is null) continue;
                if (ProcessProtection.IsProtectedFromManagement(name)) continue;
                if (string.IsNullOrWhiteSpace(rule.Priority) && rule.AffinityMask <= 0) continue;

                lock (_gate)
                {
                    if (_applied.Contains(process.Id)) continue;
                }

                var ok = ApplyTo(process.Id, rule, processes);
                appliedNow++;
                if (!ok)
                    log?.Invoke(L.Tr("[REGLAS] {0} ({1}): la regla no se pudo aplicar. El proceso puede requerir permisos elevados.", name, process.Id));
            }
            catch { }
            finally { process.Dispose(); }
        }

        lock (_gate)
        {
            _applied.RemoveWhere(id => !alive.Contains(id));
        }

        return appliedNow;
    }

    /// <summary>Aplica una regla a un proceso concreto y la marca como atendida.</summary>
    public bool ApplyTo(int pid, ProcessRule rule, ProcessManagerService processes)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (ProcessProtection.IsProtectedFromManagement(process.ProcessName)) return false;
        }
        catch { return false; }

        var ok = true;
        if (!string.IsNullOrWhiteSpace(rule.Priority))
            ok &= processes.SetPriority(pid, rule.Priority);
        if (rule.AffinityMask > 0)
            ok &= rule.UseSoftCpuSet
                ? CpuTopologyService.ApplyMask(pid, rule.AffinityMask, softCpuSet: true)
                : processes.SetAffinity(pid, rule.AffinityMask);

        lock (_gate) { _applied.Add(pid); }
        return ok;
    }

    /// <summary>Olvida los procesos atendidos; una regla nueva o editada vuelve a aplicarse.</summary>
    public void Reset()
    {
        lock (_gate) { _applied.Clear(); }
    }
}
