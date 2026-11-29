using System;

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
public sealed record ProfileDefinition(
    ProfileKind Kind,
    string Name,
    string Description,
    Func<Tweak, SystemSnapshot, bool> Includes);

/// <summary>
/// Perfil de selección Debloat. Solo prepara paquetes; nunca desinstala por sí mismo.
/// </summary>
public sealed record DebloatProfileDefinition(
    DebloatProfileKind Kind,
    string Name,
    string Description,
    Func<Tweak, bool> Includes);
