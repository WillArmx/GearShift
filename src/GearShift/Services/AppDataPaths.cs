using System;
using System.IO;

namespace GearShift.Services;

/// <summary>
/// Rutas de datos de la aplicación. La carpeta vigente es %AppData%\GearShift y
/// %ProgramData%\GearShift. Si el equipo todavía conserva los datos de la anterior
/// denominación («VervantOptimizer»), se copian una sola vez para que no se pierdan
/// la configuración, los respaldos ni el estado del motor.
/// </summary>
public static class AppDataPaths
{
    /// <summary>Nombre de la carpeta de datos con la denominación actual.</summary>
    public const string FolderName = "GearShift";

    /// <summary>Nombre de la carpeta con la denominación anterior.</summary>
    public const string LegacyFolderName = "VervantOptimizer";

    /// <summary>
    /// Marca que deja constancia de que la copia heredada ya se hizo. La versión sube si
    /// cambia el proceso de copia, para que la copia se repita con la lógica corregida.
    /// </summary>
    private const string MigrationMarkerName = ".legacy-migration.v2";

    private static readonly object MigrationGate = new();

    /// <summary>
    /// Carpeta de datos por usuario. En modo portátil es el directorio del ejecutable
    /// (configuración junto al exe). En modo instalado es %AppData%\GearShift.
    /// </summary>
    public static string UserDirectory => AppMode.IsPortable
        ? AppMode.ExeDirectory
        : Resolve(Environment.SpecialFolder.ApplicationData);

    /// <summary>
    /// Carpeta de datos compartidos. En modo portátil es el directorio del ejecutable.
    /// En modo instalado es %ProgramData%\GearShift.
    /// </summary>
    public static string SharedDirectory => AppMode.IsPortable
        ? AppMode.ExeDirectory
        : Resolve(Environment.SpecialFolder.CommonApplicationData);

    /// <summary>Carpeta compartida anterior (%ProgramData%\VervantOptimizer), si todavía existe.</summary>
    public static string LegacySharedDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), LegacyFolderName);

    /// <summary>Carpeta de usuario anterior (%AppData%\VervantOptimizer), si todavía existe.</summary>
    public static string LegacyUserDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), LegacyFolderName);

    /// <summary>
    /// Ruta de un archivo compartido por el motor (respaldos). Si el archivo no está en la
    /// carpeta vigente, se busca en la anterior: cuando la copia heredada no pudo hacerse
    /// (por ejemplo, sin permisos), los respaldos siguen estando disponibles. Las
    /// escrituras se hacen siempre en la carpeta vigente.
    /// </summary>
    public static string ResolveSharedFile(string fileName)
    {
        var current = Path.Combine(SharedDirectory, fileName);
        if (File.Exists(current)) return current;
        var legacy = Path.Combine(LegacySharedDirectory, fileName);
        return File.Exists(legacy) ? legacy : current;
    }

    private static string Resolve(Environment.SpecialFolder folder)
    {
        var root = Environment.GetFolderPath(folder);
        var current = Path.Combine(root, FolderName);
        var legacy = Path.Combine(root, LegacyFolderName);
        MigrateLegacyData(legacy, current);
        return current;
    }

    /// <summary>
    /// Copia los datos antiguos a la carpeta nueva sin borrar el origen. Solo se copian
    /// los archivos que falten en la carpeta nueva: lo que ya existe allí manda, de modo
    /// que nunca se pisa la configuración actual. La copia es por archivo (temporal +
    /// reemplazo) para que un arranque simultáneo de la interfaz y del motor no deje
    /// un JSON a medias. Al terminar se deja una marca, de forma que la copia ocurre
    /// una sola vez y un borrado deliberado del usuario no se deshace al reiniciar.
    /// </summary>
    private static void MigrateLegacyData(string legacyDirectory, string currentDirectory)
    {
        lock (MigrationGate)
        {
            try
            {
                if (!Directory.Exists(legacyDirectory)) return;

                var marker = Path.Combine(currentDirectory, MigrationMarkerName);
                if (File.Exists(marker)) return;

                Directory.CreateDirectory(currentDirectory);
                if (!CopyDirectory(legacyDirectory, currentDirectory))
                {
                    // Algún archivo no se pudo copiar: no se deja la marca, de modo que la
                    // copia se reintenta en el próximo arranque.
                    LogMigrationError(legacyDirectory,
                        new IOException("Algunos archivos no se pudieron copiar; se reintentará en el próximo arranque."));
                    return;
                }

                WriteMigrationMarker(marker);
            }
            catch (Exception ex)
            {
                LogMigrationError(legacyDirectory, ex);
            }
        }
    }

    /// <summary>
    /// Deja constancia de un fallo de la copia heredada. Se escribe directamente en la
    /// carpeta de usuario (sin pasar por esta clase) para no depender de la propia
    /// migración que se está intentando hacer.
    /// </summary>
    private static void LogMigrationError(string legacyDirectory, Exception ex)
    {
        try
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                FolderName);
            Directory.CreateDirectory(folder);
            File.AppendAllText(
                Path.Combine(folder, "migration.log"),
                $"[{DateTime.Now:O}] No se pudo migrar '{legacyDirectory}': {ex.Message}\r\n");
        }
        catch { }
    }

    /// <summary>Deja constancia de la copia heredada. Si falla, se reintenta más tarde.</summary>
    private static void WriteMigrationMarker(string marker)
    {
        try
        {
            File.WriteAllText(marker, DateTime.UtcNow.ToString("O"));
        }
        catch { }
    }

    /// <summary>Copia el contenido. Devuelve false si algún archivo no se pudo copiar.</summary>
    private static bool CopyDirectory(string source, string destination)
    {
        var complete = true;

        // El destino puede ser una subcarpeta que todavía no existe.
        try
        {
            Directory.CreateDirectory(destination);
        }
        catch (Exception ex)
        {
            LogMigrationError(source, ex);
            return false;
        }

        foreach (var file in Directory.EnumerateFiles(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(file));
            if (File.Exists(target)) continue;
            // Nombre temporal único: la interfaz y el motor pueden migrar a la vez y no
            // deben pisarse el archivo a medio copiar.
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".migrating";
            try
            {
                File.Copy(file, temporary, true);
                // Sin sobrescribir: si el archivo apareció mientras se copiaba, se conserva.
                File.Move(temporary, target);
            }
            catch (Exception ex)
            {
                // Si el destino ya existe, otro proceso lo escribió primero: no es un fallo.
                if (!File.Exists(target))
                {
                    complete = false;
                    LogMigrationError(source, ex);
                }

                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            }
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            // Los puntos de reparseo (junctions, enlaces simbólicos) pueden apuntar a un
            // ancestro: seguirlos sería un bucle infinito.
            try
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
            }
            catch { continue; }

            if (!CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory))))
                complete = false;
        }

        return complete;
    }
}
