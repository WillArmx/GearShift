using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using GearShift.Services;

namespace GearShift.Models;

public enum RiskLevel
{
    Seguro,
    Moderado,
    Avanzado
}

public enum TweakCategory
{
    Privacidad,
    Rendimiento,
    Red,
    Gaming,
    Debloat,
    Sistema,
    Apariencia
}

public enum WindowsTarget
{
    Windows10And11,
    Windows11Only,
    Windows10Only
}

public sealed class Tweak : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isApplied;
    private bool _isStateVerified;
    private bool _hasRestoreData;
    private string _statusNote = "";
    private string _name = "";
    private string _description = "";
    private string? _notes;

    public required string Id { get; init; }
    public required string Name { get => _name; set { if (_name != value) { _name = value; OnPropertyChanged(); } } }
    public required string Description { get => _description; set { if (_description != value) { _description = value; OnPropertyChanged(); } } }
    public required TweakCategory Category { get; init; }
    public RiskLevel Risk { get; init; } = RiskLevel.Seguro;
    public WindowsTarget Target { get; init; } = WindowsTarget.Windows10And11;
    /// <summary>Build mínimo de Windows en el que el ajuste tiene efecto (0 = sin mínimo).</summary>
    public int MinBuild { get; init; }
    /// <summary>Build máximo en el que el ajuste sigue siendo válido (0 = sin máximo).</summary>
    public int MaxBuild { get; init; }

    /// <summary>true si este equipo, con su build, admite el ajuste.</summary>
    public bool MatchesBuild(int build) => (MinBuild == 0 || build >= MinBuild)
        && (MaxBuild == 0 || build <= MaxBuild);
    public bool Recommended { get; init; }
    public bool RequiresRestart { get; init; }
    public bool Reversible { get; init; } = true;
    /// <summary>Número mínimo de valores de Registro que debe contener el respaldo.</summary>
    public int RequiredRestoreEntries { get; init; }
    public string? Notes { get => _notes; set { if (_notes != value) { _notes = value; OnPropertyChanged(); } } }
    public bool IsWin32PriorityTweak => Id == "perf.win32_priority";

    // Runtime
    public bool IsSelected { get => _isSelected; set { _isSelected = value; OnPropertyChanged(); } }
    public bool IsApplied
    {
        get => _isApplied;
        set
        {
            if (_isApplied == value) return;
            _isApplied = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(CanRevert));
        }
    }
    /// <summary>Indica si el estado mostrado procede de una comprobación real y no de datos guardados.</summary>
    public bool IsStateVerified
    {
        get => _isStateVerified;
        set
        {
            if (_isStateVerified == value) return;
            _isStateVerified = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(CanRevert));
        }
    }
    /// <summary>Indica si existe un respaldo de restauración utilizable para este ajuste.</summary>
    public bool HasRestoreData
    {
        get => _hasRestoreData;
        set
        {
            if (_hasRestoreData == value) return;
            _hasRestoreData = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanRevert));
        }
    }
    /// <summary>
    /// Runtime: el equipo actual cumple la versión y la build del ajuste. Si no, el ajuste
    /// sigue en la lista solo cuando está aplicado o tiene respaldo, para poder revertirlo.
    /// </summary>
    public bool IsSupported { get; set; } = true;

    public bool CanApply => IsSupported && IsStateVerified && !IsApplied;
    public bool CanRevert => IsApplied && IsStateVerified && Reversible && HasRestoreData;
    public string StatusNote { get => LocalizationService.Tr(_statusNote); set { _statusNote = value; OnPropertyChanged(); } }
    public string CategoryText => LocalizationService.Tr(Category.ToString());
    public string RiskText => LocalizationService.Tr(Risk.ToString());

    /// <summary>Vuelve a evaluar los textos mostrados tras un cambio de idioma.</summary>
    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(StatusNote));
        OnPropertyChanged(nameof(CategoryText));
        OnPropertyChanged(nameof(RiskText));
    }

    public Func<TweakExecutionContext, TweakResult>? Apply { get; init; }
    public Func<TweakExecutionContext, TweakResult>? Revert { get; init; }
    /// <summary>Comprueba si hay un respaldo en un almacén específico del ajuste.</summary>
    public Func<bool>? HasCustomRestoreData { get; init; }
    /// <summary>Devuelve true si el ajuste está actualmente aplicado en el sistema, false si no, null si no se puede determinar.</summary>
    public Func<TweakExecutionContext, bool?>? Detect { get; init; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        var handler = PropertyChanged;
        if (handler is null) return;
        var args = new PropertyChangedEventArgs(name);
        // Se puede actualizar desde hilos de fondo (detección/aplicación): notificar en el hilo de UI.
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) handler(this, args);
        else d.BeginInvoke(new Action(() => handler(this, args)));
    }
}

public sealed class TweakExecutionContext
{
    public required Services.BackupService Backup { get; init; }
    public required Services.SystemInfoService SystemInfo { get; init; }
    /// <summary>Inventario AppX cacheado y compartido durante un ciclo de detección.</summary>
    public Services.AppxInventory? Appx { get; init; }
    public Action<string>? Log { get; init; }
}

public sealed record TweakResult(bool Success, string Message);
