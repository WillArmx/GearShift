using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GearShift.Models;

/// <summary>
/// Programa que arranca con Windows. El estado activo/desactivado es el que usa el
/// Explorador (StartupApproved), el mismo que muestra el Administrador de tareas.
/// </summary>
public sealed class StartupApp : INotifyPropertyChanged
{
    private bool _isEnabled;
    private bool _isRunning;
    private string _impactText = "Sin datos";

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Command { get; init; }

    /// <summary>Origen legible: usuario, equipo o carpeta de inicio.</summary>
    public required string Source { get; init; }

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
        get => _impactText;
        set
        {
            if (_impactText == value) return;
            _impactText = value;
            OnPropertyChanged();
        }
    }

    public string StateText => IsEnabled ? "Activo" : "Desactivado";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
