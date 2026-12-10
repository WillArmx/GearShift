using System.Collections.Generic;

namespace GearShift.Models;

/// <summary>
/// Regla permanente para un programa. El motor la aplica cada vez que el proceso aparece,
/// sin tocar nada cuando no hay reglas guardadas.
/// </summary>
public sealed class ProcessRule
{
    /// <summary>Nombre del proceso tal como lo informa Windows, sin extensión.</summary>
    public string ProcessName { get; set; } = "";

    /// <summary>Una regla desactivada se conserva en la lista pero no se aplica.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Prioridad de CPU que hay que fijar. Vacío significa no cambiarla.</summary>
    public string Priority { get; set; } = "";

    /// <summary>Máscara de núcleos permitidos. Cero significa todos los núcleos.</summary>
    public long AffinityMask { get; set; }

    /// <summary>Resumen corto para la lista de reglas.</summary>
    public string DetailText
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Priority)) parts.Add("Prioridad " + Priority);
            var cores = CountCores();
            if (cores > 0)
                parts.Add(cores == 1 ? "1 núcleo" : cores + " núcleos");
            return parts.Count == 0 ? "Sin cambios" : string.Join(" · ", parts);
        }
    }

    public int CountCores()
    {
        var count = 0;
        for (var i = 0; i < 64; i++)
            if ((AffinityMask & (1L << i)) != 0) count++;
        return count;
    }
}
