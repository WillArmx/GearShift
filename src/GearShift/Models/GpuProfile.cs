using System.Collections.Generic;
using System.ComponentModel;
using GearShift.Services;

namespace GearShift.Models;

/// <summary>Conjunto de ajustes de GPU que el usuario guarda con un nombre y aplica con un clic.</summary>
public sealed class GpuProfile : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public bool FanCurveEnabled { get; set; }
    public List<GpuFanPoint> FanPoints { get; set; } = new();
    public int CoreOffsetMhz { get; set; }
    public int MemoryOffsetMhz { get; set; }
    public int VoltageOffsetMv { get; set; }

    public GpuProfile()
    {
        LocalizationService.LanguageChanged += (_, _) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailText)));
    }

    /// <summary>Resumen corto de lo que aplica el perfil.</summary>
    public string DetailText
    {
        get
        {
            var parts = new List<string>();
            var hasCurve = FanCurveEnabled && FanPoints.Count >= 2;
            parts.Add(hasCurve ? LocalizationService.Tr("Curva de ventilador") : LocalizationService.Tr("Ventilador automático"));
            if (MemoryOffsetMhz != 0) parts.Add(LocalizationService.Tr("Memoria {0} MHz", Signed(MemoryOffsetMhz)));
            if (!hasCurve && MemoryOffsetMhz == 0)
                parts.Add(LocalizationService.Tr("Sin overclock"));
            return string.Join(" · ", parts);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static string Signed(int value) => (value > 0 ? "+" : "") + value;
}
