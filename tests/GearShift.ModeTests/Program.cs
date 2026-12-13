using GearShift.Services;

var root = Path.Combine(Path.GetTempPath(), "GearShift.ModeTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

try
{
    var portableMarker = Path.Combine(root, ".portable");
    var installedMarker = Path.Combine(root, ".installed");

    AssertPortable("la bandera --portable wins", AppMode.DetectIsPortable(root, new[] { "--portable" }));
    AssertInstalled("la bandera --installed wins", AppMode.DetectIsPortable(root, new[] { "--installed" }));

    File.WriteAllText(portableMarker, string.Empty);
    AssertPortable("el marcador .portable identifica la entrega portátil",
        AppMode.DetectIsPortable(root, Array.Empty<string>()));

    File.WriteAllText(installedMarker, string.Empty);
    AssertInstalled("el marcador .installed identifica la entrega instalada",
        AppMode.DetectIsPortable(root, Array.Empty<string>()));

    File.Delete(installedMarker);
    AssertPortable("una carpeta normal sin marcador es portátil",
        AppMode.DetectIsPortable(root, Array.Empty<string>()));

    var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    AssertInstalled("Program Files se reconoce como instalación heredada",
        AppMode.DetectIsPortable(programFiles, Array.Empty<string>()));

    Console.WriteLine("OK: detección de modo instalado/portátil validada.");
    return 0;
}
finally
{
    try { Directory.Delete(root, true); } catch { }
}

static void AssertPortable(string scenario, bool actual)
{
    if (actual) return;
    throw new InvalidOperationException("Falló la prueba: " + scenario + "; se esperaba portátil.");
}

static void AssertInstalled(string scenario, bool actual)
{
    if (!actual) return;
    throw new InvalidOperationException("Falló la prueba: " + scenario + "; se esperaba instalado.");
}
