using GearShift.Models;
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

    // Curva de ventilador: el mínimo del 30 % solo actúa desde 55 °C, así que en reposo el
    // ventilador hace exactamente lo que pide el usuario (no sube el ruido).
    var userCurve = new List<GpuFanPoint>
    {
        new(40, 0),
        new(55, 0),
        new(85, 100)
    };
    var normalized = FanCurvePolicy.Normalize(userCurve, 0);
    AssertEqual("a 40 °C con el mínimo activo se usa la curva del usuario",
        0, FanCurvePolicy.PercentAt(normalized, 40));
    AssertEqual("a 45 °C con el mínimo activo se usa la curva del usuario",
        0, FanCurvePolicy.PercentAt(normalized, 45));
    AssertEqual("a 54 °C el mínimo todavía no actúa",
        0, FanCurvePolicy.PercentAt(normalized, 54));

    var appliedOn = FanCurvePolicy.Applied(userCurve, true, 0);
    AssertEqual("la curva aplicada mantiene el 0 % a 40 °C", 0, appliedOn[0].FanPercent);
    AssertEqual("la curva aplicada sube el punto de 55 °C al 30 %",
        FanCurvePolicy.FloorPercent, appliedOn[1].FanPercent);

    var appliedOff = FanCurvePolicy.Applied(userCurve, false, 0);
    AssertEqual("sin mínimo, la curva aplicada es la del usuario a 55 °C", 0, appliedOff[1].FanPercent);

    var falling = FanCurvePolicy.Normalize(new List<GpuFanPoint>
    {
        new(40, 60),
        new(60, 20)
    }, 0);
    AssertEqual("un punto que baja se corrige al aplicar", 60, falling[1].FanPercent);

    Console.WriteLine("OK: curva de ventilador validada (mínimo opcional, sin subida en reposo).");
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

static void AssertEqual(string scenario, int expected, int actual)
{
    if (expected == actual) return;
    throw new InvalidOperationException(
        $"Falló la prueba: {scenario}; se esperaba {expected} y se obtuvo {actual}.");
}
