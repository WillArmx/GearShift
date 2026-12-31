using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using GearShift.Models;
using GearShift.Services;
using GearShift.Tweaks;
using L = GearShift.Services.LocalizationService;
using ThemeMode = GearShift.Services.ThemeMode;

namespace GearShift.ViewModels;

public sealed partial class MainViewModel
{
    public ProcessRow? SelectedProcess
    {
        get => _selectedProcess;
        set
        {
            _selectedProcess = value;
            RefreshSelectedProcessDetails();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedProcessName));
            NotifyRuleState();
        }
    }
    public string SelectedProcessDetails => L.Tr(_selectedProcessDetails);
    public string SelectedProcessName => SelectedProcess?.Name ?? L.Tr("Selecciona un proceso");

    private void RefreshSelectedProcessDetails()
    {
        _selectedProcessDetails = SelectedProcess is null
            ? "Selecciona un proceso para ver su ruta y detalles."
            : _processService.GetProcessDetails(SelectedProcess.Id);
        OnPropertyChanged(nameof(SelectedProcessDetails));
    }
    public string SelectedPriority
    {
        get => _selectedPriority;
        set
        {
            if (_selectedPriority == value) return;
            _selectedPriority = value;
            OnPropertyChanged();
            NotifyRuleState();
        }
    }
    public string ProcessFilter
    {
        get => _processFilter;
        set
        {
            _processFilter = value ?? "";
            OnPropertyChanged();
            RunOnUI(() => FilteredProcesses.Refresh());
            OnPropertyChanged(nameof(ProcessCountText));
        }
    }
    public bool ShowSystemProcesses
    {
        get => _showSystemProcesses;
        set
        {
            _showSystemProcesses = value;
            OnPropertyChanged();
            RunOnUI(() => FilteredProcesses.Refresh());
            OnPropertyChanged(nameof(ProcessCountText));
        }
    }
    public string ProcessCountText => L.Tr("{0} de {1}", Processes.Count(MatchesProcess), Processes.Count);


    private bool MatchesProcess(ProcessRow row)
    {
        if (!ShowSystemProcesses && row.IsSystem) return false;
        var query = ProcessFilter.Trim();
        return query.Length == 0 || row.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Actualiza la lista de procesos sin bloquear la UI ni perder selección ni desplazamiento.</summary>
    public async Task RefreshProcessesAsync()
    {
        if (_processRefreshRunning) return;
        _processRefreshRunning = true;
        try
        {
            var selectedId = SelectedProcess?.Id;
            var (rows, cpu) = await Task.Run(() =>
                (_processService.Snapshot(), _processService.SampleSystemCpuUsage()));

            _systemCpuPercent = cpu;
            OnPropertyChanged(nameof(SystemCpuText));
            MergeProcesses(rows);
            OnPropertyChanged(nameof(ProcessCountText));

            if (selectedId is not null)
                SelectedProcess = Processes.FirstOrDefault(p => p.Id == selectedId && MatchesProcess(p));
        }
        catch (Exception ex)
        {
            AppendLog(L.Tr("[PROCESOS] No se pudo actualizar la lista: {0}", ex.Message), LogLevel.Warning);
        }
        finally
        {
            _processRefreshRunning = false;
        }
    }

    private void MergeProcesses(List<ProcessRow> rows)
    {
        var incoming = rows.ToDictionary(row => row.Id);
        for (int i = Processes.Count - 1; i >= 0; i--)
        {
            if (!incoming.ContainsKey(Processes[i].Id)) Processes.RemoveAt(i);
        }

        var positions = new Dictionary<int, int>();
        for (int i = 0; i < Processes.Count; i++) positions[Processes[i].Id] = i;

        var ruleNames = new HashSet<string>(ProcessRules.Select(r => r.ProcessName), StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows.OrderByDescending(row => row.MemoryMb))
        {
            if (positions.TryGetValue(row.Id, out var index))
            {
                var target = Processes[index];
                target.CpuPercent = row.CpuPercent;
                target.MemoryMb = row.MemoryMb;
                target.Priority = row.Priority;
                target.IsSuspended = row.IsSuspended;
                target.HasRule = ruleNames.Contains(row.Name);
            }
            else
            {
                row.HasRule = ruleNames.Contains(row.Name);
                Processes.Add(row);
            }
        }
        FilteredProcesses.Refresh();
    }

    /// <summary>Versión síncrona, para llamadas puntuales desde acciones del usuario.</summary>
    public void RefreshProcesses()
    {
        var selectedId = SelectedProcess?.Id;
        var rows = _processService.Snapshot();
        MergeProcesses(rows);

        _systemCpuPercent = _processService.SampleSystemCpuUsage();
        OnPropertyChanged(nameof(SystemCpuText));
        OnPropertyChanged(nameof(ProcessCountText));

        if (selectedId is not null)
            SelectedProcess = Processes.FirstOrDefault(p => p.Id == selectedId && MatchesProcess(p));
        else
            SelectedProcess = null;
    }

    public void LoadCoresForSelected()
    {
        Cores.Clear();
        var mask = SelectedProcess?.AffinityMask ?? 0;
        var count = Math.Min(64, Environment.ProcessorCount);
        for (int i = 0; i < count; i++)
        {
            var core = new CoreOption { Index = i, IsSelected = (mask & (1L << i)) != 0 };
            core.PropertyChanged += Core_PropertyChanged;
            Cores.Add(core);
        }

        if (SelectedProcess is not null)
            SelectedPriority = SelectedProcess.Priority;
        NotifyRuleState();
    }

    private void Core_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CoreOption.IsSelected))
            NotifyRuleState();
    }

    public void ApplyPriority()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var ok = _processService.SetPriority(SelectedProcess.Id, SelectedPriority);
        AppendLog(L.Tr("[PRIORIDAD] {0} ({1}) -> {2}: {3}", SelectedProcess.Name, SelectedProcess.Id,
                L.PriorityLabel(SelectedPriority), ok ? "OK" : "ERROR"),
            ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? "Prioridad aplicada." : "No se pudo cambiar la prioridad.";
        RefreshProcesses();
    }

    public void ApplyAffinity()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        long mask = 0;
        foreach (var core in Cores.Where(c => c.IsSelected)) mask |= 1L << core.Index;
        if (mask == 0) { StatusText = "Selecciona al menos un núcleo."; return; }
        var ok = _processService.SetAffinity(SelectedProcess.Id, mask);
        AppendLog(L.Tr("[AFINIDAD] {0} ({1}) -> 0x{2:X}: {3}", SelectedProcess.Name, SelectedProcess.Id, mask,
                ok ? "OK" : "ERROR"),
            ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? "Afinidad aplicada." : "No se pudo cambiar la afinidad.";
        RefreshProcesses();
    }

    public void KillSelectedProcess()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var ok = _processService.KillProcess(SelectedProcess.Id);
        AppendLog(L.Tr("[FINALIZAR] {0} ({1}): {2}", SelectedProcess.Name, SelectedProcess.Id, ok ? "OK" : "ERROR"),
            ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? "Proceso finalizado." : "No se pudo finalizar el proceso.";
        RefreshProcesses();
    }

    public void SuspendSelectedProcess()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var ok = _processService.SuspendProcess(SelectedProcess.Id);
        AppendLog(L.Tr("[SUSPENDER] {0} ({1}): {2}", SelectedProcess.Name, SelectedProcess.Id, ok ? "OK" : "ERROR"),
            ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? "Proceso suspendido." : "No se puede suspender este proceso (protegido o del sistema).";
        RefreshProcesses();
    }

    public void ResumeSelectedProcess()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var ok = _processService.ResumeProcess(SelectedProcess.Id);
        AppendLog(L.Tr("[REANUDAR] {0} ({1}): {2}", SelectedProcess.Name, SelectedProcess.Id, ok ? "OK" : "ERROR"),
            ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? "Proceso reanudado." : "No se puede reanudar este proceso.";
        RefreshProcesses();
    }

    public void TrimSelectedWorkingSet()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var name = SelectedProcess.Name;
        var id = SelectedProcess.Id;
        var ok = _processService.TrimWorkingSet(id);
        AppendLog(L.Tr("[RAM PROCESO] {0} ({1}): {2}", name, id, ok ? "OK" : "ERROR"), ok ? LogLevel.Success : LogLevel.Error);
        StatusText = ok ? L.Tr("Working set de {0} vaciado.", name) : "No se pudo vaciar el working set del proceso.";
        RefreshProcesses();
        RefreshMemory();
    }

    public void OpenSelectedProcessLocation()
    {
        if (SelectedProcess is null) { StatusText = "Selecciona un proceso."; return; }
        var ok = _processService.OpenFileLocation(SelectedProcess.Id);
        StatusText = ok ? "Ubicación abierta en el Explorador." : "No se pudo abrir la ubicación del proceso.";
    }

    // ---------- Limpiador ----------

    public ObservableCollection<ProcessRule> ProcessRules { get; } = new();
    public bool HasProcessRules => ProcessRules.Count > 0;

    /// <summary>Hay una regla guardada para el proceso seleccionado.</summary>
    public bool SelectedProcessHasRule => SelectedProcess is { } process
        && ProcessRules.Any(r => string.Equals(r.ProcessName, process.Name, StringComparison.OrdinalIgnoreCase));

    public string SaveRuleButtonText => SelectedProcessHasRule
        ? L.Tr("Actualizar la regla de este proceso")
        : L.Tr("Guardar regla para este proceso");

    /// <summary>El botón solo se activa si la regla cambiaría algo y el proceso lo admite.</summary>
    public bool CanSaveProcessRule => SelectedProcess is { IsSystem: false }
        && Cores.Count > 0 && RuleChangesSomething();

    /// <summary>Resumen en vivo de lo que guardará el botón de regla.</summary>
    public string PendingRuleSummary
    {
        get
        {
            if (SelectedProcess is null) return "";
            if (SelectedProcess.IsSystem)
                return L.Tr("Los procesos del sistema y los críticos no admiten reglas.");
            if (Cores.Count == 0) return "";
            if (!RuleChangesSomething())
                return L.Tr("Esta regla no cambiaría nada: elige otra prioridad o marca menos núcleos.");
            var selectedCores = Cores.Count(c => c.IsSelected);
            var coresText = selectedCores == 0 || selectedCores == Cores.Count
                ? L.Tr("todos los núcleos")
                : selectedCores == 1 ? L.Tr("1 núcleo") : L.Tr("{0} núcleos", selectedCores);
            var priorityText = string.IsNullOrWhiteSpace(SelectedPriority)
                ? L.Tr("prioridad sin cambiar")
                : L.Tr("prioridad {0}", L.PriorityLabel(SelectedPriority));
            return L.Tr("Se guardará: {0} · {1}.", priorityText, coresText);
        }
    }

    /// <summary>Notifica todo lo que depende del proceso, la prioridad y los núcleos elegidos.</summary>
    private void NotifyRuleState()
    {
        OnPropertyChanged(nameof(SelectedProcessHasRule));
        OnPropertyChanged(nameof(SaveRuleButtonText));
        OnPropertyChanged(nameof(PendingRuleSummary));
        OnPropertyChanged(nameof(CanSaveProcessRule));
    }

    /// <summary>Máscara de los núcleos marcados; 0 significa todos.</summary>
    private long SelectedAffinityMask()
    {
        long mask = 0;
        foreach (var core in Cores.Where(c => c.IsSelected)) mask |= 1L << core.Index;
        var allCores = Environment.ProcessorCount >= 64 ? -1L : (1L << Environment.ProcessorCount) - 1;
        return mask == allCores ? 0 : mask;
    }

    private bool RuleChangesSomething()
    {
        if (SelectedProcess is not { } process) return false;
        var samePriority = string.Equals(process.Priority, SelectedPriority, StringComparison.OrdinalIgnoreCase);
        var mask = SelectedAffinityMask();
        var sameMask = mask == 0 || mask == process.AffinityMask;
        return !(samePriority && sameMask);
    }

    /// <summary>
    /// Guarda una regla para el proceso seleccionado con la prioridad elegida y los núcleos
    /// marcados. Se aplica ahora y cada vez que el programa se abra.
    /// </summary>
    public void SaveProcessRule()
    {
        if (SelectedProcess is not { } process) { StatusText = "Selecciona un proceso."; return; }
        if (process.IsSystem)
        {
            StatusText = "No se pueden crear reglas para procesos del sistema o críticos.";
            AppendLog(L.Tr("[REGLAS] {0}", StatusText), LogLevel.Warning);
            return;
        }

        var mask = SelectedAffinityMask();

        var rule = new ProcessRule
        {
            ProcessName = process.Name,
            Priority = SelectedPriority,
            AffinityMask = mask
        };

        // Una regla que no cambia nada solo añadiría ruido a la lista.
        var samePriority = string.Equals(process.Priority, rule.Priority, StringComparison.OrdinalIgnoreCase);
        var sameMask = mask == 0 || mask == process.AffinityMask;
        if (samePriority && sameMask)
        {
            StatusText = "Elige otra prioridad o marca menos núcleos: esta regla no cambiaría nada.";
            AppendLog(L.Tr("[REGLAS] {0}", StatusText), LogLevel.Warning);
            return;
        }

        var existing = ProcessRules.FirstOrDefault(r =>
            string.Equals(r.ProcessName, rule.ProcessName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) ProcessRules.Remove(existing);
        ProcessRules.Add(rule);
        PersistProcessRules();

        var ok = _processRules.ApplyTo(process.Id, rule, _processService);
        AppendLog(ok
                ? L.Tr("[REGLAS] {0}: {1}", rule.ProcessName, rule.DetailText)
                : L.Tr("[REGLAS] {0}: {1} (no se pudo aplicar ahora)", rule.ProcessName, rule.DetailText),
            ok ? LogLevel.Success : LogLevel.Warning);
        StatusText = ok
            ? L.Tr("Regla guardada: se aplicará cada vez que {0} se abra.", rule.ProcessName)
            : "Regla guardada, pero no se pudo aplicar a este proceso ahora.";
        RefreshProcesses();
    }

    public void RemoveProcessRule(ProcessRule rule)
    {
        if (!ProcessRules.Remove(rule)) return;
        PersistProcessRules();
        AppendLog(L.Tr("[REGLAS] {0}: regla eliminada. Los procesos ya abiertos conservan la prioridad que recibieron.",
            rule.ProcessName), LogLevel.Info);
        StatusText = L.Tr("Regla de {0} eliminada.", rule.ProcessName);
    }

    private void PersistProcessRules()
    {
        Settings.ProcessRules = ProcessRules.ToList();
        _settingsService.ScheduleSave();
        // El motor vuelve a revisar todas las reglas en el próximo ciclo.
        _processRules.Reset();
        SyncResidentServicesLoop();
        OnPropertyChanged(nameof(HasProcessRules));
        NotifyRuleState();
        var ruleNames = ProcessRules.Select(r => r.ProcessName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Processes)
            process.HasRule = ruleNames.Contains(process.Name);
    }

    // ---------- Perfiles de GPU ----------

}
