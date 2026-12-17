using System.ComponentModel;
using System.Runtime.CompilerServices;
using GearShift.Services;

namespace GearShift.Models;

public sealed class ProcessRow : INotifyPropertyChanged
{
    private double _cpuPercent;
    private double _memoryMb;
    private string _priority = "Normal";
    private bool _isSuspended;
    private bool _hasRule;

    public int Id { get; init; }
    public string Name { get; init; } = "";
    public long AffinityMask { get; init; }
    public bool IsSystem { get; init; }

    public double CpuPercent { get => _cpuPercent; set { _cpuPercent = value; OnPropertyChanged(); } }
    public double MemoryMb { get => _memoryMb; set { _memoryMb = value; OnPropertyChanged(); } }
    public string Priority { get => _priority; set { _priority = value; OnPropertyChanged(); } }
    public bool IsSuspended
    {
        get => _isSuspended;
        set
        {
            if (_isSuspended == value) return;
            _isSuspended = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateText));
        }
    }
    public string StateText => IsSuspended ? LocalizationService.Tr("Suspendido") : LocalizationService.Tr("Activo");

    /// <summary>Vuelve a evaluar los textos mostrados tras un cambio de idioma.</summary>
    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(Priority));
    }

    /// <summary>Indica si hay una regla permanente guardada para este nombre de proceso.</summary>
    public bool HasRule
    {
        get => _hasRule;
        set
        {
            if (_hasRule == value) return;
            _hasRule = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class CoreOption : INotifyPropertyChanged
{
    private bool _isSelected;
    public int Index { get; init; }
    public string Label => $"CPU {Index}";
    public bool IsSelected { get => _isSelected; set { _isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
