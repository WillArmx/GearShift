using System;
using System.IO;

namespace GearShift.Services;

// Rutas de datos: en portátil junto al exe; en instalado en %AppData%/%ProgramData%\GearShift.
// Cada entrega usa su propia carpeta. No buscamos respaldos en la otra: al pasar de
// portátil a instalada no sabemos dónde estaba antes y podríamos restaurar cosas de otro equipo.
public static class AppDataPaths
{
    public const string FolderName = "GearShift";

    public static string UserDirectory => AppMode.IsPortable
        ? AppMode.ExeDirectory
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), FolderName);

    public static string SharedDirectory => AppMode.IsPortable
        ? AppMode.ExeDirectory
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), FolderName);

    public static string ResolveSharedFile(string fileName) => Path.Combine(SharedDirectory, fileName);
}
