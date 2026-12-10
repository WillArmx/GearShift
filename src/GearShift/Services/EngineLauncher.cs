using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

namespace GearShift.Services;

/// <summary>
/// Arranca, comprueba y detiene el motor como proceso independiente.
/// La UI nunca ejecuta el motor en su propio proceso.
/// </summary>
public sealed class EngineLauncher
{
    public const string SemaphoreName = @"Local\GearShiftEngine";
    public const string StopEventName = @"Local\GearShiftEngineStop";

    // Nombres de la versión anterior: si su motor sigue vivo, se detecta y se detiene igual.
    private const string LegacySemaphoreName = @"Local\VervantOptimizerEngine";
    private const string LegacyStopEventName = @"Local\VervantOptimizerEngineStop";

    private static readonly string DataDirectory = AppDataPaths.SharedDirectory;
    private static readonly string PidPath = Path.Combine(DataDirectory, "engine.pid");
    private static readonly string LegacyPidPath = Path.Combine(AppDataPaths.LegacySharedDirectory, "engine.pid");

    public bool IsRunning
    {
        get
        {
            if (SemaphoreExists(SemaphoreName)) return true;
            // Un motor de la versión anterior puede seguir en marcha: se evita arrancar otro.
            return SemaphoreExists(LegacySemaphoreName);
        }
    }

    private static bool SemaphoreExists(string name)
    {
        try
        {
            using var gate = Semaphore.OpenExisting(name);
            return true;
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }
        catch (UnauthorizedAccessException) { return true; }
        catch { return false; }
    }

    public bool Start()
    {
        if (IsRunning) return true;

        try
        {
            if (!TryGetEngineCommand(out var executable, out var arguments)) return false;

            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = arguments,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (process is null) return false;

            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline)
            {
                if (IsRunning) return true;
                if (process.HasExited) return false;
                Thread.Sleep(120);
            }
            return IsRunning;
        }
        catch
        {
            return false;
        }
    }

    public bool Stop()
    {
        if (!IsRunning) return true;

        SignalStop(StopEventName);
        SignalStop(LegacyStopEventName);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (!IsRunning) return true;
            Thread.Sleep(150);
        }

        // Respaldo: solo termina el PID que el motor registró y si sigue siendo el motor.
        foreach (var pidPath in new[] { PidPath, LegacyPidPath })
        {
            try
            {
                if (int.TryParse(File.ReadAllText(pidPath).Trim(), out var pid) && pid > 0)
                {
                    using var process = Process.GetProcessById(pid);
                    if (IsEngineProcess(process))
                    {
                        process.Kill(true);
                        process.WaitForExit(3000);
                    }
                }
            }
            catch { }
        }

        return !IsRunning;
    }

    private static void SignalStop(string eventName)
    {
        try
        {
            using var stop = EventWaitHandle.OpenExisting(eventName);
            stop.Set();
        }
        catch { }
    }

    /// <summary>
    /// El motor es el mismo binario de la aplicación: se acepta el nombre publicado
    /// (GearShift) y el original (VervantOptimizer).
    /// </summary>
    private static bool IsEngineProcess(Process process)
    {
        try
        {
            var name = process.ProcessName;
            if (name.Contains("GearShift", StringComparison.OrdinalIgnoreCase)
                || name.Contains("VervantOptimizer", StringComparison.OrdinalIgnoreCase))
                return true;

            var path = process.MainModule?.FileName;
            var current = Environment.ProcessPath;
            return !string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(current)
                && string.Equals(path, current, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Resuelve el ejecutable y argumentos del motor, incluso si la UI corre con dotnet exec.</summary>
    public static bool TryGetEngineCommand(out string executable, out string arguments)
    {
        executable = Environment.ProcessPath ?? "";
        // El proceso hijo hereda explícitamente el modo instalado. Así el motor no puede
        // degradarse a portátil por un marcador sobrante o una publicación contaminada.
        arguments = AppMode.IsPortable ? "--engine" : "--engine --installed";
        if (string.IsNullOrWhiteSpace(executable)) return false;

        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
#pragma warning disable IL3000 // Solo se llega aquí cuando el host es "dotnet": no hay single-file.
            var assembly = Assembly.GetEntryAssembly()?.Location;
#pragma warning restore IL3000
            if (string.IsNullOrWhiteSpace(assembly)) return false;
            arguments = "\"" + assembly + "\" " + arguments;
        }
        return true;
    }

    public static void WritePidFile()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            File.WriteAllText(PidPath, Environment.ProcessId.ToString());
        }
        catch { }
    }

    public static void DeletePidFile()
    {
        try
        {
            if (!File.Exists(PidPath)) return;
            if (int.TryParse(File.ReadAllText(PidPath).Trim(), out var pid) && pid == Environment.ProcessId)
                File.Delete(PidPath);
        }
        catch { }
    }
}
