using System;
using System.Collections.Generic;
using System.Linq;
using GearShift.Models;

namespace GearShift.Services;

/// <summary>
/// Cálculos compartidos por la interfaz y el motor para la curva tensión/frecuencia.
/// Los controles usan voltajes reales detectados por NVAPI y modifican únicamente la
/// frecuencia correspondiente a cada voltaje. El resto de escalones conserva la curva de fábrica
/// y recibe de forma continua la diferencia introducida por los puntos de control.
/// </summary>
public static class GpuVfCurveMath
{
    public const int DefaultMinVoltageMv = 400;
    public const int DefaultMaxVoltageMv = 1300;
    public const int AbsoluteMinVoltageMv = 0;
    public const int AbsoluteMaxVoltageMv = 2000;
    public const int AbsoluteMinFrequencyMhz = 100;
    public const int AbsoluteMaxFrequencyMhz = 6000;
    public const int MaxControlPoints = 64;
    public const int DefaultControlPointCount = 4;
    public const int MinimumVoltageGapMv = 1;

    /// <summary>
    /// Conserva el voltaje exacto elegido por el usuario. Los escalones de cada GPU no
    /// siempre coinciden con 25 mV; solo cero desactiva el límite.
    /// </summary>
    public static int NormalizeMaxVoltage(int voltageMv)
        => voltageMv <= 0
            ? 0
            : Math.Clamp(voltageMv, AbsoluteMinVoltageMv + 1, AbsoluteMaxVoltageMv);

    /// <summary>Primer voltaje editable de la rejilla fija (estilo Afterburner).</summary>
    public const int GridStartVoltageMv = 450;
    /// <summary>Separación fija entre puntos de control de la curva V/F.</summary>
    public const int GridStepMv = 25;

    // Curva de referencia de fábrica usada únicamente cuando NVAPI aún no ha entregado
    // una tabla real. En cuanto la GPU responde se usa su curva detectada.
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
        FactoryVoltages.Select((voltage, i) =>
            new GpuVfControlPoint(voltage, FactoryFrequencies[i], FactoryFrequencies[i])).ToList();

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
        var ordered = ValidCurve(curve)
            .Select(p => (p.VoltageMv, p.BaseFrequencyMhz))
            .ToList();
        return ordered.Count == 0
            ? FrequencyAtFactoryVoltage(voltageMv)
            : InterpolateVoltageCurve(ordered, voltageMv);
    }

    /// <summary>
    /// Paso de frecuencias de la curva (MHz). El controlador solo admite frecuencias que
    /// encajan en la rejilla de la curva detectada (por ejemplo, múltiplos de 15 MHz).
    /// </summary>
    public static int GetFrequencyStepMhz(IEnumerable<GpuVfPoint>? curve)
    {
        var frequencies = ValidCurve(curve)
            .Select(p => p.BaseFrequencyMhz)
            .Where(f => f > 0)
            .ToList();
        if (frequencies.Count < 2) return 0;

        var differences = new List<int>();
        for (var i = 1; i < frequencies.Count; i++)
        {
            var difference = frequencies[i] - frequencies[i - 1];
            if (difference > 0) differences.Add(difference);
        }
        if (differences.Count == 0) return 0;

        // Los escalones muy pequeños suelen ser ruido de una curva ya modificada: se
        // ignoran para no arrastrar una rejilla equivocada.
        var relevant = differences.Where(d => d >= 10).ToList();
        if (relevant.Count == 0) relevant = differences;

        var step = relevant[0];
        for (var i = 1; i < relevant.Count && step > 0; i++)
            step = GreatestCommonDivisor(step, relevant[i]);
        return step > 0 ? step : differences.Min();
    }

    /// <summary>Ajusta una frecuencia a la rejilla admitida por el controlador.</summary>
    public static int SnapToFrequencyStep(int frequencyMhz, int stepMhz)
    {
        if (stepMhz <= 1) return frequencyMhz;
        return (int)Math.Round(frequencyMhz / (double)stepMhz) * stepMhz;
    }

    /// <summary>
    /// Ajusta el desplazamiento de un punto respecto a su curva de fábrica a la rejilla
    /// que admite el controlador (por ejemplo, múltiplos de 15 MHz).
    /// </summary>
    public static int SnapDeltaToStep(int frequencyMhz, int baseFrequencyMhz, int stepMhz)
    {
        if (stepMhz <= 1) return frequencyMhz;
        var delta = SnapToFrequencyStep(frequencyMhz - baseFrequencyMhz, stepMhz);
        return baseFrequencyMhz + delta;
    }

    private static int GreatestCommonDivisor(int a, int b)
    {
        while (b != 0)
        {
            var t = b;
            b = a % b;
            a = t;
        }
        return Math.Abs(a);
    }

    /// <summary>
    /// Límites editables derivados de la GPU detectada. Se reservan margins para un
    /// desplazamiento global y una corrección manual sin usar un techo fijo de 2.1 GHz.
    /// </summary>
    public static (int MinFrequencyMhz, int MaxFrequencyMhz) GetFrequencyLimits(
        IEnumerable<GpuVfPoint>? curve)
    {
        var frequencies = ValidCurve(curve).Select(p => p.BaseFrequencyMhz).ToList();
        if (frequencies.Count == 0) return (DefaultMinVoltageMv, 3000);

        var minBase = frequencies.Min();
        var maxBase = frequencies.Max();
        var min = Math.Max(AbsoluteMinFrequencyMhz, FloorToStep(minBase - 300, 50));
        var max = Math.Min(AbsoluteMaxFrequencyMhz, CeilToStep(maxBase + 800, 50));
        if (max <= min) max = Math.Min(AbsoluteMaxFrequencyMhz, min + 500);
        return (min, max);
    }

    /// <summary>
    /// Crea los puntos de control sobre una rejilla fija de 25 mV (desde 450 mV por defecto)
    /// usando el voltaje real más cercano de la GPU para cada marca. Así el usuario tiene
    /// un punto intuitivo cada 25 mV, como en MSI Afterburner, sin perder resolución real.
    /// </summary>
    public static List<GpuVfControlPoint> CreateGridPoints(
        IEnumerable<GpuVfPoint>? curve,
        int startVoltageMv = GridStartVoltageMv,
        int stepMv = GridStepMv)
    {
        var step = Math.Max(10, stepMv);
        var start = Math.Max(AbsoluteMinVoltageMv, startVoltageMv);
        var supported = SupportedCurvePoints(curve);
        if (supported.Count < 2)
        {
            var factory = FactoryCurve
                .Where(p => p.VoltageMv >= start && (p.VoltageMv - start) % step == 0)
                .Select(p => new GpuVfControlPoint(p.VoltageMv, p.FrequencyMhz, p.FrequencyMhz))
                .ToList();
            return factory.Count >= 2 ? factory : CreateDefaultPoints(curve, DefaultControlPointCount);
        }

        var voltages = supported.Select(p => p.VoltageMv).Distinct().OrderBy(v => v).ToList();
        var minVoltage = voltages[0];
        var maxVoltage = voltages[^1];
        var gridStart = Math.Max(start, CeilToStep(minVoltage, step));
        if (gridStart > maxVoltage) gridStart = maxVoltage;

        var selected = new List<int>();
        var used = new HashSet<int>();
        for (var target = gridStart; target <= maxVoltage; target += step)
        {
            var nearest = FindNearestUnusedVoltage(voltages, target, used);
            if (nearest is null) break;
            used.Add(nearest.Value);
            selected.Add(nearest.Value);
        }

        if (!used.Contains(maxVoltage) && selected.Count < MaxControlPoints)
        {
            // Se conserva el extremo superior real para que la curva cubra toda la GPU.
            used.Add(maxVoltage);
            selected.Add(maxVoltage);
        }

        var points = selected
            .Distinct()
            .OrderBy(v => v)
            .Select(voltage =>
            {
                var supportedPoint = supported.First(p => p.VoltageMv == voltage);
                return new GpuVfControlPoint(voltage, supportedPoint.BaseFrequencyMhz, supportedPoint.BaseFrequencyMhz);
            })
            .ToList();

        if (points.Count <= MaxControlPoints) return points;
        return points
            .SelectUniformly(MaxControlPoints)
            .Select(p => new GpuVfControlPoint(p.VoltageMv, p.FrequencyMhz, p.FrequencyMhz))
            .ToList();
    }

    /// <summary>
    /// Lleva una curva guardada (por ejemplo de la versión anterior de 4–8 puntos) a la
    /// rejilla fija de 25 mV conservando la forma editada: cada nuevo punto interpola el
    /// desplazamiento respecto a la curva de fábrica.
    /// </summary>
    public static List<GpuVfControlPoint> ApplySavedShape(
        IEnumerable<GpuVfControlPoint>? savedPoints,
        IEnumerable<GpuVfPoint>? curve,
        int startVoltageMv = GridStartVoltageMv,
        int stepMv = GridStepMv)
    {
        var grid = CreateGridPoints(curve, startVoltageMv, stepMv);
        var baseCurve = ValidCurve(curve);
        var saved = Sanitize(savedPoints ?? Array.Empty<GpuVfControlPoint>());
        if (baseCurve.Count < 2 || saved.Count < 2 || grid.Count < 2) return grid;

        var controls = saved
            .Select(p =>
            {
                var baseFrequency = p.BaseFrequencyMhz > 0
                    ? p.BaseFrequencyMhz
                    : FrequencyAtGpuCurve(baseCurve, p.VoltageMv);
                return (p.VoltageMv, p.FrequencyMhz, baseFrequency);
            })
            .OrderBy(p => p.VoltageMv)
            .ToList();
        var (minFrequency, maxFrequency) = GetFrequencyLimits(baseCurve);
        var step = GetFrequencyStepMhz(baseCurve);

        foreach (var point in grid)
        {
            var delta = InterpolateControlDelta(controls, point.VoltageMv);
            var target = point.BaseFrequencyMhz + delta;
            target = SnapDeltaToStep(target, point.BaseFrequencyMhz, step);
            point.FrequencyMhz = Math.Clamp(target, minFrequency, maxFrequency);
        }
        return grid;
    }

    /// <summary>
    /// Construye las frecuencias objetivo para cada escalón real de la GPU. Se conservan
    /// los valores base entre controles y se interpola únicamente su diferencia, por lo que
    /// una curva sin editar reproduce exactamente la curva detectada por NVAPI.
    /// </summary>
    public static Dictionary<int, int> BuildTargets(
        IEnumerable<GpuVfPoint> curve,
        IReadOnlyList<GpuVfControlPoint> controlPoints,
        int frequencyOffsetMhz)
        => BuildTargets(curve, controlPoints, frequencyOffsetMhz, 0);

    /// <summary>
    /// Construye los objetivos con un límite de voltaje opcional. Si <paramref name="maxVoltageMv"/>
    /// es mayor que cero, todos los escalones a partir de ese voltaje se aplanan a la
    /// frecuencia alcanzada en el límite: la GPU deja de pedir más voltaje (undervolt).
    /// </summary>
    public static Dictionary<int, int> BuildTargets(
        IEnumerable<GpuVfPoint> curve,
        IReadOnlyList<GpuVfControlPoint> controlPoints,
        int frequencyOffsetMhz,
        int maxVoltageMv)
    {
        var targets = new Dictionary<int, int>();
        var baseCurve = ValidCurve(curve);
        if (baseCurve.Count == 0 || controlPoints.Count == 0) return targets;

        var controls = Sanitize(controlPoints)
            .Select(p =>
            {
                var baseFrequency = p.BaseFrequencyMhz > 0
                    ? p.BaseFrequencyMhz
                    : FrequencyAtGpuCurve(baseCurve, p.VoltageMv);
                return (p.VoltageMv, p.FrequencyMhz, baseFrequency);
            })
            .OrderBy(p => p.VoltageMv)
            .ToList();
        if (controls.Count == 0) return targets;

        var (minFrequency, maxFrequency) = GetFrequencyLimits(baseCurve);
        var step = GetFrequencyStepMhz(baseCurve);
        foreach (var point in baseCurve)
        {
            var localDelta = InterpolateControlDelta(controls, point.VoltageMv);
            var delta = localDelta + frequencyOffsetMhz;
            // El controlador cuantiza el desplazamiento respecto a la curva de fábrica
            // (por ejemplo, a múltiplos de 15 MHz). Se ajusta el delta, no la frecuencia
            // absoluta: así una curva sin editar reproduce exactamente la de fábrica.
            if (step > 1) delta = (int)Math.Round(delta / (double)step) * step;
            var target = point.BaseFrequencyMhz + delta;
            targets[point.Index] = Math.Clamp(target, minFrequency, maxFrequency);
        }

        var orderedCurve = baseCurve.OrderBy(p => p.VoltageMv).ToList();

        // Límite de voltaje: por encima del límite la curva se aplana a la frecuencia del
        // límite. El controlador no sube más de voltaje porque no hay ganancia de frecuencia.
        if (maxVoltageMv > 0
            && orderedCurve.Count > 0
            && maxVoltageMv <= orderedCurve[^1].VoltageMv)
        {
            var limitCurve = orderedCurve
                .Select(p => (p.VoltageMv, Frequency: targets.TryGetValue(p.Index, out var t) ? t : p.BaseFrequencyMhz))
                .ToList();
            // La frecuencia límite ya viene de objetivos cuantizados respecto a su curva base;
            // no debe cuantizarse en absoluto o dejaría de coincidir con el punto del límite.
            var capTarget = InterpolateVoltageCurve(limitCurve, maxVoltageMv);
            capTarget = Math.Clamp(capTarget, minFrequency, maxFrequency);
            foreach (var point in orderedCurve)
            {
                // Limita también los puntos inferiores que sobrepasen el objetivo en el
                // punto de corte. Si se deja un pico antes del corte, la pasada de
                // monotonía posterior volvería a elevar el tramo aplanado y anularía el cap.
                targets[point.Index] = point.VoltageMv >= maxVoltageMv
                    ? capTarget
                    : Math.Min(targets[point.Index], capTarget);
            }
        }

        // El controlador mantiene la curva monótona: ningún escalón puede quedar por debajo
        // del anterior. Se corrige aquí para que lo que se muestra sea lo que se aplica. El
        // tramo anterior al límite ya está acotado por capTarget, así no puede alzar el techo.
        var previous = int.MinValue;
        foreach (var point in orderedCurve)
        {
            var target = Math.Max(targets[point.Index], previous);
            targets[point.Index] = target;
            previous = target;
        }
        return targets;
    }

    /// <summary>
    /// Compatibilidad con las llamadas anteriores: la edición manual ya no anula el
    /// desplazamiento global; ambos se suman de forma independiente.
    /// </summary>
    public static Dictionary<int, int> BuildTargets(
        IEnumerable<GpuVfPoint> curve,
        IReadOnlyList<GpuVfControlPoint> controlPoints,
        int frequencyOffsetMhz,
        bool manualEdited,
        int maxVoltageMv = 0)
        => BuildTargets(curve, controlPoints, frequencyOffsetMhz, maxVoltageMv);

    /// <summary>
    /// Crea puntos de control automáticos sobre voltajes reales. Las posiciones se eligen
    /// uniformemente entre el voltaje mínimo y máximo soportados por la GPU y la frecuencia
    /// inicial conserva la curva de fábrica detectada.
    /// </summary>
    public static List<GpuVfControlPoint> CreateDefaultPoints(
        IEnumerable<GpuVfPoint>? curve,
        int pointCount = DefaultControlPointCount)
    {
        var count = Math.Clamp(pointCount, 2, MaxControlPoints);
        if (pointCount > DefaultControlPointCount)
            return CreateGridPoints(curve).Take(MaxControlPoints).ToList();
        var supported = SupportedCurvePoints(curve).ToList();

        if (supported.Count < 2)
        {
            return FactoryCurve
                .SelectUniformly(count)
                .Select(p => new GpuVfControlPoint(p.VoltageMv, p.FrequencyMhz, p.FrequencyMhz))
                .ToList();
        }

        var selectedVoltages = SelectUniformVoltages(
            supported.Select(p => p.VoltageMv).Distinct().OrderBy(v => v).ToList(), count);
        return selectedVoltages
            .Select(voltage =>
            {
                var point = supported.First(p => p.VoltageMv == voltage);
                return new GpuVfControlPoint(voltage, point.BaseFrequencyMhz, point.BaseFrequencyMhz);
            })
            .ToList();
    }

    /// <summary>
    /// Migra una curva guardada a los voltajes reales de la GPU actual. Conserva las
    /// frecuencias introducidas por el usuario, pero fija cada punto al voltaje soportado
    /// más cercano para que nunca se editen posiciones inexistentes.
    /// </summary>
    public static List<GpuVfControlPoint> AlignControlPoints(
        IEnumerable<GpuVfControlPoint>? savedPoints,
        IEnumerable<GpuVfPoint>? curve,
        int maxPoints = MaxControlPoints)
    {
        var supported = SupportedCurvePoints(curve).ToList();
        if (supported.Count < 2 || savedPoints is null) return CreateDefaultPoints(curve, maxPoints);

        var voltages = supported.Select(p => p.VoltageMv).Distinct().OrderBy(v => v).ToList();
        var used = new HashSet<int>();
        var result = new List<GpuVfControlPoint>();
        var limit = Math.Clamp(maxPoints, 2, MaxControlPoints);
        var (minFrequency, maxFrequency) = GetFrequencyLimits(curve);
        var step = GetFrequencyStepMhz(curve);

        foreach (var saved in savedPoints
            .Where(p => p is not null)
            .OrderBy(p => p.VoltageMv))
        {
            if (result.Count >= limit) break;

            var voltage = FindNearestUnusedVoltage(voltages, saved.VoltageMv, used);
            if (voltage is null) continue;
            used.Add(voltage.Value);

            var supportedPoint = supported.First(p => p.VoltageMv == voltage.Value);
            var frequency = saved.FrequencyMhz > 0 ? saved.FrequencyMhz : supportedPoint.BaseFrequencyMhz;
            frequency = SnapDeltaToStep(frequency, supportedPoint.BaseFrequencyMhz, step);
            result.Add(new GpuVfControlPoint(
                voltage.Value,
                Math.Clamp(frequency, minFrequency, maxFrequency),
                supportedPoint.BaseFrequencyMhz));
        }

        return result.Count >= 2 ? result : CreateDefaultPoints(curve, limit);
    }

    /// <summary>
    /// Cambia la cantidad de controles conservando la forma actual de la curva. Los nuevos
    /// voltajes se toman de los escalones reales y las frecuencias se remuestrean entre los
    /// controles existentes.
    /// </summary>
    public static List<GpuVfControlPoint> ResampleControlPoints(
        IEnumerable<GpuVfControlPoint>? currentPoints,
        IEnumerable<GpuVfPoint>? curve,
        int pointCount)
    {
        var count = Math.Clamp(pointCount, 2, MaxControlPoints);
        var supported = SupportedCurvePoints(curve).ToList();
        if (supported.Count < 2) return CreateDefaultPoints(curve, count);

        var current = Sanitize(currentPoints ?? Array.Empty<GpuVfControlPoint>());
        var selectedVoltages = SelectUniformVoltages(
            supported.Select(p => p.VoltageMv).Distinct().OrderBy(v => v).ToList(), count);
        var (minFrequency, maxFrequency) = GetFrequencyLimits(curve);
        var step = GetFrequencyStepMhz(curve);

        return selectedVoltages
            .Select(voltage =>
            {
                var supportedPoint = supported.First(p => p.VoltageMv == voltage);
                var frequency = current.Count >= 2
                    ? Interpolate(current, voltage)
                    : supportedPoint.BaseFrequencyMhz;
                frequency = SnapDeltaToStep(frequency, supportedPoint.BaseFrequencyMhz, step);
                return new GpuVfControlPoint(
                    voltage,
                    Math.Clamp(frequency, minFrequency, maxFrequency),
                    supportedPoint.BaseFrequencyMhz);
            })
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
            var voltage = Math.Clamp(point.VoltageMv, AbsoluteMinVoltageMv, AbsoluteMaxVoltageMv);
            var frequency = Math.Clamp(point.FrequencyMhz, AbsoluteMinFrequencyMhz, AbsoluteMaxFrequencyMhz);
            var baseFrequency = Math.Clamp(
                point.BaseFrequencyMhz, AbsoluteMinFrequencyMhz, AbsoluteMaxFrequencyMhz);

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
                        previous.BaseFrequencyMhz = baseFrequency;
                    }
                    continue;
                }
            }

            result.Add(new GpuVfControlPoint(voltage, frequency, baseFrequency));
            if (result.Count >= Math.Max(2, maxPoints)) break;
        }

        return result;
    }

    private static List<GpuVfControlPoint> Sanitize(IEnumerable<GpuVfControlPoint> points)
        => Normalize(points, MaxControlPoints);

    private static List<GpuVfPoint> ValidCurve(IEnumerable<GpuVfPoint>? curve)
        => curve?
            .Where(p => p is not null && p.VoltageMv > 0 && p.BaseFrequencyMhz > 0)
            .OrderBy(p => p.VoltageMv)
            .ToList() ?? new List<GpuVfPoint>();

    private static List<GpuVfPoint> SupportedCurvePoints(IEnumerable<GpuVfPoint>? curve)
        => ValidCurve(curve)
            .GroupBy(p => p.VoltageMv)
            .Select(group => group.OrderByDescending(p => p.BaseFrequencyMhz).First())
            .OrderBy(p => p.VoltageMv)
            .ToList();

    private static int InterpolateControlDelta(
        IReadOnlyList<(int VoltageMv, int FrequencyMhz, int BaseFrequencyMhz)> controls,
        int voltageMv)
    {
        if (controls.Count == 0) return 0;
        if (voltageMv <= controls[0].VoltageMv)
            return controls[0].FrequencyMhz - controls[0].BaseFrequencyMhz;
        if (voltageMv >= controls[^1].VoltageMv)
            return controls[^1].FrequencyMhz - controls[^1].BaseFrequencyMhz;

        for (var i = 0; i < controls.Count - 1; i++)
        {
            var a = controls[i];
            var b = controls[i + 1];
            if (voltageMv > b.VoltageMv) continue;
            var span = b.VoltageMv - a.VoltageMv;
            if (span <= 0) return b.FrequencyMhz - b.BaseFrequencyMhz;
            var ratio = (double)(voltageMv - a.VoltageMv) / span;
            var deltaA = a.FrequencyMhz - a.BaseFrequencyMhz;
            var deltaB = b.FrequencyMhz - b.BaseFrequencyMhz;
            return (int)Math.Round(deltaA + ratio * (deltaB - deltaA));
        }

        return controls[^1].FrequencyMhz - controls[^1].BaseFrequencyMhz;
    }

    private static int InterpolateVoltageCurve(
        IReadOnlyList<(int VoltageMv, int FrequencyMhz)> points,
        int voltageMv)
    {
        if (points.Count == 0) return AbsoluteMinFrequencyMhz;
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

    private static List<int> SelectUniformVoltages(IReadOnlyList<int> supported, int count)
    {
        if (supported.Count == 0) return new List<int>();
        if (count >= supported.Count) return supported.ToList();

        // Se guardan índices (no voltajes) para poder repartir los escalones reales de
        // forma uniforme entre el primero y el último.
        var selectedIndices = new List<int> { 0 };
        for (var i = 1; i < count - 1; i++)
        {
            var remaining = count - i - 1;
            var minIndex = selectedIndices[^1] + 1;
            var maxIndex = supported.Count - remaining - 1;
            if (minIndex > maxIndex) continue;

            var target = supported[0]
                + (supported[^1] - supported[0]) * (double)i / (count - 1);
            var bestIndex = minIndex;
            var bestDistance = double.MaxValue;
            for (var candidate = minIndex; candidate <= maxIndex; candidate++)
            {
                var distance = Math.Abs(supported[candidate] - target);
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                bestIndex = candidate;
            }
            selectedIndices.Add(bestIndex);
        }

        selectedIndices.Add(supported.Count - 1);
        return selectedIndices.Select(index => supported[index]).Distinct().ToList();
    }

    private static int? FindNearestUnusedVoltage(
        IReadOnlyList<int> voltages,
        int requestedVoltage,
        ISet<int> used)
    {
        if (voltages.Count == 0) return null;
        var ordered = voltages
            .Select((voltage, index) => (voltage, index))
            .OrderBy(item => Math.Abs(item.voltage - requestedVoltage))
            .ThenBy(item => item.index);
        foreach (var item in ordered)
            if (!used.Contains(item.voltage)) return item.voltage;
        return null;
    }

    private static int FloorToStep(int value, int step)
        => value <= step ? step : value / step * step;

    private static int CeilToStep(int value, int step)
        => value <= step ? step : (value + step - 1) / step * step;
}

internal static class GpuVfCurveMathExtensions
{
    /// <summary>Selecciona varios elementos conservando sus extremos y una separación regular.</summary>
    public static IReadOnlyList<GpuVfControlPoint> SelectUniformly(
        this IReadOnlyList<GpuVfControlPoint> source,
        int count)
    {
        if (source.Count == 0) return Array.Empty<GpuVfControlPoint>();
        if (count >= source.Count) return source;

        var selected = new List<GpuVfControlPoint> { source[0] };
        for (var i = 1; i < count - 1; i++)
        {
            var index = (int)Math.Round(i * (source.Count - 1) / (double)(count - 1));
            selected.Add(source[index]);
        }
        selected.Add(source[^1]);
        return selected;
    }
}
