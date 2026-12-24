namespace GearShift.Models;

/// <summary>
/// Perfil opcional para un juego. Por defecto hereda los ajustes automáticos del motor
/// (UseAuto = true); al personalizarlo, solo cambia lo que el usuario elige.
/// </summary>
public sealed class GameProfile
{
    /// <summary>Nombre del ejecutable sin extensión, tal como lo informa Windows.</summary>
    public string Executable { get; set; } = "";

    /// <summary>Nombre visible del juego. Si está vacío se usa el ejecutable.</summary>
    public string DisplayName { get; set; } = "";

    public bool Enabled { get; set; } = true;

    /// <summary>Si es true, ignora los campos propios y usa los ajustes automáticos.</summary>
    public bool UseAuto { get; set; } = true;

    public bool CpuAffinityEnabled { get; set; } = true;

    /// <summary>Auto, PCores, Ccd0, NoSmt o All.</summary>
    public string CpuAffinityPreset { get; set; } = "Auto";

    public bool TimerEnabled { get; set; } = true;

    /// <summary>Resolución solicitada al temporizador del sistema, en milisegundos (0,5 a 2).</summary>
    public double TimerResolutionMs { get; set; } = 1.0;

    public bool PowerPlanEnabled { get; set; } = true;

    /// <summary>Auto, High, Ultimate o Balanced.</summary>
    public string PowerPlanMode { get; set; } = "Auto";

    public bool NvDrsEnabled { get; set; } = true;

    /// <summary>0 = Desactivado, 1 = Activado, 2 = Ultra.</summary>
    public int NvLowLatencyMode { get; set; } = 1;

    /// <summary>0 = Normal, 1 = Máximo rendimiento.</summary>
    public int NvPowerMode { get; set; } = 1;

    /// <summary>0 = Sin límite; 30 a 1000 FPS.</summary>
    public int NvFrameLimitFps { get; set; }

    /// <summary>Caché de shaders NVIDIA DRS: 0 = controlador, 1 = 10 GB, 2 = ilimitada.</summary>
    public int ShaderCachePreset { get; set; }

}

public static class GameProfileValues
{
    public static readonly string[] CpuPresets = { "Auto", "PCores", "Ccd0", "NoSmt", "All" };
    public static readonly string[] PowerPlanModes = { "Auto", "High", "Ultimate", "Balanced" };
    public static readonly double[] TimerResolutionsMs = { 0.5, 1.0, 2.0 };

    public static string NormalizeCpuPreset(string? value)
    {
        var match = System.Array.Find(CpuPresets,
            item => string.Equals(item, value?.Trim(), System.StringComparison.OrdinalIgnoreCase));
        return match ?? "Auto";
    }

    public static string NormalizePowerPlanMode(string? value)
    {
        var match = System.Array.Find(PowerPlanModes,
            item => string.Equals(item, value?.Trim(), System.StringComparison.OrdinalIgnoreCase));
        return match ?? "Auto";
    }

    public static double NormalizeTimerMs(double value)
    {
        var best = 1.0;
        var bestDiff = double.MaxValue;
        foreach (var option in TimerResolutionsMs)
        {
            var diff = System.Math.Abs(option - value);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = option;
            }
        }
        return best;
    }

    public static int NormalizeFpsLimit(int value)
        => value is >= 30 and <= 1000 ? value : 0;

    public static int NormalizeShaderCache(int value)
        => value is >= 0 and <= 2 ? value : 0;

    public static string NormalizeExecutable(string? raw)
    {
        var text = (raw ?? "").Trim().Trim('"');
        if (text.Length == 0) return "";
        try
        {
            var fileName = System.IO.Path.GetFileName(text);
            if (!string.IsNullOrWhiteSpace(fileName)) text = fileName;
        }
        catch { }
        if (text.EndsWith(".exe", System.StringComparison.OrdinalIgnoreCase))
            text = text[..^4];
        return text.Trim();
    }
}
