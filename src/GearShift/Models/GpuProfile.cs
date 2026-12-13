using System.Collections.Generic;

namespace GearShift.Models;

/// <summary>Conjunto de ajustes de GPU que el usuario guarda con un nombre y aplica con un clic.</summary>
public sealed class GpuProfile
{
    public string Name { get; set; } = "";
    public bool FanCurveEnabled { get; set; }
    public List<GpuFanPoint> FanPoints { get; set; } = new();
    public int CoreOffsetMhz { get; set; }
    public int MemoryOffsetMhz { get; set; }
    public int VoltageOffsetMv { get; set; }

    /// <summary>Resumen corto de lo que aplica el perfil.</summary>
    public string DetailText
    {
        get
        {
            var parts = new List<string>();
            var hasCurve = FanCurveEnabled && FanPoints.Count >= 2;
            parts.Add(hasCurve ? "Curva de ventilador" : "Ventilador automático");
            if (CoreOffsetMhz != 0) parts.Add("Núcleo " + Signed(CoreOffsetMhz) + " MHz");
            if (MemoryOffsetMhz != 0) parts.Add("Memoria " + Signed(MemoryOffsetMhz) + " MHz");
            if (VoltageOffsetMv != 0) parts.Add("Voltaje " + Signed(VoltageOffsetMv) + " mV");
            if (!hasCurve && CoreOffsetMhz == 0 && MemoryOffsetMhz == 0 && VoltageOffsetMv == 0)
                parts.Add("Sin overclock");
            return string.Join(" · ", parts);
        }
    }

    private static string Signed(int value) => (value > 0 ? "+" : "") + value;
}
