using System;
using System.IO;

namespace GearShift.Services;

/// <summary>
/// Estado efímero compartido entre la UI y el motor. No sustituye a settings.json: solo
/// recuerda que la curva del ventilador se detuvo por temperatura crítica y con qué token
/// de configuración lo hizo. Tras una parada térmica la curva no vuelve a arrancar sola,
/// ni siquiera al reiniciar Windows; el usuario debe reactivarla desde la interfaz, lo que
/// incrementa el token y permite al motor reanudarla.
/// </summary>
public static class GpuRuntimeState
{
    private static readonly string DirectoryPath = AppDataPaths.SharedDirectory;

    private static readonly string SuspensionPath = Path.Combine(DirectoryPath, "gpu-fan-suspended.txt");

    public static bool IsFanCurveSuspended
    {
        get
        {
            try { return File.Exists(SuspensionPath); }
            catch { return false; }
        }
    }

    /// <summary>Token con el que se suspendió la curva, si hay un aviso guardado.</summary>
    public static bool TryGetSuspendedToken(out long token)
    {
        token = 0;
        try
        {
            if (!File.Exists(SuspensionPath)) return false;
            return long.TryParse(File.ReadLines(SuspensionPath).FirstOrDefault(), out token);
        }
        catch { return false; }
    }

    public static void MarkFanCurveSuspended(long token, string message)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllLines(SuspensionPath, new[]
            {
                token.ToString(),
                DateTime.Now.ToString("O"),
                message
            });
        }
        catch { }
    }

    public static void ClearFanCurveSuspension()
    {
        try
        {
            if (File.Exists(SuspensionPath)) File.Delete(SuspensionPath);
        }
        catch { }
    }
}
