using System;
using System.ComponentModel;
using GearShift.Services;

namespace GearShift.Models;

public enum ProfileKind
{
    Basico,
    Portatil,
    Gaming,
    Avanzado
}

public enum DebloatProfileKind
{
    Minimo,
    Moderado,
    Todo
}

/// <summary>
/// Perfil de selección de optimización. Solo prepara la selección; no aplica cambios.
/// </summary>
public sealed class ProfileDefinition : INotifyPropertyChanged
{
    private readonly string _nameSource;
    private readonly string _descriptionSource;

    public ProfileKind Kind { get; }
    public Func<Tweak, SystemSnapshot, bool> Includes { get; }
    public string Name => LocalizationService.Tr(_nameSource);
    public string Description => LocalizationService.Tr(_descriptionSource);

    public ProfileDefinition(ProfileKind kind, string name, string description,
        Func<Tweak, SystemSnapshot, bool> includes)
    {
        Kind = kind;
        _nameSource = name;
        _descriptionSource = description;
        Includes = includes;
        LocalizationService.LanguageChanged += (_, _) =>
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Description)));
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// Perfil de selección Debloat. Solo prepara paquetes; nunca desinstala por sí mismo.
/// </summary>
public sealed class DebloatProfileDefinition : INotifyPropertyChanged
{
    private readonly string _nameSource;
    private readonly string _descriptionSource;

    public DebloatProfileKind Kind { get; }
    public Func<Tweak, bool> Includes { get; }
    public string Name => LocalizationService.Tr(_nameSource);
    public string Description => LocalizationService.Tr(_descriptionSource);

    public DebloatProfileDefinition(DebloatProfileKind kind, string name, string description,
        Func<Tweak, bool> includes)
    {
        Kind = kind;
        _nameSource = name;
        _descriptionSource = description;
        Includes = includes;
        LocalizationService.LanguageChanged += (_, _) =>
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Description)));
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
