using System;
using System.IO;
using System.Threading;

namespace GearShift.Services;

/// <summary>Registro del proceso del motor, independiente de la UI.</summary>
public static class EngineLog
{
    private static readonly object Sync = new();
    private static readonly string DirectoryPath = AppDataPaths.SharedDirectory;

    public static string LogPath { get; } = Path.Combine(DirectoryPath, "engine.log");

    /// <summary>Archivo donde se conserva el historial anterior cuando el registro rota.</summary>
    public static string PreviousLogPath { get; } = LogPath + ".1";

    public static void Write(string message)
    {
        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                RotateIfNeeded();
                Append($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n");
            }
            catch { }
        }
    }

    /// <summary>
    /// Rota el registro conservando el historial: el archivo anterior se renombra en vez de
    /// borrarse, de modo que una rotación no destruye el diagnóstico previo.
    /// </summary>
    private static void RotateIfNeeded()
    {
        try
        {
            var file = new FileInfo(LogPath);
            if (!file.Exists || file.Length <= 512 * 1024) return;
            if (File.Exists(PreviousLogPath)) File.Delete(PreviousLogPath);
            File.Move(LogPath, PreviousLogPath);
        }
        catch { }
    }

    /// <summary>
    /// Añade una línea al registro. La interfaz y el motor son procesos distintos que
    /// escriben en el mismo archivo: si el otro lo tiene abierto se reintenta un par de
    /// veces en lugar de perder la línea.
    /// </summary>
    private static void Append(string line)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                File.AppendAllText(LogPath, line);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
            catch (UnauthorizedAccessException) { return; }
        }
    }
}
