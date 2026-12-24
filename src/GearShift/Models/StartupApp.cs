using System.ComponentModel;
using System.Runtime.CompilerServices;
using GearShift.Services;

namespace GearShift.Models;

/// <summary>
/// Programa que arranca con Windows. El estado activo/desactivado es el que usa el
/// Explorador (StartupApproved), el mismo que muestra el Administrador de tareas.
/// </summary>
public sealed class StartupApp : INotifyPropertyChanged
{
    private bool _isEnabled;
    private bool _isRunning;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Command { get; init; }

    /// <summary>Origen legible: usuario, equipo o carpeta de inicio.</summary>
    public required string Source { get; init; }
    public string SourceText => LocalizationService.Tr(Source);

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;
            _isEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateText));
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (_isRunning == value) return;
            _isRunning = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Memoria del proceso ahora mismo. Solo sirve para estimar el impacto.</summary>
    public long MemoryMb { get; init; }

    /// <summary>Impacto estimado con la memoria medida: Alto, Medio, Bajo o Sin datos.</summary>
    public string ImpactText
    {
        get
        {
            if (MemoryMb <= 0) return LocalizationService.Tr("Sin datos");
            if (MemoryMb >= 250) return LocalizationService.Tr("Alto · {0} MB", MemoryMb.ToString("N0"));
            if (MemoryMb >= 80) return LocalizationService.Tr("Medio · {0} MB", MemoryMb.ToString("N0"));
            return LocalizationService.Tr("Bajo · {0} MB", MemoryMb.ToString("N0"));
        }
    }

    public string StateText => IsEnabled ? LocalizationService.Tr("Activo") : LocalizationService.Tr("Desactivado");

    /// <summary>Vuelve a evaluar los textos mostrados tras un cambio de idioma.</summary>
    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(SourceText));
        OnPropertyChanged(nameof(ImpactText));
        OnPropertyChanged(nameof(StateText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
