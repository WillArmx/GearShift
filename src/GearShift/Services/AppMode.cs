using System;
using System.IO;

namespace GearShift.Services;

/// <summary>
/// Modo de entrega de la aplicación: instalado o portátil.
/// <para>
/// En modo instalado la app se ejecuta desde Program Files, guarda la configuración en
/// %AppData%/%ProgramData%, registra una tarea programada y puede ejecutar el motor en
/// segundo plano. En modo portátil se ejecuta desde una carpeta elegida por el usuario
/// (por ejemplo, un .zip descomprimido), guarda la configuración junto al ejecutable y
/// no instala tareas programadas ni motor residente.
/// </para>
/// </summary>
public static class AppMode
{
    private static bool _initialized;
    private static string _exeDirectory = "";
    private static bool _isPortable;

    /// <summary>Directorio que contiene el ejecutable actual.</summary>
    public static string ExeDirectory
    {
        get
        {
            EnsureInitialized(Array.Empty<string>());
            return _exeDirectory;
        }
    }

    /// <summary>true cuando la app se ejecuta como portátil (sin instalación).</summary>
    public static bool IsPortable
    {
        get
        {
            EnsureInitialized(Array.Empty<string>());
            return _isPortable;
        }
    }

    /// <summary>Garantiza que el modo se haya detectado antes de acceder a sus propiedades.</summary>
    private static void EnsureInitialized(string[] args)
    {
        if (_initialized) return;
        Initialize(args);
    }

    /// <summary>Detecta el modo de entrega a partir de los argumentos y la ubicación del ejecutable.</summary>
    public static void Initialize(string[] args)
    {
        if (_initialized) return;
        _initialized = true;

        _exeDirectory = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";

        // 1. Forzado explícito mediante bandera de línea de comandos.
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--portable", StringComparison.OrdinalIgnoreCase))
            {
                _isPortable = true;
                return;
            }
            if (string.Equals(arg, "--installed", StringComparison.OrdinalIgnoreCase))
            {
                _isPortable = false;
                return;
            }
        }

        // 2. Archivo marcador junto al ejecutable: indica entrega portátil deliberada.
        try
        {
            if (File.Exists(Path.Combine(_exeDirectory, ".portable")))
            {
                _isPortable = true;
                return;
            }
        }
        catch { }

        // 3. Si el ejecutable está en una ubicación protegida del sistema (Program Files,
        //    etc.) se considera instalado. Cualquier otra ubicación es portátil.
        _isPortable = !IsSystemProtectedLocation(_exeDirectory);
    }

    /// <summary>Comprueba si el directorio está bajo una carpeta protegida del sistema.</summary>
    private static bool IsSystemProtectedLocation(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return false;

        try
        {
            var dir = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .ToUpperInvariant();

            var protectedRoots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)?.ToUpperInvariant(),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)?.ToUpperInvariant(),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)?.ToUpperInvariant(),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows)?.ToUpperInvariant(),
            };

            foreach (var root in protectedRoots)
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                if (dir == root || dir.StartsWith(root + Path.DirectorySeparatorChar)
                    || dir.StartsWith(root + Path.AltDirectorySeparatorChar))
                    return true;
            }
        }
        catch { return false; }

        return false;
    }
}
