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
    private const string PortableMarkerName = ".portable";
    private const string InstalledMarkerName = ".installed";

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

        _exeDirectory = ResolveExecutableDirectory();
        _isPortable = DetectIsPortable(_exeDirectory, args);
    }

    /// <summary>
    /// Determina el modo de entrega sin depender del estado estático. El instalador escribe
    /// «.installed» y el paquete portátil escribe «.portable»; son entregas separadas y no
    /// deben contaminarse entre sí.
    /// </summary>
    internal static bool DetectIsPortable(string exeDirectory, string[] args)
    {
        // 1. Forzado explícito mediante bandera de línea de comandos.
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--portable", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(arg, "--installed", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        // 2. El marcador del instalador tiene prioridad. Así, una instalación actualizada
        //    sigue funcionando aunque una publicación portátil anterior dejara un archivo
        //    «.portable» por error en la misma carpeta.
        try
        {
            if (File.Exists(Path.Combine(exeDirectory, InstalledMarkerName)))
                return false;
        }
        catch { }

        // 3. El marcador portátil identifica deliberadamente una entrega sin instalación.
        try
        {
            if (File.Exists(Path.Combine(exeDirectory, PortableMarkerName)))
                return true;
        }
        catch { }

        // 4. Compatibilidad con instalaciones anteriores al marcador: una ubicación
        //    protegida del sistema se considera instalada; cualquier otra es portátil.
        return !IsSystemProtectedLocation(exeDirectory);
    }

    /// <summary>
    /// Carpeta de la aplicación. Si se arranca con el host de .NET (por ejemplo
    /// «dotnet GearShift.dll») el proceso real es dotnet.exe, así que se usa la carpeta
    /// del ensamblado principal y no la del host.
    /// </summary>
    private static string ResolveExecutableDirectory()
    {
        try
        {
            var entry = System.Reflection.Assembly.GetEntryAssembly()?.Location;
            if (!string.IsNullOrWhiteSpace(entry))
            {
                var directory = Path.GetDirectoryName(entry);
                if (!string.IsNullOrWhiteSpace(directory)) return directory;
            }
        }
        catch { }

        return Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";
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
