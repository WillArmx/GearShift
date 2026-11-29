using System;
using System.Collections.Generic;
using System.Linq;
using GearShift.Models;

namespace GearShift.Services;

/// <summary>
/// Cálculos compartidos por la interfaz y el motor para la curva tensión/frecuencia.
/// La GPU expone decenas de escalones; el usuario edita solo unos pocos puntos de control
/// y el resto se interpola en línea recta. Tener una única implementación evita que la
/// vista previa y la escritura real usen valores distintos.
/// </summary>
public static class GpuVfCurveMath
{
    public const int MinVoltageMv = 400;
    public const int MaxVoltageMv = 1300;
    public const int MinFrequencyMhz = 400;
    public const int MaxFrequencyMhz = 2100;
    public const int MaxControlPoints = 8;
    public const int MinimumVoltageGapMv = 5;

    // Curva de referencia de fábrica usada cuando NVAPI aún no ha entregado la tabla real.
    // En cuanto la GPU responde se usa su curva base, no esta aproximación.
    private static readonly int[] FactoryVoltages =
    {
        400, 450, 500, 550, 600, 650, 700, 750, 800, 850,
        900, 950, 1000, 1050, 1100, 1150, 1200, 1250, 1300
    };

    private static readonly int[] FactoryFrequencies =
    {
        400, 450, 530, 620, 730, 840, 960, 1080, 1210, 1350,
        1490, 1600, 1700, 1780, 1840, 1890, 1930, 1965, 1965
    };

    public static IReadOnlyList<GpuVfControlPoint> FactoryCurve { get; } =
        FactoryVoltages.Select((voltage, i) => new GpuVfControlPoint(voltage, FactoryFrequencies[i])).ToList();

    /// <summary>Frecuencia aproximada de la curva de fábrica para un voltaje dado.</summary>
    public static int FrequencyAtFactoryVoltage(int voltageMv)
        => InterpolateVoltageCurve(
            FactoryVoltages.Select((v, i) => (v, FactoryFrequencies[i])).ToList(),
            voltageMv);

    /// <summary>Interpola la frecuencia de una lista de puntos de control ordenados por voltaje.</summary>
    public static int Interpolate(IEnumerable<GpuVfControlPoint> points, int voltageMv)
    {
        var ordered = Sanitize(points);
        if (ordered.Count == 0) return FrequencyAtFactoryVoltage(voltageMv);
        return InterpolateVoltageCurve(
            ordered.Select(p => (p.VoltageMv, p.FrequencyMhz)).ToList(),
            voltageMv);
    }

    /// <summary>Interpola la curva base real leída de NVAPI (frecuencia de fábrica por voltaje).</summary>
    public static int FrequencyAtGpuCurve(IEnumerable<GpuVfPoint> curve, int voltageMv)
    {
        var ordered = curve
            .Where(p => p.VoltageMv > 0 && p.BaseFrequencyMhz > 0)
            .OrderBy(p => p.VoltageMv)
            .Select(p => (p.VoltageMv, p.BaseFrequencyMhz))
            .ToList();
        return ordered.Count == 0
            ? FrequencyAtFactoryVoltage(voltageMv)
            : InterpolateVoltageCurve(ordered, voltageMv);
    }

    private static int InterpolateVoltageCurve(
        IReadOnlyList<(int VoltageMv, int FrequencyMhz)> points,
        int voltageMv)
    {
        if (points.Count == 0) return MinFrequencyMhz;
        if (voltageMv <= points[0].VoltageMv) return points[0].FrequencyMhz;
        if (voltageMv >= points[^1].VoltageMv) return points[^1].FrequencyMhz;

        for (var i = 0; i < points.Count - 1; i++)
        {
            var a = points[i];
            var b = points[i + 1];
            if (voltageMv > b.VoltageMv) continue;
            var span = b.VoltageMv - a.VoltageMv;
            if (span <= 0) return b.FrequencyMhz;
            var ratio = (double)(voltageMv - a.VoltageMv) / span;
            return (int)Math.Round(a.FrequencyMhz + ratio * (b.FrequencyMhz - a.FrequencyMhz));
        }

        return points[^1].FrequencyMhz;
    }

    /// <summary>
    /// Construye las frecuencias objetivo para cada escalón real de la GPU. El desplazamiento
    /// global se ignora cuando el usuario editó la gráfica a mano (igual que en la interfaz).
    /// </summary>
    public static Dictionary<int, int> BuildTargets(
        IEnumerable<GpuVfPoint> curve,
        IReadOnlyList<GpuVfControlPoint> controlPoints,
        int frequencyOffsetMhz,
        bool manualEdited)
    {
        var targets = new Dictionary<int, int>();
        if (controlPoints.Count == 0) return targets;

        var ordered = Sanitize(controlPoints)
            .Select(p => (p.VoltageMv, p.FrequencyMhz))
            .ToList();
        if (ordered.Count == 0) return targets;
        var offset = manualEdited ? 0 : frequencyOffsetMhz;

        foreach (var point in curve)
        {
            if (point.VoltageMv <= 0) continue;
            var frequency = InterpolateVoltageCurve(ordered, point.VoltageMv) + offset;
            targets[point.Index] = Math.Clamp(frequency, MinFrequencyMhz, MaxFrequencyMhz);
        }
        return targets;
    }

    /// <summary>
    /// Cuatro puntos derivados de la curva base real (o de la referencia si aún no se leyó).
    /// Así la curva manual coincide con la de fábrica al activar el modo manual.
    /// </summary>
    public static List<GpuVfControlPoint> CreateDefaultPoints(IEnumerable<GpuVfPoint>? curve)
    {
        var baseCurve = curve?
            .Where(p => p.VoltageMv > 0 && p.BaseFrequencyMhz > 0)
            .OrderBy(p => p.VoltageMv)
            .ToList() ?? new List<GpuVfPoint>();

        if (baseCurve.Count >= 2)
        {
            var indexes = new[]
            {
                0,
                baseCurve.Count / 3,
                baseCurve.Count * 2 / 3,
                baseCurve.Count - 1
            }.Distinct().ToArray();

            return indexes
                .Select(i => new GpuVfControlPoint(
                    Math.Clamp(baseCurve[i].VoltageMv, MinVoltageMv, MaxVoltageMv),
                    Math.Clamp(baseCurve[i].BaseFrequencyMhz, MinFrequencyMhz, MaxFrequencyMhz)))
                .ToList();
        }

        var voltages = new[] { 450, 700, 950, 1200 };
        return voltages
            .Select(v => new GpuVfControlPoint(v, FrequencyAtFactoryVoltage(v)))
            .ToList();
    }

    /// <summary>
    /// Ordena, limita y elimina puntos inválidos o solapados. Se aplica al guardar y al
    /// reconstruir desde JSON, nunca mientras el usuario escribe para no borrar su edición.
    /// </summary>
    public static List<GpuVfControlPoint> Normalize(
        IEnumerable<GpuVfControlPoint>? points,
        int maxPoints = MaxControlPoints)
    {
        var result = new List<GpuVfControlPoint>();
        if (points is null) return result;

        foreach (var point in points
            .Where(p => p is not null)
            .OrderBy(p => p.VoltageMv)
            .ThenByDescending(p => p.FrequencyMhz))
        {
            var voltage = Math.Clamp(point.VoltageMv, MinVoltageMv, MaxVoltageMv);
            var frequency = Math.Clamp(point.FrequencyMhz, MinFrequencyMhz, MaxFrequencyMhz);
            if (result.Count > 0)
            {
                var previous = result[^1];
                if (voltage - previous.VoltageMv < MinimumVoltageGapMv)
                {
                    // Dos puntos en el mismo voltaje no definen una pendiente. Se conserva el
                    // más alto para que el resultado sea determinista.
                    if (frequency > previous.FrequencyMhz)
                    {
                        previous.FrequencyMhz = frequency;
                        previous.VoltageMv = voltage;
                    }
                    continue;
                }
            }

            result.Add(new GpuVfControlPoint(voltage, frequency));
            if (result.Count >= Math.Max(2, maxPoints)) break;
        }

        return result;
    }

    private static List<GpuVfControlPoint> Sanitize(IEnumerable<GpuVfControlPoint> points)
        => Normalize(points, MaxControlPoints);
}
